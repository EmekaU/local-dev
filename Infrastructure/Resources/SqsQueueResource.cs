using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;

namespace Localdev.Resources;

internal sealed class SqsQueueResource : IResource, IEnvContributor
{
    private readonly SQSQueue _cfg;
    private readonly string _project;
    private readonly IQueueGateway _localStack;

    public SqsQueueResource(SQSQueue cfg, string project, IQueueGateway localStack)
    {
        _cfg = cfg;
        _project = project;
        _localStack = localStack;
    }

    public string Name => _cfg.Name;
    public string Type => "sqs";
    public IReadOnlyList<string> DependsOn => [];

    private string PhysicalName => Naming.Resource(_project, _cfg.Name);

    public Task CreateAsync(CancellationToken ct) =>
        _localStack.CreateQueueAsync(PhysicalName, _cfg.DLQ, ct);

    public Task DeleteAsync(CancellationToken ct) =>
        _localStack.DeleteQueueAsync(PhysicalName, ct);

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        if (string.IsNullOrEmpty(_cfg.ParamName))
            return new Dictionary<string, string>();

        var url = $"{LocalStackDefaults.HostEndpoint}/000000000000/{PhysicalName}";
        return new Dictionary<string, string> { [_cfg.ParamName] = url };
    }
}
