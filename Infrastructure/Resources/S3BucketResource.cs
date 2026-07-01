using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;

namespace Localdev.Resources;

internal sealed class S3BucketResource : IResource, IEnvContributor
{
    private readonly S3Bucket _cfg;
    private readonly string _project;
    private readonly IBucketGateway _localStack;

    public S3BucketResource(S3Bucket cfg, string project, IBucketGateway localStack)
    {
        _cfg = cfg;
        _project = project;
        _localStack = localStack;
    }

    public string Name => _cfg.Name;
    public string Type => "s3";
    public IReadOnlyList<string> DependsOn => [];

    private string PhysicalName => Naming.Resource(_project, _cfg.Name);

    public Task CreateAsync(CancellationToken ct) =>
        _localStack.CreateBucketAsync(PhysicalName, ct);

    public Task DeleteAsync(CancellationToken ct) =>
        _localStack.DeleteBucketAsync(PhysicalName, ct);

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        if (string.IsNullOrEmpty(_cfg.ParamName))
            return new Dictionary<string, string>();
        return new Dictionary<string, string> { [_cfg.ParamName] = PhysicalName };
    }
}
