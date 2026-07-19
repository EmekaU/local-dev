using Amazon.Lambda.Model;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using Localdev.Docker;
using Localdev.Observe;

namespace Localdev.LocalStack;

/// <summary>Read-only enumeration of the AWS primitives that exist inside the
/// shared LocalStack instance. Implements <see cref="ILocalStackInspector"/> so
/// the <see cref="Observer"/> can populate resource state without taking an
/// AWS-SDK dependency. Resources are scoped to a project by their name prefix.</summary>
internal sealed class LocalStackInspector(AwsClients aws) : ILocalStackInspector
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<ResourceState>> ListResourcesAsync(
        string project, CancellationToken ct = default)
    {
        var prefix = Naming.ResourcePrefix(project);
        var lists = await Task.WhenAll(
            ListBucketsAsync(prefix, ct),
            ListQueuesAsync(prefix, ct),
            ListTopicsAsync(prefix, ct),
            ListFunctionsAsync(prefix, ct));
        return lists.SelectMany(l => l).ToList();
    }

    private async Task<IEnumerable<ResourceState>> ListFunctionsAsync(string prefix, CancellationToken ct)
    {
        try
        {
            var names = new List<string>();
            string? marker = null;
            do
            {
                var resp = await aws.Lambda.ListFunctionsAsync(
                    new ListFunctionsRequest { Marker = marker }, ct);
                names.AddRange((resp.Functions ?? []).Select(f => f.FunctionName));
                marker = resp.NextMarker;
            } while (marker is not null);
            return ScopeToProject(names, prefix, "lambda");
        }
        catch
        {
            return [];
        }
    }

    private async Task<IEnumerable<ResourceState>> ListBucketsAsync(string prefix, CancellationToken ct)
    {
        try
        {
            var resp = await aws.S3.ListBucketsAsync(ct);
            return ScopeToProject((resp.Buckets ?? []).Select(b => b.BucketName), prefix, "s3");
        }
        catch
        {
            return [];
        }
    }

    private async Task<IEnumerable<ResourceState>> ListQueuesAsync(string prefix, CancellationToken ct)
    {
        try
        {
            var names = new List<string>();
            string? nextToken = null;
            do
            {
                var resp = await aws.SQS.ListQueuesAsync(
                    new ListQueuesRequest { NextToken = nextToken }, ct);
                names.AddRange((resp.QueueUrls ?? []).Select(NameFromUrl));
                nextToken = resp.NextToken;
            } while (nextToken is not null);
            return ScopeToProject(names, prefix, "sqs");
        }
        catch
        {
            return [];
        }
    }

    private async Task<IEnumerable<ResourceState>> ListTopicsAsync(string prefix, CancellationToken ct)
    {
        try
        {
            var names = new List<string>();
            string? nextToken = null;
            do
            {
                var resp = await aws.SNS.ListTopicsAsync(
                    new ListTopicsRequest { NextToken = nextToken }, ct);
                names.AddRange((resp.Topics ?? []).Select(t => NameFromArn(t.TopicArn)));
                nextToken = resp.NextToken;
            } while (nextToken is not null);
            return ScopeToProject(names, prefix, "sns");
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Keeps only physical names carrying the project prefix and reports
    /// them under their logical (unprefixed) name.</summary>
    internal static IEnumerable<ResourceState> ScopeToProject(
        IEnumerable<string> physicalNames, string prefix, string type) =>
        physicalNames
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .Select(n => new ResourceState
            {
                Name = n[prefix.Length..],
                Type = type,
                Exists = true
            });

    private static string NameFromUrl(string url) => url[(url.LastIndexOf('/') + 1)..];

    private static string NameFromArn(string arn) => arn[(arn.LastIndexOf(':') + 1)..];
}
