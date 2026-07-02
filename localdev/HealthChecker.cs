using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Localdev;

/// <summary>Polls a set of <see cref="IService"/> instances in parallel and
/// throws when any of them fails to become healthy within the timeout window.</summary>
public sealed class HealthChecker
{
    private readonly ILogger _logger;
    private readonly int _timeoutSeconds;

    // 180s default: a datastore's first run initializes its data directory,
    // which alone can take a minute or two before the first probe can pass.
    public HealthChecker(ILogger? logger = null, int timeoutSeconds = 180)
    {
        _logger = logger ?? NullLogger.Instance;
        _timeoutSeconds = timeoutSeconds;
    }

    /// <summary>Waits for every <paramref name="services"/> to become healthy,
    /// checking in parallel.</summary>
    public async Task WaitAllAsync(
        IReadOnlyList<IService> services, CancellationToken ct = default)
    {
        await Task.WhenAll(services.Select(s => WaitOneAsync(s, ct)));
    }

    private async Task WaitOneAsync(IService svc, CancellationToken ct)
    {
        _logger.LogInformation("Waiting for {Name} to be healthy...", svc.Name);
        for (var i = 0; i < _timeoutSeconds; i++)
        {
            var err = await svc.HealthcheckAsync(ct);
            if (err is null)
            {
                _logger.LogInformation("{Name} is healthy", svc.Name);
                return;
            }

            if (i == _timeoutSeconds - 1)
                throw new LocaldevException(
                    $"{svc.Name} did not become healthy within {_timeoutSeconds}s: {err.Message}. " +
                    $"If this is a database's first run, initialization can take a while — " +
                    $"check `docker logs` for the container, then re-run `localdev up` to resume.");

            await Task.Delay(1000, ct);
        }
    }
}
