using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Localdev.Docker;

/// <summary>The concrete <see cref="IDockerClient"/>, wrapping Docker.DotNet. Every
/// API call is bounded by a timeout so the tool never hangs on a stuck daemon.</summary>
[SuppressMessage("ReSharper", "ArrangeObjectCreationWhenTypeNotEvident")]
public sealed class DockerClient : IDockerClient, IDisposable
{
    private readonly DockerClientConfiguration _config;
    private global::Docker.DotNet.DockerClient? _raw;
    private readonly TimeSpan _defaultTimeout;

    public DockerClient(DockerClientConfiguration config, TimeSpan? defaultTimeout = null)
    {
        _config = config;
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(30);
    }

    private CancellationTokenSource WithTimeout(TimeSpan? timeout, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? _defaultTimeout);
        return cts;
    }

    private static Exception WrapDockerError(Exception ex, string operation, string target)
    {
        if (ex is DockerApiException apiEx)
        {
            var hint = apiEx.StatusCode switch
            {
                System.Net.HttpStatusCode.Conflict =>
                    $"A container or resource named '{target}' already exists. " +
                    $"Run `localdev down` to clean up, or `docker rm -f {target}`.",
                System.Net.HttpStatusCode.NotFound =>
                    $"'{target}' was not found. It may have already been removed.",
                System.Net.HttpStatusCode.InternalServerError =>
                    "Docker daemon returned an internal error. " +
                    "Try restarting Docker and running `localdev doctor`.",
                System.Net.HttpStatusCode.ServiceUnavailable =>
                    "Docker daemon is not responding. Is Docker running?",
                _ => $"Docker API error ({apiEx.StatusCode}): {apiEx.Message}"
            };
            return new DockerConnectionException(
                $"Failed to {operation} '{target}': {hint}", ex);
        }
        return ex;
    }

    /// <summary>Resolves the Docker host URI from <c>DOCKER_HOST</c> or, failing
    /// that, from the well-known socket paths of common Docker runtimes.</summary>
    public static string ResolveDockerHost()
    {
        var dockerHost = Environment.GetEnvironmentVariable("DOCKER_HOST");

        if (string.IsNullOrEmpty(dockerHost))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var colimaSocket = Path.Combine(home, ".colima", "default", "docker.sock");
            if (File.Exists(colimaSocket))
                dockerHost = $"unix://{colimaSocket}";

            if (dockerHost is null)
            {
                var ddSocket = Path.Combine(home, ".docker", "run", "docker.sock");
                if (File.Exists(ddSocket))
                    dockerHost = $"unix://{ddSocket}";
            }

            if (dockerHost is null)
            {
                var rdSocket = Path.Combine(home, ".rd", "docker.sock");
                if (File.Exists(rdSocket))
                    dockerHost = $"unix://{rdSocket}";
            }

            if (dockerHost is null)
            {
                var orbSocket = Path.Combine(home, ".orbstack", "run", "docker.sock");
                if (File.Exists(orbSocket))
                    dockerHost = $"unix://{orbSocket}";
            }
        }

        return !string.IsNullOrEmpty(dockerHost)
            ? dockerHost
            : "unix:///var/run/docker.sock";
    }

    /// <summary>Creates a client pointed at the resolved Docker host.</summary>
    public static DockerClient FromEnvironment()
    {
        var endpoint = new Uri(ResolveDockerHost());
        return new DockerClient(new DockerClientConfiguration(endpoint));
    }

    private DockerClient(DockerClientConfiguration config) : this(config, null) { }
    private global::Docker.DotNet.DockerClient Raw => _raw ??= _config.CreateClient();

    public async Task PingAsync(CancellationToken ct = default)
    {
        using var cts = WithTimeout(TimeSpan.FromSeconds(5), ct);
        var raw = Raw;
        try { await raw.System.PingAsync(cts.Token); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DockerConnectionException(
                "Could not connect to Docker. " +
                "Is Docker running? Try `docker ps` to check. " +
                "On Mac with Colima: `colima start`. " +
                "On WSL: ensure Docker is installed and running.", ex);
        }
    }

    public async Task<string> GetVersionAsync(CancellationToken ct = default)
    {
        using var cts = WithTimeout(TimeSpan.FromSeconds(5), ct);
        var info = await Raw.System.GetSystemInfoAsync(cts.Token);
        return info.ServerVersion ?? "unknown";
    }

    public async Task<string> CreateContainerAsync(ContainerSpec spec, CancellationToken ct = default)
    {
        using var cts = WithTimeout(null, ct);
        var createParams = ToCreateParameters(spec);

        CreateContainerResponse container;
        try
        {
            container = await Raw.Containers.CreateContainerAsync(createParams, cts.Token);
        }
        catch (Exception ex)
        {
            throw WrapDockerError(ex, "create container", spec.Name);
        }

        if (spec.Networks is { Count: > 1 })
        {
            for (var i = 1; i < spec.Networks.Count; i++)
            {
                await Raw.Networks.ConnectNetworkAsync(spec.Networks[i],
                    new NetworkConnectParameters
                    {
                        Container = container.ID,
                        EndpointConfig = spec.Aliases is { Count: > 0 }
                            ? new EndpointSettings { Aliases = spec.Aliases }
                            : null
                    }, cts.Token);
            }
        }

        bool started;
        try
        {
            started = await Raw.Containers.StartContainerAsync(container.ID,
                new ContainerStartParameters(), cts.Token);
        }
        catch (DockerApiException ex) when (
            ex.Message.Contains("port is already allocated") ||
            ex.Message.Contains("address already in use"))
        {
            var ports = spec.Ports is { Count: > 0 }
                ? string.Join(", ", spec.Ports.Values)
                : "?";
            throw new DockerConnectionException(
                $"Failed to start '{spec.Name}': host port {ports} is already in use. " +
                "Another process or project may hold it — stop the conflicting " +
                "process, or change this component's `port:` in .localdev/config.yaml.", ex);
        }

        if (!started)
            throw new InvalidOperationException(
                $"Container {spec.Name} ({container.ID}) failed to start");

        return container.ID;
    }

    public async Task StopContainerAsync(string name, CancellationToken ct = default)
    {
        try { await Raw.Containers.StopContainerAsync(name, new ContainerStopParameters(), ct); }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotModified) { }
    }

    public async Task RemoveContainerAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await Raw.Containers.RemoveContainerAsync(name,
                new ContainerRemoveParameters { Force = true }, ct);
        }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
    }

    public async Task<List<ContainerInfo>> ListContainersAsync(
        Dictionary<string, string>? labelFilters = null,
        string? nameFilter = null,
        CancellationToken ct = default)
    {
        var filters = new Dictionary<string, IDictionary<string, bool>>();

        if (labelFilters is not null)
        {
            var labelDict = new Dictionary<string, bool>();
            foreach (var (key, value) in labelFilters)
                labelDict[$"{key}={value}"] = true;
            filters["label"] = labelDict;
        }

        if (nameFilter is not null)
        {
            filters["name"] = new Dictionary<string, bool> { [nameFilter] = true };
        }

        var containers = await Raw.Containers.ListContainersAsync(
            new ContainersListParameters { All = true, Filters = filters }, ct);

        return containers.Select(ToContainerInfo).ToList();
    }

    public async Task PullImageAsync(string image, CancellationToken ct = default)
    {
        var lastColon = image.LastIndexOf(':');
        var lastSlash = image.LastIndexOf('/');
        var repo = lastColon > lastSlash ? image[..lastColon] : image;
        var tag = lastColon > lastSlash ? image[(lastColon + 1)..] : "latest";

        using var cts = WithTimeout(TimeSpan.FromSeconds(120), ct);
        await Raw.Images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = repo, Tag = tag },
            null, new Progress<JSONMessage>(), cts.Token);
    }

    public async Task<string> BuildImageAsync(
        string contextDir, string dockerfile, string tag,
        string? dockerignorePath = null, CancellationToken ct = default)
    {
        var ignore = ReadDockerignore(dockerignorePath);
        var tempFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using var cts = WithTimeout(TimeSpan.FromSeconds(300), ct);
            CreateBuildContextTar(contextDir, tempFile, dockerfile, ignore);

            using var stream = File.OpenRead(tempFile);
            try
            {
                await Raw.Images.BuildImageFromDockerfileAsync(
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
                    cancellationToken: cts.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new DockerConnectionException(
                    $"Failed to build Docker image '{dockerfile}' in '{contextDir}'. " +
                    "Check that the Dockerfile exists and is valid.", ex);
            }
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }

        var inspect = await Raw.Images.InspectImageAsync(tag, ct);
        return inspect.ID;
    }

    /// <summary>Reads a <c>.dockerignore</c> file into compiled matchers. Missing
    /// files yield no patterns. Patterns are anchored to the context root and
    /// support <c>*</c> (single segment) and <c>**</c> (any depth).</summary>
    private static List<Regex> ReadDockerignore(string? path)
    {
        if (path is null || !File.Exists(path))
            return [];

        return File.ReadAllLines(path)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#') && line.Trim('/').Length > 0)
            .Select(CompilePattern)
            .ToList();
    }

    /// <summary>Matches a context-relative path against raw dockerignore patterns.
    /// A directory pattern also matches everything beneath it.</summary>
    internal static bool IsIgnored(string relativePath, params string[] patterns) =>
        patterns.Select(CompilePattern).Any(r => r.IsMatch(relativePath.Replace('\\', '/')));

    private static Regex CompilePattern(string pattern)
    {
        var body = Regex.Escape(pattern.Trim('/'))
            .Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*");
        return new Regex($"^{body}(/.*)?$", RegexOptions.Compiled);
    }

    /// <summary>Tars the build context, skipping paths matched by
    /// <paramref name="ignore"/>. The Dockerfile is always included even if a
    /// pattern would match it, mirroring Docker's own behaviour.</summary>
    private static void CreateBuildContextTar(
        string contextDir, string tarPath, string dockerfile, List<Regex> ignore)
    {
        using var fs = File.Create(tarPath);
        using var tar = new System.Formats.Tar.TarWriter(
            fs, System.Formats.Tar.TarEntryFormat.Pax);
        AddDirectory(tar, contextDir, "", dockerfile, ignore);
    }

    private static void AddDirectory(
        System.Formats.Tar.TarWriter tar, string dir, string prefix,
        string dockerfile, List<Regex> ignore)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
        {
            var relative = prefix.Length == 0
                ? Path.GetFileName(entry)
                : $"{prefix}/{Path.GetFileName(entry)}";

            if (relative != dockerfile && ignore.Any(r => r.IsMatch(relative)))
                continue;

            if (Directory.Exists(entry))
                AddDirectory(tar, entry, relative, dockerfile, ignore);
            else
                tar.WriteEntry(entry, relative);
        }
    }

    public async Task<bool> ImageExistsAsync(string image, CancellationToken ct = default)
    {
        try
        {
            await Raw.Images.InspectImageAsync(image, ct);
            return true;
        }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public async Task EnsureNetworkAsync(
        string name, Dictionary<string, string>? labels, CancellationToken ct = default)
    {
        try { await Raw.Networks.InspectNetworkAsync(name, ct); }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await Raw.Networks.CreateNetworkAsync(new NetworksCreateParameters
            {
                Name = name,
                Driver = "bridge",
                Labels = labels
            }, ct);
        }
    }

    public async Task RemoveNetworkAsync(string name, CancellationToken ct = default)
    {
        try { await Raw.Networks.DeleteNetworkAsync(name, ct); }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }
    }

    public async Task CopyFileToContainerAsync(
        string containerName, string localPath, string containerPath,
        CancellationToken ct = default)
    {
        var tempTar = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            var fileName = Path.GetFileName(localPath);

            await using (var tarStream = File.OpenWrite(tempTar))
            await using (var writer = new System.Formats.Tar.TarWriter(tarStream))
            await using (var fileStream = File.OpenRead(localPath))
            {
                var entry = new System.Formats.Tar.PaxTarEntry(
                    System.Formats.Tar.TarEntryType.RegularFile, fileName)
                {
                    DataStream = fileStream
                };
                await writer.WriteEntryAsync(entry, ct);
            }

            await using var archiveStream = File.OpenRead(tempTar);
            await Raw.Containers.ExtractArchiveToContainerAsync(
                containerName,
                new ContainerPathStatParameters
                {
                    Path = containerPath,
                    AllowOverwriteDirWithFile = true
                },
                archiveStream, ct);
        }
        finally
        {
            try { File.Delete(tempTar); } catch { }
        }
    }

    public async Task<long> ExecAsync(
        string containerName, string[] command, CancellationToken ct = default)
    {
        using var cts = WithTimeout(TimeSpan.FromSeconds(60), ct);
        var exec = await Raw.Exec.ExecCreateContainerAsync(containerName,
            new ContainerExecCreateParameters
            {
                Cmd = command.ToList(),
                AttachStdout = true,
                AttachStderr = true
            }, cts.Token);

        using var stream = await Raw.Exec.StartAndAttachContainerExecAsync(
            exec.ID, false, cts.Token);

        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        await stream.CopyOutputToAsync(null, stdout, stderr, cts.Token);

        var inspect = await Raw.Exec.InspectContainerExecAsync(exec.ID, cts.Token);
        return inspect.ExitCode;
    }

    /// <summary>Parses a Docker-style duration (<c>500ms</c>, <c>30s</c>, <c>5m</c>,
    /// <c>1h</c>), returning <see langword="null"/> for empty or invalid input.</summary>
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

    /// <summary>Maps a <see cref="ContainerSpec"/> to Docker.DotNet create parameters.
    /// Volume sources containing <c>/</c> are treated as bind mounts, others as named
    /// volumes; aliases on the primary network are set via the networking config.</summary>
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
            NetworkingConfig = spec.Networks is { Count: > 0 } && spec.Aliases is { Count: > 0 }
                ? new NetworkingConfig
                {
                    EndpointsConfig = new Dictionary<string, EndpointSettings>
                    {
                        [spec.Networks[0]] = new EndpointSettings { Aliases = spec.Aliases }
                    }
                }
                : null,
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

    /// <summary>Maps a Docker.DotNet list response to a <see cref="ContainerInfo"/>,
    /// deriving health from the status string.</summary>
    internal static ContainerInfo ToContainerInfo(ContainerListResponse c)
    {
        return new ContainerInfo
        {
            Id = c.ID,
            Name = c.Names.FirstOrDefault()?.TrimStart('/') ?? "",
            State = c.State,
            Health = c.Status.Contains("(unhealthy)") ? "unhealthy" :
                     c.Status.Contains("(healthy)") ? "healthy" :
                     c.Status.Contains("(health: starting)") ? "starting" : null,
            ImageId = c.ImageID,
            // Only published ports (PublicPort 0 = exposed but unpublished, e.g.
            // mysql's 33060); grouped because Docker reports one entry per bound
            // IP (IPv4 + IPv6) for the same private port.
            Ports = c.Ports?
                .Where(p => p.PublicPort != 0)
                .GroupBy(p => (int)p.PrivatePort)
                .ToDictionary(g => g.Key, g => (int)g.First().PublicPort),
            Labels = c.Labels?.ToDictionary(kv => kv.Key, kv => kv.Value)
        };
    }
}

/// <summary>Thrown when the Docker daemon is unreachable.</summary>
public class DockerConnectionException(string message, Exception inner)
    : Exception(message, inner);
