using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using Microsoft.Extensions.Logging;

namespace Localdev.Services;

/// <summary>A long-running ECS-style container. Builds the Dockerfile,
/// creates the container, starts it, and waits for health.</summary>
internal sealed class EcsService(
    EcsComponent cfg,
    string project,
    string projectRoot,
    IDockerClient docker,
    ILogger? logger = null)
    : IService
{
    private string? _containerId;

    public string Name => cfg.Name;
    public IReadOnlyList<string> DependsOn => cfg.DependsOn;

    private string ContainerName => Naming.Container(project, cfg.Name);
    private string DockerIgnorePath => Path.Combine(projectRoot, ".localdev", ".dockerignore");

    /// <summary>Reconciles the container to its config and Dockerfile: rebuilds
    /// the image (an unchanged build is a cheap cache hit) and recreates the
    /// container only when the image changed, the config-derived spec changed
    /// (port, env, volumes, healthcheck), or it is not running.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        var tag = $"localdev-{project}-{cfg.Name}:latest";
        var dockerfile = Path.GetFullPath(Path.Combine(projectRoot, cfg.Dockerfile));
        var contextDir = Path.GetDirectoryName(dockerfile) ?? ".";

        logger?.LogInformation("Building {Name} from {Dockerfile}...",
            cfg.Name, cfg.Dockerfile);
        var imageId = await docker.BuildImageAsync(
            contextDir, Path.GetFileName(dockerfile), tag, DockerIgnorePath, ct);

        var specHash = ComputeSpecHash();
        var running = (await docker.ListContainersAsync(ct: ct))
            .FirstOrDefault(c => c.Name == ContainerName);

        if (running is { State: "running" } && running.ImageId == imageId &&
            running.Labels?.GetValueOrDefault(Labels.SpecHash) == specHash)
        {
            logger?.LogInformation("{Name} is up to date", cfg.Name);
            _containerId = running.Id;
            return;
        }

        if (running is not null)
        {
            await docker.StopContainerAsync(ContainerName, ct);
            await docker.RemoveContainerAsync(ContainerName, ct);
        }

        var spec = new ContainerSpec
        {
            Name = Naming.Container(project, cfg.Name),
            Image = tag,
            Env = cfg.Env.Count > 0 ? cfg.Env : null,
            Ports = cfg.Port > 0
                ? new Dictionary<int, int> { [cfg.Port] = cfg.Port }
                : null,
            Volumes = cfg.Volumes
                .Select(ParseVolume)
                .Where(v => v is not null)
                .Cast<VolumeMount>()
                .ToList(),
            Networks = [Naming.Network(project), LocalStackDefaults.NetworkName],
            Aliases = [cfg.Name],
            Healthcheck = BuildHealthcheck(),
            Labels = new Dictionary<string, string>
            {
                [Labels.ManagedBy] = Labels.ManagedByValue,
                [Labels.Project] = project,
                [Labels.Component] = cfg.Name,
                [Labels.ComponentType] = "ecs",
                [Labels.SpecHash] = specHash
            }
        };

        logger?.LogInformation("Creating container {Name}...", cfg.Name);
        _containerId = await docker.CreateContainerAsync(spec, ct);
        logger?.LogInformation("{Name} started (id={Id})", cfg.Name, _containerId);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await docker.StopContainerAsync(ContainerName, ct);
        await docker.RemoveContainerAsync(ContainerName, ct);
        _containerId = null;
    }

    public async Task<Exception?> HealthcheckAsync(CancellationToken ct)
    {
        try
        {
            var containers = await docker.ListContainersAsync(ct: ct);
            var container = containers.FirstOrDefault(c => c.Name == ContainerName);
            if (container is null)
                return new InvalidOperationException($"Container {cfg.Name} not found");

            if (container.State != "running")
                return new InvalidOperationException(
                    $"Container {cfg.Name} is {container.State}");

            return container.Health is "unhealthy" or "starting"
                ? new InvalidOperationException($"Container {cfg.Name} is {container.Health}")
                : null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private ContainerHealthcheck? BuildHealthcheck()
    {
        if (!string.IsNullOrEmpty(cfg.HealthEndpoint))
        {
            return new ContainerHealthcheck
            {
                Test = ["CMD", "curl", "-f", $"http://localhost:{cfg.Port}/{cfg.HealthEndpoint.TrimStart('/')}"],
                Interval = "10s",
                Timeout = "5s",
                Retries = 5
            };
        }

        return null;
    }

    /// <summary>Hashes every config field that shapes the container (not the
    /// image), so a config edit is detectable on the running container via the
    /// spec-hash label. Dictionary entries are sorted — env order is incidental.</summary>
    internal string ComputeSpecHash()
    {
        var canonical = string.Join('\n',
            cfg.Name,
            cfg.Port.ToString(),
            cfg.HealthEndpoint,
            string.Join(',', cfg.Volumes),
            string.Join(',', cfg.Env.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key}={kv.Value}")));

        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(hash)[..16];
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
