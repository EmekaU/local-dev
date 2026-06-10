using System.Globalization;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Localdev.Docker;

public sealed class DockerClient : IDockerClient, IDisposable
{
    private readonly DockerClientConfiguration _config;
    private global::Docker.DotNet.DockerClient? _raw;
    private readonly TimeSpan _defaultTimeout;

    /// <param name="defaultTimeout">Every Docker API call is wrapped with
    /// a CancellationTokenSource linked to this timeout. Prevents the tool
    /// from hanging indefinitely on a stuck daemon.</param>
    public DockerClient(DockerClientConfiguration config, TimeSpan? defaultTimeout = null)
    {
        _config = config;
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(30);
    }

    /// <summary>Creates a CancellationTokenSource that cancels both on
    /// the given timeout and on the caller's token.</summary>
    private CancellationTokenSource WithTimeout(TimeSpan? timeout, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? _defaultTimeout);
        return cts;
    }

    /// <summary>Wraps a Docker API call with a friendly error message
    /// when the daemon returns an error status.</summary>
    private static Exception WrapDockerError(Exception ex, string operation, string target)
    {
        if (ex is DockerApiException apiEx)
        {
            var hint = apiEx.StatusCode switch
            {
                System.Net.HttpStatusCode.Conflict =>
                    $"A container or resource named '{target}' already exists. " +
                    "Run `localdev down` to clean up, or `docker rm -f {target}`.",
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

    /// <summary>Resolves the Docker host URI from environment and socket
    /// discovery. Exposed so callers that need raw Docker.DotNet access
    /// (e.g., clean for network/volume listing) can configure themselves.</summary>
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

    public static DockerClient FromEnvironment()
    {
        var endpoint = new Uri(ResolveDockerHost());
        return new DockerClient(new DockerClientConfiguration(endpoint));
    }

    private DockerClient(DockerClientConfiguration config) : this(config, null) { }
    private global::Docker.DotNet.DockerClient Raw => _raw ??= _config.CreateClient();

    // ── Lifecycle ──────────────────────────────────────────────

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

        var started = await Raw.Containers.StartContainerAsync(container.ID,
            new ContainerStartParameters(), cts.Token);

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

    // ── Observation ───────────────────────────────────────────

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

    // ── Images ─────────────────────────────────────────────────

    public async Task PullImageAsync(string image, CancellationToken ct = default)
    {
        var parts = image.Split(':');
        var repo = parts[0];
        var tag = parts.Length > 1 ? parts[1] : "latest";

        using var cts = WithTimeout(TimeSpan.FromSeconds(120), ct);
        await Raw.Images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = repo, Tag = tag },
            null, new Progress<JSONMessage>(), cts.Token);
    }

    public async Task BuildImageAsync(
        string contextDir, string dockerfile, string tag, CancellationToken ct = default)
    {
        // Docker.DotNet's BuildImageFromDockerfileAsync uses a stream of the tar context.
        // Create a tar archive of the context directory on disk and stream it in.
        var tempFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using var cts = WithTimeout(TimeSpan.FromSeconds(300), ct);
            System.Formats.Tar.TarFile.CreateFromDirectory(
                contextDir, tempFile, includeBaseDirectory: false);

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
            try { File.Delete(tempFile); } catch { /* best effort */ }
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

    // ── Networks ───────────────────────────────────────────────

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
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { /* idempotent */ }
    }

    public async Task AttachContainerToNetworkAsync(
        string container, string network, CancellationToken ct = default)
    {
        await Raw.Networks.ConnectNetworkAsync(network,
            new NetworkConnectParameters { Container = container }, ct);
    }

    // ── Volumes ────────────────────────────────────────────────

    public async Task EnsureVolumeAsync(
        string name, Dictionary<string, string>? labels, CancellationToken ct = default)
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

    public async Task RemoveVolumeAsync(string name, CancellationToken ct = default)
    {
        try { await Raw.Volumes.RemoveAsync(name, force: true, ct); }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        { /* idempotent */ }
    }

    // ── Logs ───────────────────────────────────────────────────

    public async IAsyncEnumerable<string> StreamLogsAsync(
        string name, bool follow, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var multiplexed = await Raw.Containers.GetContainerLogsAsync(name,
            false, new ContainerLogsParameters
            {
                ShowStdout = true,
                ShowStderr = true,
                Follow = follow,
                Tail = follow ? "all" : "100"
            }, ct);

        // Use a Channel as the producer/consumer bridge.
        // CopyOutputToAsync (producer) writes demuxed data to separate
        // memory streams. A reader task splits those into lines and
        // posts them to the channel. The enumerator (consumer) yields them.
        var channel = System.Threading.Channels.Channel.CreateUnbounded<string>(
            new System.Threading.Channels.UnboundedChannelOptions
            {
                SingleWriter = false,
                SingleReader = true
            });

        using var stdoutMs = new MemoryStream();
        using var stderrMs = new MemoryStream();

        var copyTask = multiplexed.CopyOutputToAsync(null, stdoutMs, stderrMs, ct);

        // Reader task: polls the memory streams and extracts lines.
        // Uses raw byte reading to avoid StreamReader buffering issues.
        var readerTask = Task.Run(async () =>
        {
            try
            {
                var stdoutBuf = new byte[4096];
                var stdoutPos = 0L;
                var stderrBuf = new byte[4096];
                var stderrPos = 0L;
                var lineBuf = new System.Text.StringBuilder();
                var hasPrefix = false;

                while (!copyTask.IsCompleted || stdoutMs.Length > stdoutPos || stderrMs.Length > stderrPos)
                {
                    ct.ThrowIfCancellationRequested();

                    // Read available stdout bytes
                    if (stdoutMs.Length > stdoutPos)
                    {
                        stdoutMs.Position = stdoutPos;
                        var toRead = (int)Math.Min(stdoutBuf.Length, stdoutMs.Length - stdoutPos);
                        var read = await stdoutMs.ReadAsync(stdoutBuf, 0, toRead, ct);
                        stdoutPos += read;

                        foreach (var ch in System.Text.Encoding.UTF8.GetString(stdoutBuf, 0, read))
                        {
                            if (ch == '\n')
                            {
                                await channel.Writer.WriteAsync(
                                    (hasPrefix ? "[stdout] " : "") + lineBuf.ToString(), ct);
                                lineBuf.Clear();
                                hasPrefix = false;
                            }
                            else if (ch != '\r')
                            {
                                lineBuf.Append(ch);
                            }
                        }
                    }

                    // Read available stderr bytes
                    if (stderrMs.Length > stderrPos)
                    {
                        stderrMs.Position = stderrPos;
                        var toRead = (int)Math.Min(stderrBuf.Length, stderrMs.Length - stderrPos);
                        var read = await stderrMs.ReadAsync(stderrBuf, 0, toRead, ct);
                        stderrPos += read;

                        foreach (var ch in System.Text.Encoding.UTF8.GetString(stderrBuf, 0, read))
                        {
                            if (ch == '\n')
                            {
                                await channel.Writer.WriteAsync(
                                    "[stderr] " + lineBuf.ToString(), ct);
                                lineBuf.Clear();
                            }
                            else if (ch != '\r')
                            {
                                lineBuf.Append(ch);
                            }
                        }
                    }

                    if (stdoutMs.Length <= stdoutPos && stderrMs.Length <= stderrPos && !copyTask.IsCompleted)
                        await Task.Delay(200, ct);
                }

                // Flush any remaining partial line
                if (lineBuf.Length > 0)
                    await channel.Writer.WriteAsync(lineBuf.ToString(), ct);
            }
            catch (OperationCanceledException) { }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, ct);

        // Consumer: yield lines from the channel as they arrive
        await foreach (var line in channel.Reader.ReadAllAsync(ct))
            yield return line;

        await readerTask;
        await copyTask; // observe any exceptions
    }

    // ── docker cp (copy file into container) ──────────────────

    public async Task CopyFileToContainerAsync(
        string containerName, string localPath, string containerPath,
        CancellationToken ct = default)
    {
        var tempTar = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            // Create a tar containing just the single file.
            // Docker extracts the tar contents into containerPath as a directory.
            var fileName = Path.GetFileName(localPath);

            await using var tarStream = File.OpenWrite(tempTar);
            await using var writer = new System.Formats.Tar.TarWriter(tarStream);

            await using var fileStream = File.OpenRead(localPath);
            var entry = new System.Formats.Tar.PaxTarEntry(
                System.Formats.Tar.TarEntryType.RegularFile, fileName)
            {
                DataStream = fileStream
            };
            await writer.WriteEntryAsync(entry, ct);

            // ContainerPath is the target directory; Docker extracts
            // the tar contents into it.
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
            try { File.Delete(tempTar); } catch { /* best effort */ }
        }
    }

    // ── docker exec ────────────────────────────────────────────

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

        // Drain stdout and stderr to memory, then inspect exit code.
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        await stream.CopyOutputToAsync(null, stdout, stderr, cts.Token);

        var inspect = await Raw.Exec.InspectContainerExecAsync(exec.ID, cts.Token);
        return inspect.ExitCode;
    }

    // ── docker exec (interactive) ──────────────────────────────

    public async Task<long> ExecInteractiveAsync(
        string containerName, string[] command, CancellationToken ct = default)
    {
        var exec = await Raw.Exec.ExecCreateContainerAsync(containerName,
            new ContainerExecCreateParameters
            {
                Cmd = command.ToList(),
                AttachStdin = true,
                AttachStdout = true,
                AttachStderr = true,
                Tty = true
            }, ct);

        using var stream = await Raw.Exec.StartAndAttachContainerExecAsync(
            exec.ID, true, ct);

        // Three concurrent streams:
        //   Console stdin  → container stdin
        //   container stdout → Console.Out
        //   container stderr → Console.Error
        var consoleStdin = Console.OpenStandardInput();
        var consoleStdout = Console.OpenStandardOutput();
        var consoleStderr = Console.OpenStandardError();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Stdin pump: read console, write to container
        var stdinTask = Task.Run(async () =>
        {
            var buf = new byte[8192];
            try
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    var read = await consoleStdin.ReadAsync(buf, cts.Token);
                    if (read == 0) break;
                    await stream.WriteAsync(buf, 0, read, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }, cts.Token);

        // Stdout/stderr pump: container output → console
        // Docker.DotNet's CopyOutputToAsync demuxes stdout/stderr from
        // the multiplexed stream and writes to the target streams.
        var outputTask = stream.CopyOutputToAsync(
            null,          // stdin target (not used — we're pumping manually)
            consoleStdout, // stdout
            consoleStderr, // stderr
            cts.Token);

        // Wait for output to finish (container exits or detaches)
        await outputTask;

        // Signal stdin pump to stop
        cts.Cancel();
        try { await stdinTask; } catch { }

        var inspect = await Raw.Exec.InspectContainerExecAsync(exec.ID, ct);
        return inspect.ExitCode;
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
            // Aliases on the primary network must be set at creation time via
            // NetworkingConfig; additional networks get them on ConnectNetworkAsync.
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
