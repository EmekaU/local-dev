using Localdev.Plan;

namespace Localdev.Apply;

/// <summary>Executes a <see cref="Plan"/> against running services and
/// resources. Layers run sequentially; steps within a layer run in parallel.</summary>
public class Executor
{
    private readonly Dictionary<string, IService> _services;
    private readonly Dictionary<string, IResource> _resources;

    public Executor(
        IReadOnlyList<IService> services,
        IReadOnlyList<IResource> resources)
    {
        _services = services.ToDictionary(s => s.Name);
        _resources = resources.ToDictionary(r => r.Name);
    }

    /// <summary>Runs every layer in order, with steps inside each layer
    /// executing concurrently.</summary>
    /// <param name="continueOnError">When true, individual step failures
    /// are caught and collected rather than thrown. Use for teardown.</param>
    public async Task ExecuteAsync(Plan.Plan plan,
        IProgress<PlanStep>? progress = null,
        bool continueOnError = false,
        CancellationToken ct = default)
    {
        foreach (var layer in plan.Layers)
        {
            var tasks = layer.Steps.Select(step =>
                RunStepAsync(step, progress, continueOnError, ct));
            await Task.WhenAll(tasks);
        }
    }

    private async Task RunStepAsync(PlanStep step,
        IProgress<PlanStep>? progress, bool continueOnError, CancellationToken ct)
    {
        progress?.Report(step);
        try
        {
            await (step switch
            {
                StartServiceStep s => _services[s.Name].StartAsync(ct),
                StopServiceStep s => _services[s.Name].StopAsync(ct),
                CreateBucketStep s => _resources[s.Name].CreateAsync(ct),
                CreateQueueStep s => _resources[s.Name].CreateAsync(ct),
                CreateTopicStep s => _resources[s.Name].CreateAsync(ct),
                _ => throw new InvalidOperationException($"Unknown step type: {step.GetType().Name}")
            });
        }
        catch when (continueOnError)
        {
            // Swallow individual failures during teardown — one stuck
            // container should never prevent the rest from tearing down.
        }
    }
}
