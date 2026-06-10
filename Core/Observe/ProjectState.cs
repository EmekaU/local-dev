using System.Text.Json;
using System.Text.Json.Serialization;

namespace Localdev.Observe;

/// <summary>Per-project state persisted alongside the config in
/// .localdev/state.json. Reconstructed from Docker labels on every
/// command, but written to disk so the tool can answer questions even
/// when Docker is unreachable (e.g. "what port was my API assigned?").</summary>
public sealed record ProjectState
{
    /// <summary>Project name.</summary>
    public required string Project { get; init; }

    /// <summary>When the last `localdev up` completed successfully.</summary>
    public DateTimeOffset? LastUpAt { get; init; }

    /// <summary>SHA-256 hash of the config YAML at last up, for drift detection.</summary>
    public string? ConfigHash { get; init; }

    /// <summary>Services running at last up.</summary>
    public List<ProjectStateService> Services { get; init; } = [];

    /// <summary>Resources provisioned at last up.</summary>
    public List<ProjectStateResource> Resources { get; init; } = [];

    public static ProjectState FromObserverState(State state, string? configHash = null) =>
        new()
        {
            Project = state.Project,
            LastUpAt = DateTimeOffset.UtcNow,
            ConfigHash = configHash,
            Services = state.Services.Select(s => new ProjectStateService
            {
                Name = s.Name,
                Type = s.Type,
                Port = s.HostPort
            }).ToList(),
            Resources = state.Resources.Select(r => new ProjectStateResource
            {
                Name = r.Name,
                Type = r.Type
            }).ToList()
        };

    public static ProjectState Empty(string project) => new() { Project = project };

    // ── Persistence ────────────────────────────────────────────

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Loads state from .localdev/state.json, or returns an empty
    /// state if the file doesn't exist.</summary>
    public static async Task<ProjectState> LoadAsync(
        string projectRoot, CancellationToken ct = default)
    {
        var path = GetPath(projectRoot);
        if (!File.Exists(path))
            return new ProjectState { Project = "unknown" };

        var json = await File.ReadAllTextAsync(path, ct);
        return JsonSerializer.Deserialize<ProjectState>(json, JsonOptions)
               ?? new ProjectState { Project = "unknown" };
    }

    /// <summary>Writes state to .localdev/state.json.</summary>
    public async Task SaveAsync(
        string projectRoot, CancellationToken ct = default)
    {
        var path = GetPath(projectRoot);
        var dir = Path.GetDirectoryName(path);
        if (dir is not null) Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(this, JsonOptions);
        await File.WriteAllTextAsync(path, json, ct);
    }

    private static string GetPath(string projectRoot) =>
        Path.Combine(projectRoot, ".localdev", "state.json");
}

/// <summary>Snapshot of a service at last up.</summary>
public sealed record ProjectStateService
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public int? Port { get; init; }
}

/// <summary>Snapshot of a resource at last up.</summary>
public sealed record ProjectStateResource
{
    public required string Name { get; init; }
    public required string Type { get; init; }
}
