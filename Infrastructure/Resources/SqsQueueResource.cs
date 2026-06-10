using Localdev.Config;
using Localdev.LocalStack;

namespace Localdev.Resources;

internal sealed class SqsQueueResource : IResource, IEnvContributor
{
    private readonly SQSQueue _cfg;
    private readonly ILocalStackGateway _localStack;

    public SqsQueueResource(SQSQueue cfg, ILocalStackGateway localStack)
    {
        _cfg = cfg;
        _localStack = localStack;
    }

    public string Name => _cfg.Name;
    public string Type => "sqs";
    public IReadOnlyList<string> DependsOn => [];

    public Task CreateAsync(CancellationToken ct) =>
        _localStack.CreateQueueAsync(_cfg.Name, _cfg.DLQ, ct);

    public Task DeleteAsync(CancellationToken ct) =>
        _localStack.DeleteQueueAsync(_cfg.Name, ct);

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        if (string.IsNullOrEmpty(_cfg.ParamName))
            return new Dictionary<string, string>();

        var endpoint = $"http://localhost:4566/000000000000/{_cfg.Name}";
        return new Dictionary<string, string> { [_cfg.ParamName] = endpoint };
    }
}
