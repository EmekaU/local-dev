using Localdev.Docker;

namespace Localdev.Observe;

/// <summary>Reconstructs running state from Docker labels. Stateless —
/// queries Docker on every call so the tool never holds stale state.</summary>
public class Observer(IDockerClient docker)
{
    /// <summary>Returns the observed state for <paramref name="project"/>.</summary>
    public async Task<State> ObserveAsync(string project, CancellationToken ct = default)
    {
        var filters = new Dictionary<string, string>
        {
            [Labels.ManagedBy] = Labels.ManagedByValue,
            [Labels.Project] = project
        };

        var containers = await docker.ListContainersAsync(filters, ct);

        var services = containers.Select(c => new ServiceState
        {
            Name = c.Labels?.GetValueOrDefault(Labels.Component) ?? c.Name,
            Type = c.Labels?.GetValueOrDefault(Labels.ComponentType) ?? "unknown",
            Running = c.State == "running",
            Healthy = c.Health == "healthy",
            HostPort = c.Ports?.Values.FirstOrDefault()
        }).ToList();

        return new State
        {
            Project = project,
            Services = services,
            Resources = [] // stubbed until LocalStack library exists
        };
    }
}
