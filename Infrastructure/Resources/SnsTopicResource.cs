using Localdev.Config;
using Localdev.LocalStack;

namespace Localdev.Resources;

internal sealed class SnsTopicResource : IResource, IEnvContributor
{
    private readonly SNSTopic _cfg;
    private readonly ILocalStackGateway _localStack;

    public SnsTopicResource(SNSTopic cfg, ILocalStackGateway localStack)
    {
        _cfg = cfg;
        _localStack = localStack;
    }

    public string Name => _cfg.Name;
    public string Type => "sns";
    public IReadOnlyList<string> DependsOn => [];

    public Task CreateAsync(CancellationToken ct) =>
        _localStack.CreateTopicAsync(_cfg.Name, ct);

    public Task DeleteAsync(CancellationToken ct) =>
        _localStack.DeleteTopicAsync(_cfg.Name, ct);

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        if (string.IsNullOrEmpty(_cfg.ParamName))
            return new Dictionary<string, string>();

        // LocalStack's account/region are fixed, so the ARN is deterministic.
        var arn = $"arn:aws:sns:us-east-1:000000000000:{_cfg.Name}";
        return new Dictionary<string, string> { [_cfg.ParamName] = arn };
    }
}
