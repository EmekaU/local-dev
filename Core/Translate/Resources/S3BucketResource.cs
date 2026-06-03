using Localdev.Config;

namespace Localdev.Translate.Resources;

internal sealed class S3BucketResource(S3Bucket cfg) : IResource, IEnvContributor
{
    public string Name => cfg.Name;
    public string Type => "s3";
    public IReadOnlyList<string> DependsOn => [];
    public Task CreateAsync(CancellationToken ct) => Task.CompletedTask;
    public Task DeleteAsync(CancellationToken ct) => Task.CompletedTask;

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        if (string.IsNullOrEmpty(cfg.ParamName))
            return new Dictionary<string, string>();
        return new Dictionary<string, string> { [cfg.ParamName] = cfg.Name };
    }
}
