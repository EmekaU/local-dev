namespace Localdev.Docker;

/// <summary>Label keys used on every Docker artifact. The Observe
/// package uses these to reconstruct running state — no external
/// state file needed.</summary>
public static class Labels
{
    public const string ManagedBy = "localdev.managed-by";
    public const string Project = "localdev.project";
    public const string Component = "localdev.component";
    public const string ComponentType = "localdev.component.type";
    public const string Version = "localdev.version";

    /// <summary>Hash of the config-derived container spec, stamped at create
    /// time so a later up can detect that the config changed (port, env, …)
    /// even when the image did not.</summary>
    public const string SpecHash = "localdev.spec-hash";

    public const string ManagedByValue = "localdev";

    /// <summary>Standard labels applied to every artifact in a project.</summary>
    public static Dictionary<string, string> ProjectLabels(string project, string version) =>
        new()
        {
            [ManagedBy] = ManagedByValue,
            [Project] = project,
            [Version] = version
        };
}
