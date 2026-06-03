namespace Localdev.Docker;

/// <summary>Predictable naming for Docker artifacts. Every container,
/// network, and volume is named so the tool can find its own state
/// without an external state file.</summary>
public static class Naming
{
    public static string Container(string project, string component) =>
        $"localdev-{project}-{component}";

    public static string Network(string project) =>
        $"localdev-{project}";

    public const string SharedNetwork = "localdev-shared";

    public static string Volume(string project, string volumeName) =>
        $"localdev-{project}-{volumeName}";
}
