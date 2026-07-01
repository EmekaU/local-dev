using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using Microsoft.Extensions.Logging;

namespace Localdev.Services;

/// <summary>A long-running ECS-style container. Builds the Dockerfile,
/// creates the container, starts it, and waits for health.</summary>
internal sealed class EcsService : IService
{
    private readonly EcsComponent _cfg;
    private readonly string _project;
    private readonly string _projectRoot;
    private readonly IDockerClient _docker;
    private readonly ILogger? _logger;
    private string? _containerId;

    public EcsService(
        EcsComponent cfg, string project, string projectRoot,
        IDockerClient docker, ILogger? logger = null)
    {
        _cfg = cfg;
        _project = project;
        _projectRoot = projectRoot;
        _docker = docker;
        _logger = logger;
    }

    public string Name => _cfg.Name;
    public IReadOnlyList<string> DependsOn => _cfg.DependsOn;

    private string ContainerName => Naming.Container(_project, _cfg.Name);
    private string DockerignorePath => Path.Combine(_projectRoot, ".localdev", ".dockerignore");

    /// <summary>Reconciles the container to its Dockerfile: rebuilds the image
    /// (an unchanged build is a cheap cache hit) and recreates the container only
    /// when the image changed or when it is not running.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        var tag = $"localdev-{_project}-{_cfg.Name}:latest";
        var dockerfile = Path.GetFullPath(Path.Combine(_projectRoot, _cfg.Dockerfile));
        var contextDir = Path.GetDirectoryName(dockerfile) ?? ".";

        _logger?.LogInformation("Building {Name} from {Dockerfile}...",
            _cfg.Name, _cfg.Dockerfile);
        var imageId = await _docker.BuildImageAsync(
            contextDir, Path.GetFileName(dockerfile), tag, DockerignorePath, ct);

        var running = (await _docker.ListContainersAsync(ct: ct))
            .FirstOrDefault(c => c.Name == ContainerName);

        if (running is { State: "running" } && running.ImageId == imageId)
        {
            _logger?.LogInformation("{Name} is up to date", _cfg.Name);
            _containerId = running.Id;
            return;
        }

        if (running is not null)
        {
            await _docker.StopContainerAsync(ContainerName, ct);
            await _docker.RemoveContainerAsync(ContainerName, ct);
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
            Networks = [Naming.Network(_project), LocalStackDefaults.NetworkName],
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

    private ContainerHealthcheck? BuildHealthcheck()
    {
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
