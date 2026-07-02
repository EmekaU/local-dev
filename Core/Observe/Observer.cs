using Localdev.Docker;
using Localdev.LocalStack;

namespace Localdev.Observe;

/// <summary>Reconstructs running state from Docker labels and LocalStack. Stateless —
/// queries Docker and LocalStack on every call so the tool never holds stale state.</summary>
public class Observer(IDockerClient docker, ILocalStackInspector localStack)
{
    /// <summary>Returns the observed state for <paramref name="project"/>.
    /// Resources are only queried when the shared LocalStack container is
    /// running — otherwise the AWS SDK would burn seconds retrying against a
    /// dead endpoint.</summary>
    public async Task<State> ObserveAsync(string project, CancellationToken ct = default)
    {
        var filters = new Dictionary<string, string>
        {
            [Labels.ManagedBy] = Labels.ManagedByValue,
            [Labels.Project] = project
        };

        var containers = await docker.ListContainersAsync(filters, ct: ct);

        var services = containers.Select(c => new ServiceState
        {
            Name = c.Labels?.GetValueOrDefault(Labels.Component) ?? c.Name,
            Type = c.Labels?.GetValueOrDefault(Labels.ComponentType) ?? "unknown",
            Running = c.State == "running",
            Healthy = c.Health == "healthy" ? true :
                      c.Health == "unhealthy" ? false : null,
            HostPort = c.Ports is { Count: > 0 } ? c.Ports.Values.First() : null
        }).ToList();

        return new State
        {
            Project = project,
            Services = services,
            Resources = await LocalStackRunningAsync(ct)
                ? await localStack.ListResourcesAsync(project, ct)
                : []
        };
    }

    private async Task<bool> LocalStackRunningAsync(CancellationToken ct)
    {
        var matches = await docker.ListContainersAsync(
            nameFilter: LocalStackDefaults.ContainerName, ct: ct);
        return matches.Any(c =>
            c.Name == LocalStackDefaults.ContainerName && c.State == "running");
    }
}
