using Localdev.Config;
using Localdev.Docker;

namespace Localdev.Translate.Services;

internal sealed class DatastoreService(Datastore cfg, IDockerClient docker) : IService
{
    public string Name => cfg.Name;
    public IReadOnlyList<string> DependsOn => [];

    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    public Task<Exception?> HealthcheckAsync(CancellationToken ct) =>
        Task.FromResult<Exception?>(null);
}
