namespace Localdev.Docker;

/// <summary>Domain model for a container to create. Decouples callers
/// from Docker.DotNet configuration types.</summary>
public sealed record ContainerSpec
{
    public required string Name { get; init; }
    public required string Image { get; init; }
    public List<string>? Cmd { get; init; }
    public Dictionary<string, string>? Env { get; init; }

    /// <summary>Container port → host port. 0 = auto-assign.</summary>
    public Dictionary<int, int>? Ports { get; init; }

    public List<VolumeMount>? Volumes { get; init; }
    public List<string>? Networks { get; init; }

    /// <summary>Extra DNS names for this container on every network it joins.
    /// Lets other containers reach it by a short, stable name (e.g. "primary-db"
    /// or "localstack") instead of its full container name.</summary>
    public List<string>? Aliases { get; init; }

    public Dictionary<string, string>? Labels { get; init; }
    public ContainerHealthcheck? Healthcheck { get; init; }
}

/// <summary>A bind mount or named volume.</summary>
public sealed record VolumeMount
{
    public required string Source { get; init; }
    public required string Target { get; init; }
    public bool ReadOnly { get; init; }
}

/// <summary>Docker engine healthcheck. Higher-level healthchecks
/// live in <see cref="IService"/>; this is the Docker primitive.</summary>
public sealed record ContainerHealthcheck
{
    public required List<string> Test { get; init; }
    public string? Interval { get; init; }
    public string? Timeout { get; init; }
    public int Retries { get; init; }
}

/// <summary>Snapshot of a running container returned by list operations.</summary>
public sealed record ContainerInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string State { get; init; }
    public string? Health { get; init; }

    /// <summary>The id of the image the container was created from, used to
    /// detect when a rebuilt image no longer matches the running container.</summary>
    public string? ImageId { get; init; }

    public Dictionary<int, int>? Ports { get; init; }
    public Dictionary<string, string>? Labels { get; init; }
}
