namespace Localdev.Env;

/// <summary>Aggregates env contributions from all Services and Resources,
/// detects conflicts, and generates .env files for both inside-container
/// and host use.</summary>
public static class EnvGenerator
{
    /// <summary>Generates the container-internal env dictionary: each datastore
    /// is reachable by its network alias on the engine's container port. Throws
    /// on conflicting keys.</summary>
    public static Dictionary<string, string> Generate(
        IEnumerable<IEnvContributor> contributors)
        => Aggregate(contributors, c => c.GetEnvContribution());

    /// <summary>Generates the host-facing env dictionary: datastores that publish
    /// on a dynamic host port are remapped to localhost:&lt;assigned-port&gt; (with
    /// rebuilt connection strings); everything else falls back to its default
    /// contribution. <paramref name="hostPorts"/> maps a service name to its
    /// runtime-assigned host port (known only after the container starts).</summary>
    public static Dictionary<string, string> GenerateHostEnv(
        IEnumerable<IEnvContributor> contributors,
        IReadOnlyDictionary<string, int> hostPorts)
        => Aggregate(contributors, c =>
            c is IHostEnvContributor hp && c is IService svc
                && hostPorts.TryGetValue(svc.Name, out var port)
                ? hp.GetHostEnvContribution(port)
                : c.GetEnvContribution());

    private static Dictionary<string, string> Aggregate(
        IEnumerable<IEnvContributor> contributors,
        Func<IEnvContributor, IReadOnlyDictionary<string, string>> select)
    {
        var env = new Dictionary<string, string>();
        foreach (var contributor in contributors)
        {
            foreach (var (key, value) in select(contributor))
            {
                if (env.TryGetValue(key, out var existing) && existing != value)
                    throw new InvalidOperationException(
                        $"Env conflict: '{key}' set to both '{existing}' and '{value}'");
                env[key] = value;
            }
        }

        // Add LocalStack endpoints
        env.TryAdd("LOCALSTACK_ENDPOINT", "http://localhost:4566");
        env.TryAdd("AWS_ENDPOINT_URL", "http://localhost:4566");
        env.TryAdd("AWS_DEFAULT_REGION", "us-east-1");
        env.TryAdd("AWS_ACCESS_KEY_ID", "test");
        env.TryAdd("AWS_SECRET_ACCESS_KEY", "test");
        env.TryAdd("AWS_REGION", "us-east-1");

        return env;
    }

    /// <summary>Writes a .env file to the project root.</summary>
    public static async Task WriteEnvFileAsync(
        string projectRoot, Dictionary<string, string> env,
        CancellationToken ct = default)
    {
        var lines = env.Select(kv => $"{kv.Key}={kv.Value}");
        var content = string.Join('\n', lines) + '\n';
        var path = Path.Combine(projectRoot, ".env");
        await File.WriteAllTextAsync(path, content, ct);
    }

    /// <summary>Generates and writes a container-internal .env file.
    /// Uses container-local endpoints (e.g., http://localstack:4566).</summary>
    public static async Task WriteContainerEnvAsync(
        string projectRoot, Dictionary<string, string> hostEnv,
        CancellationToken ct = default)
    {
        var env = new Dictionary<string, string>(hostEnv)
        {
            ["LOCALSTACK_ENDPOINT"] = "http://localstack:4566",
            ["AWS_ENDPOINT_URL"] = "http://localstack:4566"
        };

        var lines = env.Select(kv => $"{kv.Key}={kv.Value}");
        var content = string.Join('\n', lines) + '\n';
        var path = Path.Combine(projectRoot, ".env.container");
        await File.WriteAllTextAsync(path, content, ct);
    }
}
