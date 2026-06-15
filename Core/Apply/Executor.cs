using Localdev.Plan;

namespace Localdev.Apply;

/// <summary>Executes a <see cref="Plan"/> against services and resources, running
/// layers sequentially and the steps within each layer in parallel.</summary>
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

    /// <summary>Runs every layer of the plan in order. When <paramref name="continueOnError"/>
    /// is <see langword="true"/>, step failures are swallowed rather than thrown.</summary>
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
                DeleteResourceStep s => _resources[s.Name].DeleteAsync(ct),
                _ => throw new InvalidOperationException($"Unknown step type: {step.GetType().Name}")
            });
        }
        catch when (continueOnError)
        {
        }
    }
}
