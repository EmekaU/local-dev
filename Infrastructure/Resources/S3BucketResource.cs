using Localdev.Config;
using Localdev.LocalStack;

namespace Localdev.Resources;

internal sealed class S3BucketResource : IResource, IEnvContributor
{
    private readonly S3Bucket _cfg;
    private readonly ILocalStackGateway _localStack;

    public S3BucketResource(S3Bucket cfg, ILocalStackGateway localStack)
    {
        _cfg = cfg;
        _localStack = localStack;
    }

    public string Name => _cfg.Name;
    public string Type => "s3";
    public IReadOnlyList<string> DependsOn => [];

    public Task CreateAsync(CancellationToken ct) =>
        _localStack.CreateBucketAsync(_cfg.Name, ct);

    public Task DeleteAsync(CancellationToken ct) =>
        _localStack.DeleteBucketAsync(_cfg.Name, ct);

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        if (string.IsNullOrEmpty(_cfg.ParamName))
            return new Dictionary<string, string>();
        return new Dictionary<string, string> { [_cfg.ParamName] = _cfg.Name };
    }
}
