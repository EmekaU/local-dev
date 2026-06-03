namespace Localdev;

/// <summary>Streams container logs as a sequence of lines. Optional —
/// the orchestrator discovers this via type check.</summary>
public interface ILogProvider
{
    IAsyncEnumerable<string> StreamLogsAsync(
        bool follow, CancellationToken ct = default);
}
