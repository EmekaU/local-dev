namespace Localdev.Docker;

/// <summary>The narrow set of Docker operations localdev needs. Implemented once
/// in the Docker assembly; consumers depend only on this seam.</summary>
public interface IDockerClient
{
    /// <summary>Verifies the Docker daemon is reachable, throwing if it is not.</summary>
    Task PingAsync(CancellationToken ct = default);

    /// <summary>Returns the Docker server version.</summary>
    Task<string> GetVersionAsync(CancellationToken ct = default);

    /// <summary>Creates and starts a container, attaching any extra networks, and
    /// returns its id.</summary>
    Task<string> CreateContainerAsync(ContainerSpec spec, CancellationToken ct = default);

    /// <summary>Stops the container, or does nothing if it is missing or already stopped.</summary>
    Task StopContainerAsync(string name, CancellationToken ct = default);

    /// <summary>Force-removes the container, or does nothing if it is already gone.</summary>
    Task RemoveContainerAsync(string name, CancellationToken ct = default);

    /// <summary>Lists containers, optionally filtered by label and name.</summary>
    Task<List<ContainerInfo>> ListContainersAsync(
        Dictionary<string, string>? labelFilters = null,
        string? nameFilter = null,
        CancellationToken ct = default);

    /// <summary>Pulls an image from its registry.</summary>
    Task PullImageAsync(string image, CancellationToken ct = default);

    /// <summary>Builds an image from a Dockerfile in the given context directory,
    /// excluding paths matched by the <paramref name="dockerignorePath"/> file if
    /// supplied, and returns the built image's id.</summary>
    Task<string> BuildImageAsync(string contextDir, string dockerfile, string tag,
        string? dockerignorePath = null, CancellationToken ct = default);

    /// <summary>Determines whether an image exists locally.</summary>
    Task<bool> ImageExistsAsync(string image, CancellationToken ct = default);

    /// <summary>Creates the network if it does not already exist.</summary>
    Task EnsureNetworkAsync(string name, Dictionary<string, string>? labels = null,
        CancellationToken ct = default);

    /// <summary>Removes the network, or does nothing if it is already gone.</summary>
    Task RemoveNetworkAsync(string name, CancellationToken ct = default);

    /// <summary>Copies a local file into a directory inside the container.</summary>
    Task CopyFileToContainerAsync(string containerName, string localPath,
        string containerPath, CancellationToken ct = default);

    /// <summary>Runs a command in the container and returns its exit code.</summary>
    Task<long> ExecAsync(string containerName, string[] command,
        CancellationToken ct = default);
}
