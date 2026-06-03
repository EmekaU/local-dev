namespace Localdev.Docker;

/// <summary>The Docker operations localdev needs. Narrow interface
/// for testability — callers never depend on Docker.DotNet directly.</summary>
public interface IDockerClient
{
    /// <summary>Verifies the Docker daemon is reachable.</summary>
    Task PingAsync(CancellationToken ct = default);

    Task<string> CreateContainerAsync(ContainerSpec spec, CancellationToken ct = default);
    Task StopContainerAsync(string name, CancellationToken ct = default);
    Task RemoveContainerAsync(string name, CancellationToken ct = default);
    Task<List<ContainerInfo>> ListContainersAsync(
        Dictionary<string, string>? labelFilters = null, CancellationToken ct = default);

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

    Task StreamLogsAsync(string name, bool follow, Stream output,
        CancellationToken ct = default);
}
