namespace Localdev;

/// <summary>Step reported by the orchestrator during up/down so the
/// CLI can render a detailed progress display.</summary>
public sealed record OrchestratorStep(
    string Phase,
    string Detail,
    OrchestratorStepStatus Status,
    TimeSpan? Elapsed = null);

public enum OrchestratorStepStatus { Pending, Running, Done, Failed }
