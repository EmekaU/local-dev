using Localdev.Config;
using Localdev.Docker;
using Microsoft.Extensions.Logging;

namespace Localdev.Services;

/// <summary>A long-running ECS-style container. Builds the Dockerfile,
/// creates the container, starts it, and waits for health.</summary>
public sealed class EcsService : IService, ILogProvider
{
    private readonly EcsComponent _cfg;
    private readonly string _project;
    private readonly IDockerClient _docker;
    private readonly ILogger? _logger;
    private string? _containerId;

    public EcsService(
        EcsComponent cfg, string project, IDockerClient docker, ILogger? logger = null)
    {
        _cfg = cfg;
        _project = project;
        _docker = docker;
        _logger = logger;
    }

    public string Name => _cfg.Name;
    public IReadOnlyList<string> DependsOn => _cfg.DependsOn;

    private string ContainerName => Naming.Container(_project, _cfg.Name);

    public async Task StartAsync(CancellationToken ct)
    {
        await StartAsync(forceRebuild: false, ct);
    }

    /// <param name="forceRebuild">When true, rebuilds the Docker image even if
    /// it already exists (used by the `rebuild` command).</param>
    public async Task StartAsync(bool forceRebuild, CancellationToken ct)
    {
        var tag = $"localdev-{_project}-{_cfg.Name}:latest";
        var contextDir = Path.GetDirectoryName(
            Path.GetFullPath(_cfg.Dockerfile)) ?? ".";

        if (forceRebuild || !await _docker.ImageExistsAsync(tag, ct))
        {
            _logger?.LogInformation("Building {Name} from {Dockerfile}...",
                _cfg.Name, _cfg.Dockerfile);
            await _docker.BuildImageAsync(contextDir,
                Path.GetFileName(_cfg.Dockerfile), tag, ct);
        }

        var spec = new ContainerSpec
        {
            Name = Naming.Container(_project, _cfg.Name),
            Image = tag,
            Env = _cfg.Env.Count > 0 ? _cfg.Env : null,
            Ports = _cfg.Port > 0
                ? new Dictionary<int, int> { [_cfg.Port] = 0 }
                : null,
            Volumes = _cfg.Volumes
                .Select(ParseVolume)
                .Where(v => v is not null)
                .Cast<VolumeMount>()
                .ToList(),
            Networks = [Naming.Network(_project), LocalStackManager.NetworkName],
            Aliases = [_cfg.Name],
            Healthcheck = BuildHealthcheck(),
            Labels = new Dictionary<string, string>
            {
                [Labels.ManagedBy] = Labels.ManagedByValue,
                [Labels.Project] = _project,
                [Labels.Component] = _cfg.Name,
                [Labels.ComponentType] = "ecs"
            }
        };

        _logger?.LogInformation("Creating container {Name}...", _cfg.Name);
        _containerId = await _docker.CreateContainerAsync(spec, ct);
        _logger?.LogInformation("{Name} started (id={Id})", _cfg.Name, _containerId);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _docker.StopContainerAsync(ContainerName, ct);
        await _docker.RemoveContainerAsync(ContainerName, ct);
        _containerId = null;
    }

    public async Task<Exception?> HealthcheckAsync(CancellationToken ct)
    {
        try
        {
            // List all containers and filter by name client-side.
            // Docker.DotNet's name filter serialization is unreliable across versions.
            var containers = await _docker.ListContainersAsync(ct: ct);
            var container = containers.FirstOrDefault(c => c.Name == ContainerName);
            if (container is null)
                return new InvalidOperationException($"Container {_cfg.Name} not found");

            if (container.State != "running")
                return new InvalidOperationException(
                    $"Container {_cfg.Name} is {container.State}");

            return container.Health == "unhealthy"
                ? new InvalidOperationException($"Container {_cfg.Name} is unhealthy")
                : null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public async IAsyncEnumerable<string> StreamLogsAsync(
        bool follow, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var line in _docker.StreamLogsAsync(ContainerName, follow, ct))
            yield return line;
    }

    private ContainerHealthcheck? BuildHealthcheck()
    {
        // User-specified healthcheck takes priority.
        if (!string.IsNullOrEmpty(_cfg.HealthEndpoint))
        {
            return new ContainerHealthcheck
            {
                Test = ["CMD", "curl", "-f", $"http://localhost:{_cfg.Port}/{_cfg.HealthEndpoint.TrimStart('/')}"],
                Interval = "10s",
                Timeout = "5s",
                Retries = 5
            };
        }

        // No healthcheck configured — Docker reports "running" immediately.
        // The orchestrator's WaitForHealthy polls HealthcheckAsync which
        // inspects Docker's container state.
        return null;
    }

    private static VolumeMount? ParseVolume(string raw)
    {
        var parts = raw.Split(':');
        if (parts.Length < 2) return null;

        var source = parts[0];
        var target = parts[1];
        var readOnly = parts.Length > 2 && parts[2] == "ro";

        if (source.StartsWith('/') || (source.Length > 1 && source[1] == ':'))
            return new VolumeMount { Source = Path.GetFullPath(source), Target = target, ReadOnly = readOnly };

        return new VolumeMount { Source = source, Target = target, ReadOnly = readOnly };
    }
}
