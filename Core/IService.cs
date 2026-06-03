namespace Localdev;

/// <summary>A component with a container lifecycle: start, stop,
/// and healthcheck. ECS components, datastores, and the LocalStack
/// instance are all Services.</summary>
public interface IService
{
    string Name { get; }
    IReadOnlyList<string> DependsOn { get; }

    /// <summary>Idempotent — no-op if already running.</summary>
    Task StartAsync(CancellationToken ct = default);

    /// <summary>Idempotent — no-op if already stopped.</summary>
    Task StopAsync(CancellationToken ct = default);

    /// <summary>Returns null when healthy. Called repeatedly until
    /// success or timeout. Services with no meaningful healthcheck
    /// (e.g. workers) can return null once the container is running.</summary>
    Task<Exception?> HealthcheckAsync(CancellationToken ct = default);
}
