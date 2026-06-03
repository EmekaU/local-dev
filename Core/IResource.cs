namespace Localdev;

/// <summary>Declarative state inside LocalStack — S3 buckets, SQS
/// queues, SNS topics. Resources have no container lifecycle of their
/// own; they exist or they don't. AWS clients are injected at
/// construction time, so the orchestrator never sees client types.</summary>
public interface IResource
{
    string Name { get; }
    string Type { get; }
    IReadOnlyList<string> DependsOn { get; }

    /// <summary>Idempotent — no-op if already provisioned.</summary>
    Task CreateAsync(CancellationToken ct = default);

    /// <summary>Idempotent — no-op if already removed.</summary>
    Task DeleteAsync(CancellationToken ct = default);
}
