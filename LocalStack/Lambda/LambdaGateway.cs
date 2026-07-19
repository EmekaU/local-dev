using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Microsoft.Extensions.Logging;
using LambdaEnvironment = Amazon.Lambda.Model.Environment;
using LambdaResourceNotFoundException = Amazon.Lambda.Model.ResourceNotFoundException;
using LambdaAddPermissionRequest = Amazon.Lambda.Model.AddPermissionRequest;
using S3EventType = Amazon.S3.EventType;

namespace Localdev.LocalStack;

/// <summary>Lambda registration and event wiring against LocalStack. Implements
/// the <see cref="IFunctionGateway"/> capability seam. Touches the S3 and SNS
/// clients in addition to Lambda because wiring a trigger <i>into</i> a function
/// is the function runtime's responsibility.</summary>
internal sealed class LambdaGateway(
    IAmazonLambda lambda,
    IAmazonS3 s3,
    IAmazonSimpleNotificationService sns,
    ILogger? logger = null) : IFunctionGateway
{
    private const string SpecHashTag = "localdev.spec-hash";

    public async Task<FunctionRegistration> RegisterFunctionAsync(
        LambdaSpec spec, CancellationToken ct = default)
    {
        try
        {
            var existing = await lambda.GetFunctionAsync(
                new GetFunctionRequest { FunctionName = spec.Name }, ct);

            if (spec.SpecHash is not null &&
                existing.Tags?.GetValueOrDefault(SpecHashTag) == spec.SpecHash)
            {
                logger?.LogInformation(
                    "Lambda {Name} is up to date: {Arn}",
                    spec.Name, existing.Configuration.FunctionArn);
                return new FunctionRegistration(existing.Configuration.FunctionArn, Created: false);
            }

            logger?.LogInformation("Lambda {Name} changed; replacing...", spec.Name);
            await RemoveEventSourcesAsync(spec.Name, existing.Configuration.FunctionArn, ct);
            await DeleteFunctionAsync(spec.Name, ct);
        }
        catch (LambdaResourceNotFoundException)
        {
        }

        var tags = new Dictionary<string, string>
        {
            ["localdev.managed-by"] = "localdev",
            ["localdev.component"] = spec.Name
        };
        if (spec.SpecHash is not null)
            tags[SpecHashTag] = spec.SpecHash;

        var createResp = await lambda.CreateFunctionAsync(
            new CreateFunctionRequest
            {
                FunctionName = spec.Name,
                Role = $"arn:aws:iam::{Arn.Account}:role/lambda-role",
                PackageType = PackageType.Image,
                Code = new FunctionCode { ImageUri = spec.ImageUri },
                Timeout = spec.TimeoutSeconds > 0 ? spec.TimeoutSeconds : 30,
                MemorySize = spec.MemoryMb > 0 ? spec.MemoryMb : 512,
                Environment = BuildEnvironment(spec.Environment),
                Tags = tags
            }, ct);

        logger?.LogInformation(
            "Lambda {Name} registered: {Arn}", spec.Name, createResp.FunctionArn);
        return new FunctionRegistration(createResp.FunctionArn, Created: true);
    }

    public async Task RemoveFunctionAsync(string name, CancellationToken ct = default)
    {
        string arn;
        try
        {
            var existing = await lambda.GetFunctionAsync(
                new GetFunctionRequest { FunctionName = name }, ct);
            arn = existing.Configuration.FunctionArn;
        }
        catch (LambdaResourceNotFoundException)
        {
            // The function may be gone while mappings linger; clean those up
            // against the deterministic ARN.
            await RemoveEventSourcesAsync(name, Arn.Function(name), ct);
            return;
        }

        await RemoveEventSourcesAsync(name, arn, ct);
        await DeleteFunctionAsync(name, ct);
    }

    private async Task DeleteFunctionAsync(string name, CancellationToken ct)
    {
        try
        {
            await lambda.DeleteFunctionAsync(
                new DeleteFunctionRequest { FunctionName = name }, ct);
            logger?.LogInformation("Lambda {Name} deleted", name);
        }
        catch (LambdaResourceNotFoundException)
        {
        }
    }

    public async Task<bool> FunctionExistsAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await lambda.GetFunctionAsync(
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

    public async Task WireS3TriggerAsync(string functionName, string functionArn,
        string bucket, IReadOnlyList<string> s3Events, CancellationToken ct = default)
    {
        try
        {
            await lambda.AddPermissionAsync(new LambdaAddPermissionRequest
            {
                FunctionName = functionName,
                StatementId = $"s3-{bucket}-invoke",
                Action = "lambda:InvokeFunction",
                Principal = "s3.amazonaws.com",
                SourceArn = Arn.Bucket(bucket)
            }, ct);
        }
        catch (ResourceConflictException)
        {
        }

        var eventTypes = s3Events
            .Select(MapS3Event)
            .Where(et => et is not null)
            .Cast<S3EventType>()
            .ToList();

        await s3.PutBucketNotificationAsync(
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
        lambda.CreateEventSourceMappingAsync(
            new CreateEventSourceMappingRequest
            {
                FunctionName = functionName,
                EventSourceArn = Arn.Queue(queue),
                BatchSize = batchSize > 0 ? batchSize : 10,
                Enabled = true
            }, ct);

    public async Task WireSnsTriggerAsync(string functionName, string functionArn,
        string topic, CancellationToken ct = default)
    {
        var topicArn = Arn.Topic(topic);

        await sns.SubscribeAsync(new SubscribeRequest
        {
            TopicArn = topicArn,
            Protocol = "lambda",
            Endpoint = functionArn
        }, ct);

        try
        {
            await lambda.AddPermissionAsync(new LambdaAddPermissionRequest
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
        }
    }

    private async Task RemoveEventSourcesAsync(string functionName, string functionArn,
        CancellationToken ct = default)
    {
        try
        {
            string? marker = null;
            do
            {
                var resp = await lambda.ListEventSourceMappingsAsync(
                    new ListEventSourceMappingsRequest
                    {
                        FunctionName = functionName,
                        Marker = marker
                    }, ct);

                foreach (var esm in resp.EventSourceMappings)
                {
                    await lambda.DeleteEventSourceMappingAsync(
                        new DeleteEventSourceMappingRequest { UUID = esm.UUID }, ct);
                }

                marker = resp.NextMarker;
            } while (marker is not null);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex,
                "Lambda {Name}: error removing event source mappings", functionName);
        }

        try
        {
            string? nextToken = null;
            do
            {
                var subs = await sns.ListSubscriptionsAsync(nextToken, ct);
                foreach (var sub in subs.Subscriptions)
                {
                    if (sub.Endpoint == functionArn &&
                        sub.SubscriptionArn != "PendingConfirmation")
                    {
                        await sns.UnsubscribeAsync(sub.SubscriptionArn, ct);
                    }
                }
                nextToken = subs.NextToken;
            } while (nextToken is not null);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex,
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
}
