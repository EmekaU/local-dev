using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS;
using Amazon.SQS.Model;
using Localdev.Observe;
using Microsoft.Extensions.Logging;
using LambdaEnvironment = Amazon.Lambda.Model.Environment;
using LambdaResourceNotFoundException = Amazon.Lambda.Model.ResourceNotFoundException;
using LambdaAddPermissionRequest = Amazon.Lambda.Model.AddPermissionRequest;
using S3EventType = Amazon.S3.EventType;

namespace Localdev.LocalStack;

/// <summary>The single concrete entry point to LocalStack's AWS APIs. Implements
/// both the provisioning seam (<see cref="ILocalStackGateway"/>) used by the
/// Infrastructure layer and the read-only seam (<see cref="ILocalStackInspector"/>)
/// used by the observer. All AWS SDK usage in localdev lives behind this class —
/// it is the LocalStack analogue of <c>DockerClient</c>.</summary>
public sealed class LocalStackClient : ILocalStackGateway, ILocalStackInspector
{
    // LocalStack uses a fixed account/region, so resource ARNs are deterministic.
    private const string Account = "000000000000";
    private const string Region = "us-east-1";

    private readonly AwsClients _aws;
    private readonly ILogger? _logger;

    public LocalStackClient(ILogger? logger = null, string serviceUrl = "http://localhost:4566")
    {
        _aws = AwsClients.ForLocalStack(serviceUrl);
        _logger = logger;
    }

    // ── S3 ─────────────────────────────────────────────────────

    public async Task CreateBucketAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await _aws.S3.PutBucketAsync(name, ct);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "BucketAlreadyOwnedByYou")
        {
            // Already exists — idempotent, no-op.
        }
    }

    public Task DeleteBucketAsync(string name, CancellationToken ct = default) =>
        _aws.S3.DeleteBucketAsync(name, ct);

    // ── SQS ────────────────────────────────────────────────────

    public async Task CreateQueueAsync(string name, bool withDeadLetterQueue,
        CancellationToken ct = default)
    {
        // Idempotent: GetQueueUrlAsync succeeds if the queue already exists.
        try
        {
            await _aws.SQS.GetQueueUrlAsync(name, ct);
            return;
        }
        catch (QueueDoesNotExistException)
        {
            // Fall through to create.
        }

        var createResp = await _aws.SQS.CreateQueueAsync(
            new CreateQueueRequest { QueueName = name }, ct);

        if (!withDeadLetterQueue) return;

        var dlqResp = await _aws.SQS.CreateQueueAsync(
            new CreateQueueRequest { QueueName = $"{name}-dlq" }, ct);

        var dlqAttrs = await _aws.SQS.GetQueueAttributesAsync(
            new GetQueueAttributesRequest
            {
                QueueUrl = dlqResp.QueueUrl,
                AttributeNames = ["QueueArn"]
            }, ct);

        await _aws.SQS.SetQueueAttributesAsync(
            new SetQueueAttributesRequest
            {
                QueueUrl = createResp.QueueUrl,
                Attributes = new Dictionary<string, string>
                {
                    ["RedrivePolicy"] =
                        $"{{\"deadLetterTargetArn\":\"{dlqAttrs.QueueARN}\",\"maxReceiveCount\":\"3\"}}"
                }
            }, ct);
    }

    public async Task DeleteQueueAsync(string name, CancellationToken ct = default)
    {
        try
        {
            var url = (await _aws.SQS.GetQueueUrlAsync(name, ct)).QueueUrl;
            await _aws.SQS.DeleteQueueAsync(url, ct);
        }
        catch (QueueDoesNotExistException)
        {
            // Already gone — idempotent.
        }
    }

    // ── SNS ────────────────────────────────────────────────────

    public async Task CreateTopicAsync(string name, CancellationToken ct = default)
    {
        // CreateTopic is idempotent in AWS/LocalStack: it returns the existing
        // topic's ARN if a topic with the same name already exists.
        await _aws.SNS.CreateTopicAsync(new CreateTopicRequest { Name = name }, ct);
    }

    public async Task DeleteTopicAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await _aws.SNS.DeleteTopicAsync(TopicArn(name), ct);
        }
        catch (Amazon.SimpleNotificationService.Model.NotFoundException)
        {
            // Already gone — idempotent.
        }
    }

    // ── Lambda ─────────────────────────────────────────────────

    public async Task<string> RegisterFunctionAsync(LambdaSpec spec, CancellationToken ct = default)
    {
        // Idempotent: reuse the existing function if it is already registered.
        try
        {
            var existing = await _aws.Lambda.GetFunctionAsync(
                new GetFunctionRequest { FunctionName = spec.Name }, ct);
            _logger?.LogInformation(
                "Lambda {Name} already registered: {Arn}",
                spec.Name, existing.Configuration.FunctionArn);
            return existing.Configuration.FunctionArn;
        }
        catch (LambdaResourceNotFoundException)
        {
            // Fall through to create.
        }

        var createResp = await _aws.Lambda.CreateFunctionAsync(
            new CreateFunctionRequest
            {
                FunctionName = spec.Name,
                Role = $"arn:aws:iam::{Account}:role/lambda-role",
                PackageType = PackageType.Image,
                Code = new FunctionCode { ImageUri = spec.ImageUri },
                Timeout = spec.TimeoutSeconds > 0 ? spec.TimeoutSeconds : 30,
                MemorySize = spec.MemoryMb > 0 ? spec.MemoryMb : 512,
                Environment = BuildEnvironment(spec.Environment),
                Tags = new Dictionary<string, string>
                {
                    ["localdev.managed-by"] = "localdev",
                    ["localdev.component"] = spec.Name
                }
            }, ct);

        _logger?.LogInformation(
            "Lambda {Name} registered: {Arn}", spec.Name, createResp.FunctionArn);
        return createResp.FunctionArn;
    }

    public async Task DeleteFunctionAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await _aws.Lambda.DeleteFunctionAsync(
                new DeleteFunctionRequest { FunctionName = name }, ct);
            _logger?.LogInformation("Lambda {Name} deleted", name);
        }
        catch (LambdaResourceNotFoundException)
        {
            // Already gone — idempotent.
        }
    }

    public async Task<bool> FunctionExistsAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await _aws.Lambda.GetFunctionAsync(
                new GetFunctionRequest { FunctionName = name }, ct);
            return true;
        }
        catch (LambdaResourceNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Injects the LocalStack endpoint variables on top of the user's env
    /// so the function can reach LocalStack from inside its container.</summary>
    private static LambdaEnvironment? BuildEnvironment(IReadOnlyDictionary<string, string> env)
    {
        if (env.Count == 0) return null;

        return new LambdaEnvironment
        {
            Variables = new Dictionary<string, string>(env)
            {
                ["LOCALSTACK_HOSTNAME"] = "localdev-localstack",
                ["AWS_ENDPOINT_URL"] = "http://localdev-localstack:4566"
            }
        };
    }

    // ── Event wiring ───────────────────────────────────────────

    public async Task WireS3TriggerAsync(string functionName, string functionArn,
        string bucket, IReadOnlyList<string> s3Events, CancellationToken ct = default)
    {
        // Allow S3 to invoke the function.
        try
        {
            await _aws.Lambda.AddPermissionAsync(new LambdaAddPermissionRequest
            {
                FunctionName = functionName,
                StatementId = $"s3-{bucket}-invoke",
                Action = "lambda:InvokeFunction",
                Principal = "s3.amazonaws.com",
                SourceArn = $"arn:aws:s3:::{bucket}"
            }, ct);
        }
        catch (ResourceConflictException)
        {
            // Permission already exists.
        }

        var eventTypes = s3Events
            .Select(MapS3Event)
            .Where(et => et is not null)
            .Cast<S3EventType>()
            .ToList();

        await _aws.S3.PutBucketNotificationAsync(
            new PutBucketNotificationRequest
            {
                BucketName = bucket,
                LambdaFunctionConfigurations =
                [
                    new LambdaFunctionConfiguration
                    {
                        Id = $"localdev-{functionName}-{bucket}",
                        FunctionArn = functionArn,
                        Events = eventTypes
                    }
                ]
            }, ct);
    }

    public Task WireSqsTriggerAsync(string functionName, string queue, int batchSize,
        CancellationToken ct = default) =>
        _aws.Lambda.CreateEventSourceMappingAsync(
            new CreateEventSourceMappingRequest
            {
                FunctionName = functionName,
                EventSourceArn = $"arn:aws:sqs:{Region}:{Account}:{queue}",
                BatchSize = batchSize > 0 ? batchSize : 10,
                Enabled = true
            }, ct);

    public async Task WireSnsTriggerAsync(string functionName, string functionArn,
        string topic, CancellationToken ct = default)
    {
        var topicArn = TopicArn(topic);

        await _aws.SNS.SubscribeAsync(new SubscribeRequest
        {
            TopicArn = topicArn,
            Protocol = "lambda",
            Endpoint = functionArn
        }, ct);

        try
        {
            await _aws.Lambda.AddPermissionAsync(new LambdaAddPermissionRequest
            {
                FunctionName = functionName,
                StatementId = $"sns-{topic}",
                Action = "lambda:InvokeFunction",
                Principal = "sns.amazonaws.com",
                SourceArn = topicArn
            }, ct);
        }
        catch (ResourceConflictException)
        {
            // Already exists.
        }
    }

    public async Task RemoveEventSourcesAsync(string functionName, string functionArn,
        CancellationToken ct = default)
    {
        // Event source mappings (SQS triggers).
        try
        {
            string? marker = null;
            do
            {
                var resp = await _aws.Lambda.ListEventSourceMappingsAsync(
                    new ListEventSourceMappingsRequest
                    {
                        FunctionName = functionName,
                        Marker = marker
                    }, ct);

                foreach (var esm in resp.EventSourceMappings)
                {
                    await _aws.Lambda.DeleteEventSourceMappingAsync(
                        new DeleteEventSourceMappingRequest { UUID = esm.UUID }, ct);
                }

                marker = resp.NextMarker;
            } while (marker is not null);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex,
                "Lambda {Name}: error removing event source mappings", functionName);
        }

        // SNS subscriptions pointing at this function.
        try
        {
            string? nextToken = null;
            do
            {
                var subs = await _aws.SNS.ListSubscriptionsAsync(nextToken, ct);
                foreach (var sub in subs.Subscriptions)
                {
                    if (sub.Endpoint == functionArn &&
                        sub.SubscriptionArn != "PendingConfirmation")
                    {
                        await _aws.SNS.UnsubscribeAsync(sub.SubscriptionArn, ct);
                    }
                }
                nextToken = subs.NextToken;
            } while (nextToken is not null);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex,
                "Lambda {Name}: error removing SNS subscriptions", functionName);
        }
    }

    /// <summary>Maps CloudFormation-style S3 event names to the S3 SDK's
    /// EventType enum. Unrecognized events are skipped.</summary>
    private static S3EventType? MapS3Event(string cfEvent) => cfEvent switch
    {
        "s3:ObjectCreated:*" => S3EventType.ObjectCreatedAll,
        "s3:ObjectCreated:Put" => S3EventType.ObjectCreatedPut,
        "s3:ObjectCreated:Post" => S3EventType.ObjectCreatedPost,
        "s3:ObjectCreated:Copy" => S3EventType.ObjectCreatedCopy,
        "s3:ObjectCreated:CompleteMultipartUpload" => S3EventType.ObjectCreatedCompleteMultipartUpload,
        "s3:ObjectRemoved:*" => S3EventType.ObjectRemovedAll,
        "s3:ObjectRemoved:Delete" => S3EventType.ObjectRemovedDelete,
        "s3:ObjectRemoved:DeleteMarkerCreated" => S3EventType.ObjectRemovedDeleteMarkerCreated,
        "s3:ReducedRedundancyLostObject" => S3EventType.ReducedRedundancyLostObject,
        _ => null
    };

    private static string TopicArn(string name) => $"arn:aws:sns:{Region}:{Account}:{name}";

    // ── Inspection ─────────────────────────────────────────────

    /// <inheritdoc />
    public Task<IReadOnlyList<ResourceState>> ListResourcesAsync(CancellationToken ct = default)
    {
        // TODO: query S3/SQS/SNS and attribute resources to the project.
        // Wired through Observer but not yet implemented.
        return Task.FromResult<IReadOnlyList<ResourceState>>([]);
    }
}
