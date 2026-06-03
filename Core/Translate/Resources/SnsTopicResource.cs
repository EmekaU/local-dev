using Localdev.Config;

namespace Localdev.Translate.Resources;

internal sealed class SnsTopicResource(SNSTopic cfg) : IResource, IEnvContributor
{
    public string Name => cfg.Name;
    public string Type => "sns";
    public IReadOnlyList<string> DependsOn => [];
    public Task CreateAsync(CancellationToken ct) => Task.CompletedTask;
    public Task DeleteAsync(CancellationToken ct) => Task.CompletedTask;

    public IReadOnlyDictionary<string, string> GetEnvContribution() =>
        string.IsNullOrEmpty(cfg.ParamName)
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { [cfg.ParamName] = cfg.Name };
}
