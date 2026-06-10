namespace Localdev.Docker;

/// <summary>The Docker operations localdev needs. Narrow interface
/// for testability — callers never depend on Docker.DotNet directly.</summary>
public interface IDockerClient
{
    /// <summary>Verifies the Docker daemon is reachable.</summary>
    Task PingAsync(CancellationToken ct = default);

    /// <summary>Returns the Docker server version string.</summary>
    Task<string> GetVersionAsync(CancellationToken ct = default);

    Task<string> CreateContainerAsync(ContainerSpec spec, CancellationToken ct = default);
    Task StopContainerAsync(string name, CancellationToken ct = default);
    Task RemoveContainerAsync(string name, CancellationToken ct = default);
    Task<List<ContainerInfo>> ListContainersAsync(
        Dictionary<string, string>? labelFilters = null,
        string? nameFilter = null,
        CancellationToken ct = default);

    Task PullImageAsync(string image, CancellationToken ct = default);
    Task BuildImageAsync(string contextDir, string dockerfile, string tag,
        CancellationToken ct = default);
    Task<bool> ImageExistsAsync(string image, CancellationToken ct = default);

    Task EnsureNetworkAsync(string name, Dictionary<string, string>? labels = null,
        CancellationToken ct = default);
    Task RemoveNetworkAsync(string name, CancellationToken ct = default);
    Task AttachContainerToNetworkAsync(string container, string network,
        CancellationToken ct = default);

    Task EnsureVolumeAsync(string name, Dictionary<string, string>? labels = null,
        CancellationToken ct = default);
    Task RemoveVolumeAsync(string name, CancellationToken ct = default);

    /// <summary>Streams container logs as lines. For follow, the stream
    /// remains open until the container exits or cancellation is requested.</summary>
    IAsyncEnumerable<string> StreamLogsAsync(string name, bool follow,
        CancellationToken ct = default);

    /// <summary>Equivalent to `docker cp` — copies a local file into
    /// <paramref name="containerPath"/> inside the container.</summary>
    Task CopyFileToContainerAsync(string containerName, string localPath,
        string containerPath, CancellationToken ct = default);

    /// <summary>Equivalent to `docker exec`. Runs <paramref name="command"/>
    /// in the container and returns the exit code.</summary>
    Task<long> ExecAsync(string containerName, string[] command,
        CancellationToken ct = default);

    /// <summary>Equivalent to `docker exec -it`. Runs an interactive command
    /// with stdin/stdout/stderr connected to the console. Returns exit code.</summary>
    Task<long> ExecInteractiveAsync(string containerName, string[] command,
        CancellationToken ct = default);
}
