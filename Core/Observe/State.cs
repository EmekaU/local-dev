namespace Localdev.Observe;

/// <summary>Snapshot of a running project reconstructed from Docker labels.</summary>
public sealed record State
{
    public required string Project { get; init; }
    public required IReadOnlyList<ServiceState> Services { get; init; }
    public required IReadOnlyList<ResourceState> Resources { get; init; }
}

/// <summary>Observed state of a single service container.</summary>
public sealed record ServiceState
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public bool Running { get; init; }
    public bool Healthy { get; init; }
    public int? HostPort { get; init; }
}

/// <summary>Observed state of a LocalStack resource. Stubbed until
/// the LocalStack library is built.</summary>
public sealed record ResourceState
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public bool Exists { get; init; }
}
