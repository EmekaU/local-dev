namespace Localdev.Plan;

/// <summary>A group of steps with no mutual dependencies. All steps
/// in a layer can run in parallel.</summary>
public sealed record PlanLayer(IReadOnlyList<PlanStep> Steps);

/// <summary>Complete execution plan. Layers run sequentially; steps
/// within a layer run concurrently.</summary>
public sealed record Plan(IReadOnlyList<PlanLayer> Layers);
