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

    /// <summary>The project-scoped physical name of a LocalStack resource
    /// (bucket, queue, topic). Keeps resources from colliding across projects
    /// and lets them be attributed to a project by prefix.</summary>
    public static string Resource(string project, string name) =>
        $"localdev-{project}-{name}";

    /// <summary>The prefix every resource of a project shares — used to filter
    /// and strip physical names back to their logical config names.</summary>
    public static string ResourcePrefix(string project) =>
        $"localdev-{project}-";
}
