using Localdev.Docker;
using Microsoft.Extensions.Logging;

namespace Localdev.LocalStack;

/// <summary>Manages the lifecycle of the single shared LocalStack instance (one
/// per machine, used by every project). Whether it is still needed is derived
/// from Docker state rather than a counter, so it is safe across CLI invocations.</summary>
public class LocalStackManager(IDockerClient docker, ILogger? logger = null)
{
    /// <summary>Ensures LocalStack is running. Idempotent — safe
    /// to call multiple times across separate CLI invocations.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        await docker.EnsureNetworkAsync(LocalStackDefaults.NetworkName, new Dictionary<string, string>
        {
            [Labels.ManagedBy] = Labels.ManagedByValue
        }, ct);

        var existing = await docker.ListContainersAsync(ct: ct);

        if (existing.Any(c => c is { Name: LocalStackDefaults.ContainerName, State: "running" }))
        {
            logger?.LogInformation("LocalStack already running");
            return;
        }

        if (existing.Count > 0)
        {
            await docker.RemoveContainerAsync(LocalStackDefaults.ContainerName, ct);
        }

        logger?.LogInformation("Starting LocalStack...");

        if (!await docker.ImageExistsAsync(LocalStackDefaults.DefaultImage, ct))
        {
            logger?.LogInformation("Pulling {Image}...", LocalStackDefaults.DefaultImage);
            await docker.PullImageAsync(LocalStackDefaults.DefaultImage, ct);
        }

        var spec = new ContainerSpec
        {
            Name = LocalStackDefaults.ContainerName,
            Image = LocalStackDefaults.DefaultImage,
            Ports = new Dictionary<int, int> { [LocalStackDefaults.DefaultPort] = LocalStackDefaults.DefaultPort },
            Networks = [LocalStackDefaults.NetworkName],
            Aliases = ["localstack"],
            Labels = new Dictionary<string, string>
            {
                [Labels.ManagedBy] = Labels.ManagedByValue,
                [Labels.Component] = "localstack",
                [Labels.ComponentType] = "localstack"
            }
        };

        await docker.CreateContainerAsync(spec, ct);

        logger?.LogInformation("Waiting for LocalStack to be ready...");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        for (var i = 0; i < 60; i++)
        {
            try
            {
                var resp = await http.GetAsync(
                    $"http://localhost:{LocalStackDefaults.DefaultPort}/_localstack/health", ct);
                if (resp.IsSuccessStatusCode)
                {
                    logger?.LogInformation("LocalStack is ready");
                    return;
                }
            }
            catch { }
            await Task.Delay(1000, ct);
        }

        throw new InvalidOperationException(
            "LocalStack did not become healthy within 60s");
    }

    /// <summary>Stops LocalStack only if no other project is still using it.
    /// Queries Docker for remaining managed containers to decide.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        var managed = await docker.ListContainersAsync(
            new Dictionary<string, string> { [Labels.ManagedBy] = Labels.ManagedByValue },
            ct: ct);

        var otherProjectsRunning = managed
            .Where(c => c.Name != LocalStackDefaults.ContainerName && c.State == "running")
            .Select(c => c.Labels?.GetValueOrDefault(Labels.Project))
            .Where(p => p is not null)
            .Distinct()
            .ToList();

        if (otherProjectsRunning.Count > 0)
        {
            logger?.LogInformation(
                "LocalStack kept running — still needed by: {Projects}",
                string.Join(", ", otherProjectsRunning));
            return;
        }

        logger?.LogInformation("Stopping LocalStack (no other projects running)...");
        await docker.StopContainerAsync(LocalStackDefaults.ContainerName, ct);
        await docker.RemoveContainerAsync(LocalStackDefaults.ContainerName, ct);
    }
}
