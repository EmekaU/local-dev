using Localdev.Docker;
using Microsoft.Extensions.Logging;

namespace Localdev;

/// <summary>Manages the shared LocalStack instance lifecycle.
/// One LocalStack per machine, shared across all projects.
/// Derives "still needed?" from Docker state — counts how many
/// project containers are still running. Safe across CLI invocations.</summary>
public class LocalStackManager
{
    private readonly IDockerClient _docker;
    private readonly ILogger? _logger;

    public const string ContainerName = "localdev-localstack";
    public const string NetworkName = "localdev-shared";
    public const string DefaultImage = "localstack/localstack:3.8";
    public const int DefaultPort = 4566;

    public LocalStackManager(IDockerClient docker, ILogger? logger = null)
    {
        _docker = docker;
        _logger = logger;
    }

    /// <summary>Ensures LocalStack is running. Idempotent — safe
    /// to call multiple times across separate CLI invocations.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        // Ensure shared network exists
        await _docker.EnsureNetworkAsync(NetworkName, new Dictionary<string, string>
        {
            [Labels.ManagedBy] = Labels.ManagedByValue
        }, ct);

        // Check if LocalStack is already running
        var existing = await _docker.ListContainersAsync(ct: ct);

        if (existing.Any(c => c.Name == ContainerName && c.State == "running"))
        {
            _logger?.LogInformation("LocalStack already running");
            return;
        }

        // Stop/remove any stopped instance
        if (existing.Count > 0)
        {
            await _docker.RemoveContainerAsync(ContainerName, ct);
        }

        _logger?.LogInformation("Starting LocalStack...");

        if (!await _docker.ImageExistsAsync(DefaultImage, ct))
        {
            _logger?.LogInformation("Pulling {Image}...", DefaultImage);
            await _docker.PullImageAsync(DefaultImage, ct);
        }

        var spec = new ContainerSpec
        {
            Name = ContainerName,
            Image = DefaultImage,
            Ports = new Dictionary<int, int> { [DefaultPort] = DefaultPort },
            Networks = [NetworkName],
            // Project containers reach LocalStack at http://localstack:4566
            // (see EnvGenerator.WriteContainerEnvAsync) via this alias.
            Aliases = ["localstack"],
            Labels = new Dictionary<string, string>
            {
                [Labels.ManagedBy] = Labels.ManagedByValue,
                [Labels.Component] = "localstack",
                [Labels.ComponentType] = "localstack"
            }
        };

        await _docker.CreateContainerAsync(spec, ct);

        _logger?.LogInformation("Waiting for LocalStack to be ready...");

        // Wait for LocalStack to become responsive
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (var i = 0; i < 60; i++)
        {
            try
            {
                var resp = await http.GetAsync(
                    $"http://localhost:{DefaultPort}/_localstack/health", ct);
                if (resp.IsSuccessStatusCode)
                {
                    _logger?.LogInformation("LocalStack is ready");
                    return;
                }
            }
            catch { /* not ready yet */ }
            await Task.Delay(1000, ct);
        }

        throw new InvalidOperationException(
            "LocalStack did not become healthy within 60s");
    }

    /// <summary>Stops LocalStack only if no other project is still using it.
    /// Queries Docker for remaining managed containers to decide.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        // Count how many other project containers are still running
        var managed = await _docker.ListContainersAsync(
            new Dictionary<string, string> { [Labels.ManagedBy] = Labels.ManagedByValue },
            ct: ct);

        var otherProjectsRunning = managed
            .Where(c => c.Name != ContainerName && c.State == "running")
            .Select(c => c.Labels?.GetValueOrDefault(Labels.Project))
            .Where(p => p is not null)
            .Distinct()
            .ToList();

        if (otherProjectsRunning.Count > 0)
        {
            _logger?.LogInformation(
                "LocalStack kept running — still needed by: {Projects}",
                string.Join(", ", otherProjectsRunning));
            return;
        }

        _logger?.LogInformation("Stopping LocalStack (no other projects running)...");
        await _docker.StopContainerAsync(ContainerName, ct);
        await _docker.RemoveContainerAsync(ContainerName, ct);
    }

    /// <summary>Project containers are attached to both the project network
    /// and <see cref="NetworkName"/> at creation time (see EcsService, DatastoreService).
    /// This method is a no-op kept for API compatibility.</summary>
    public Task EnsureProjectNetworkAsync(
        string project, CancellationToken ct = default) => Task.CompletedTask;
}
