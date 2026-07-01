using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;

namespace Localdev.Resources;

internal sealed class SnsTopicResource : IResource, IEnvContributor
{
    private readonly SNSTopic _cfg;
    private readonly string _project;
    private readonly ITopicGateway _localStack;

    public SnsTopicResource(SNSTopic cfg, string project, ITopicGateway localStack)
    {
        _cfg = cfg;
        _project = project;
        _localStack = localStack;
    }

    public string Name => _cfg.Name;
    public string Type => "sns";
    public IReadOnlyList<string> DependsOn => [];

    private string PhysicalName => Naming.Resource(_project, _cfg.Name);

    public Task CreateAsync(CancellationToken ct) =>
        _localStack.CreateTopicAsync(PhysicalName, ct);

    public Task DeleteAsync(CancellationToken ct) =>
        _localStack.DeleteTopicAsync(PhysicalName, ct);

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        if (string.IsNullOrEmpty(_cfg.ParamName))
            return new Dictionary<string, string>();

        var arn = $"arn:aws:sns:us-east-1:000000000000:{PhysicalName}";
        return new Dictionary<string, string> { [_cfg.ParamName] = arn };
    }
}
