using System.Globalization;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Localdev.Docker;

public sealed class DockerClient : IDockerClient, IDisposable
{
    private readonly DockerClientConfiguration _config;
    private global::Docker.DotNet.DockerClient? _raw;

    public static DockerClient FromEnvironment()
    {
        // Docker.DotNet reads DOCKER_HOST from the environment.
        // Colima (macOS) stores its socket at ~/.colima/default/docker.sock
        // and the docker CLI finds it via contexts, not DOCKER_HOST.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_HOST")))
        {
            var colimaSocket = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".colima", "default", "docker.sock");

            if (File.Exists(colimaSocket))
                Environment.SetEnvironmentVariable(
                    "DOCKER_HOST", $"unix://{colimaSocket}");
        }

        return new DockerClient(new DockerClientConfiguration());
    }

    private DockerClient(DockerClientConfiguration config) => _config = config;
    private global::Docker.DotNet.DockerClient Raw => _raw ??= _config.CreateClient();

    // ── Lifecycle ──────────────────────────────────────────────

    public async Task PingAsync(CancellationToken ct = default)
    {
        var raw = Raw;
        try { await raw.System.PingAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DockerConnectionException(
                "Could not connect to Docker. " +
                "Is Docker running? Try `docker ps` to check. " +
                "On Mac with Colima: `colima start`. " +
                "On WSL: ensure Docker is installed and running.", ex);
        }
    }

    public async Task<string> CreateContainerAsync(ContainerSpec spec, CancellationToken ct)
    {
        var createParams = ToCreateParameters(spec);
        var container = await Raw.Containers.CreateContainerAsync(createParams, ct);

        if (spec.Networks is { Count: > 1 })
        {
            for (var i = 1; i < spec.Networks.Count; i++)
            {
                await Raw.Networks.ConnectNetworkAsync(spec.Networks[i],
                    new NetworkConnectParameters { Container = container.ID }, ct);
            }
        }

        var started = await Raw.Containers.StartContainerAsync(container.ID,
            new ContainerStartParameters(), ct);

        if (!started)
            throw new InvalidOperationException(
                $"Container {spec.Name} ({container.ID}) failed to start");

        return container.ID;
    }

    public async Task StopContainerAsync(string name, CancellationToken ct)
    {
        try { await Raw.Containers.StopContainerAsync(name, new ContainerStopParameters(), ct); }
        catch (DockerContainerNotFoundException) { /* idempotent */ }
    }

    public async Task RemoveContainerAsync(string name, CancellationToken ct)
    {
        try
        {
            await Raw.Containers.RemoveContainerAsync(name,
                new ContainerRemoveParameters { Force = true }, ct);
        }
        catch (DockerContainerNotFoundException) { /* idempotent */ }
    }

    // ── Observation ───────────────────────────────────────────

    public async Task<List<ContainerInfo>> ListContainersAsync(
        Dictionary<string, string>? labelFilters, CancellationToken ct)
    {
        var filters = new Dictionary<string, IDictionary<string, bool>>();
        if (labelFilters is not null)
        {
            foreach (var (key, value) in labelFilters)
                filters["label"] = new Dictionary<string, bool> { [$"{key}={value}"] = true };
        }

        var containers = await Raw.Containers.ListContainersAsync(
            new ContainersListParameters { All = true, Filters = filters }, ct);

        return containers.Select(ToContainerInfo).ToList();
    }

    // ── Images ─────────────────────────────────────────────────

    public async Task PullImageAsync(string image, CancellationToken ct)
    {
        var parts = image.Split(':');
        var repo = parts[0];
        var tag = parts.Length > 1 ? parts[1] : "latest";

        await Raw.Images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = repo, Tag = tag },
            null, new Progress<JSONMessage>(), ct);
    }

    public Task BuildImageAsync(
        string contextDir, string dockerfile, string tag, CancellationToken ct)
    {
        // Docker.DotNet's BuildImageFromDockerfileAsync uses a stream of the tar context.
        // Create a tar archive of the context directory on disk and stream it in.
        var tempFile = Path.GetTempFileName();
        try
        {
            System.Formats.Tar.TarFile.CreateFromDirectory(
                tempFile, contextDir, includeBaseDirectory: false);

            using var stream = File.OpenRead(tempFile);
            return Raw.Images.BuildImageFromDockerfileAsync(
                new ImageBuildParameters
                {
                    Dockerfile = dockerfile,
                    Tags = [tag],
                    ForceRemove = true
                },
                stream,
                authConfigs: null,
                headers: null,
                progress: new Progress<JSONMessage>(),
                cancellationToken: ct);
        }
        finally
        {
            try { File.Delete(tempFile); } catch { /* best effort */ }
        }
    }

    public async Task<bool> ImageExistsAsync(string image, CancellationToken ct)
    {
        try
        {
            await Raw.Images.InspectImageAsync(image, ct);
            return true;
        }
        catch (DockerImageNotFoundException)
        {
            return false;
        }
    }

    // ── Networks ───────────────────────────────────────────────

    public async Task EnsureNetworkAsync(
        string name, Dictionary<string, string>? labels, CancellationToken ct)
    {
        try { await Raw.Networks.InspectNetworkAsync(name, ct); }
        catch (DockerNetworkNotFoundException)
        {
            await Raw.Networks.CreateNetworkAsync(new NetworksCreateParameters
            {
                Name = name,
                Driver = "bridge",
                Labels = labels
            }, ct);
        }
    }

    public async Task RemoveNetworkAsync(string name, CancellationToken ct)
    {
        try { await Raw.Networks.DeleteNetworkAsync(name, ct); }
        catch (DockerNetworkNotFoundException) { /* idempotent */ }
    }

    public async Task AttachContainerToNetworkAsync(
        string container, string network, CancellationToken ct)
    {
        await Raw.Networks.ConnectNetworkAsync(network,
            new NetworkConnectParameters { Container = container }, ct);
    }

    // ── Volumes ────────────────────────────────────────────────

    public async Task EnsureVolumeAsync(
        string name, Dictionary<string, string>? labels, CancellationToken ct)
    {
        try { await Raw.Volumes.InspectAsync(name, ct); }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await Raw.Volumes.CreateAsync(new VolumesCreateParameters
            {
                Name = name,
                Labels = labels
            }, ct);
        }
    }

    public async Task RemoveVolumeAsync(string name, CancellationToken ct)
    {
        try { await Raw.Volumes.RemoveAsync(name, force: true, ct); }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        { /* idempotent */ }
    }

    // ── Logs ───────────────────────────────────────────────────

    public async Task StreamLogsAsync(
        string name, bool follow, Stream output, CancellationToken ct)
    {
        using var stream = await Raw.Containers.GetContainerLogsAsync(name,
            false, new ContainerLogsParameters
            {
                ShowStdout = true,
                ShowStderr = true,
                Follow = follow,
                Tail = follow ? "all" : "100"
            }, ct);

        await stream.CopyOutputToAsync(null, output, output, ct);
    }

    // ── helpers ────────────────────────────────────────────────

    internal static TimeSpan? ParseDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        if (text.EndsWith("ms") &&
            int.TryParse(text[..^2], NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
            return TimeSpan.FromMilliseconds(ms);

        if (text.EndsWith('s') &&
            int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var s))
            return TimeSpan.FromSeconds(s);

        if (text.EndsWith('m') &&
            int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var m))
            return TimeSpan.FromMinutes(m);

        if (text.EndsWith('h') &&
            int.TryParse(text[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var h))
            return TimeSpan.FromHours(h);

        return null;
    }

    public void Dispose() { _raw?.Dispose(); _raw = null; }

    // ── internal helpers exposed for testing ──────────────────

    internal static CreateContainerParameters ToCreateParameters(ContainerSpec spec)
    {
        return new CreateContainerParameters
        {
            Name = spec.Name,
            Image = spec.Image,
            Cmd = spec.Cmd,
            Env = spec.Env?.Select(kv => $"{kv.Key}={kv.Value}").ToList(),
            ExposedPorts = spec.Ports?.ToDictionary(
                p => $"{p.Key}/tcp", _ => default(EmptyStruct)),
            HostConfig = new HostConfig
            {
                PortBindings = spec.Ports?.ToDictionary(
                    p => $"{p.Key}/tcp",
                    p => (IList<PortBinding>) [new() { HostPort = p.Value == 0 ? "" : $"{p.Value}" }]),
                Binds = spec.Volumes
                    ?.Where(v => !v.Source.Contains('/'))
                    .Select(v => $"{v.Source}:{v.Target}").ToList(),
                Mounts = spec.Volumes?.Where(v => v.Source.Contains('/'))
                    .Select(v => new Mount
                    {
                        Type = "bind",
                        Source = v.Source,
                        Target = v.Target,
                        ReadOnly = v.ReadOnly
                    }).ToList(),
                NetworkMode = spec.Networks is { Count: > 0 } ? spec.Networks[0] : null
            },
            Labels = spec.Labels,
            Healthcheck = spec.Healthcheck is not null
                ? new HealthConfig
                {
                    Test = spec.Healthcheck.Test,
                    Interval = ParseDuration(spec.Healthcheck.Interval) ?? TimeSpan.FromSeconds(30),
                    Timeout = ParseDuration(spec.Healthcheck.Timeout) ?? TimeSpan.FromSeconds(5),
                    Retries = spec.Healthcheck.Retries
                }
                : null
        };
    }

    internal static ContainerInfo ToContainerInfo(ContainerListResponse c)
    {
        return new ContainerInfo
        {
            Id = c.ID,
            Name = c.Names.FirstOrDefault()?.TrimStart('/') ?? "",
            State = c.State,
            Health = c.Status.Contains("(unhealthy)") ? "unhealthy" :
                     c.Status.Contains("(healthy)") ? "healthy" : null,
            Ports = c.Ports?.ToDictionary(p => (int)p.PrivatePort, p => (int)p.PublicPort),
            Labels = c.Labels?.ToDictionary(kv => kv.Key, kv => kv.Value)
        };
    }
}

/// <summary>Thrown when the Docker daemon is unreachable.</summary>
public class DockerConnectionException(string message, Exception inner)
    : Exception(message, inner);
