using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using Localdev.Observe;

namespace Localdev.LocalStack;

/// <summary>Read-only enumeration of the AWS primitives that exist inside the
/// shared LocalStack instance. Implements <see cref="ILocalStackInspector"/> so
/// the <see cref="Observer"/> can populate resource state without taking an
/// AWS-SDK dependency.</summary>
internal sealed class LocalStackInspector(AwsClients aws) : ILocalStackInspector
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ResourceState>> ListResourcesAsync(CancellationToken ct = default)
    {
        var resources = new List<ResourceState>();
        resources.AddRange(await ListBucketsAsync(ct));
        resources.AddRange(await ListQueuesAsync(ct));
        resources.AddRange(await ListTopicsAsync(ct));
        return resources;
    }

    private async Task<IEnumerable<ResourceState>> ListBucketsAsync(CancellationToken ct)
    {
        try
        {
            var resp = await aws.S3.ListBucketsAsync(ct);
            return (resp.Buckets ?? [])
                .Select(b => Resource(b.BucketName, "s3"));
        }
        catch
        {
            return [];
        }
    }

    private async Task<IEnumerable<ResourceState>> ListQueuesAsync(CancellationToken ct)
    {
        try
        {
            var queues = new List<ResourceState>();
            string? nextToken = null;
            do
            {
                var resp = await aws.SQS.ListQueuesAsync(
                    new ListQueuesRequest { NextToken = nextToken }, ct);
                queues.AddRange((resp.QueueUrls ?? [])
                    .Select(url => Resource(NameFromUrl(url), "sqs")));
                nextToken = resp.NextToken;
            } while (nextToken is not null);
            return queues;
        }
        catch
        {
            return [];
        }
    }

    private async Task<IEnumerable<ResourceState>> ListTopicsAsync(CancellationToken ct)
    {
        try
        {
            var topics = new List<ResourceState>();
            string? nextToken = null;
            do
            {
                var resp = await aws.SNS.ListTopicsAsync(
                    new ListTopicsRequest { NextToken = nextToken }, ct);
                topics.AddRange((resp.Topics ?? [])
                    .Select(t => Resource(NameFromArn(t.TopicArn), "sns")));
                nextToken = resp.NextToken;
            } while (nextToken is not null);
            return topics;
        }
        catch
        {
            return [];
        }
    }

    private static ResourceState Resource(string name, string type) =>
        new() { Name = name, Type = type, Exists = true };

    private static string NameFromUrl(string url) => url[(url.LastIndexOf('/') + 1)..];

    private static string NameFromArn(string arn) => arn[(arn.LastIndexOf(':') + 1)..];
}
