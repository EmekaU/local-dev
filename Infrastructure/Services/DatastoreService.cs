using Localdev.Config;
using Localdev.Docker;
using Microsoft.Extensions.Logging;

namespace Localdev.Services;

/// <summary>A managed database container. Maps AWS datastore type names
/// to concrete Docker images, manages credentials, applies schemas.</summary>
internal sealed class DatastoreService : IService, IEnvContributor, IHostEnvContributor, ILogProvider
{
    private readonly Datastore _cfg;
    private readonly string _projectRoot;
    private readonly string _project;
    private readonly IDockerClient _docker;
    private readonly ILogger? _logger;
    private readonly string _engineImage;
    private readonly string _password;
    private string? _containerId;

    // Hardcoded translation table per architecture doc §5.
    private static readonly Dictionary<string, string> EngineMap = new()
    {
        ["aurora-mysql"] = "mysql",
        ["aurora-postgres"] = "postgres",
        ["rds-mysql"] = "mysql",
        ["rds-postgres"] = "postgres",
        ["rds-mariadb"] = "mariadb",
        ["documentdb"] = "mongo",
        ["elasticache-redis"] = "redis",
        ["elasticache-memcached"] = "memcached",
        ["keyspaces"] = "cassandra"
    };

    // Healthcheck commands use Docker API format — no "CMD" or "SHELL" prefix.
    // EngineDefaults.port is the *container* port; host port is auto-assigned (0).
    private static readonly Dictionary<string, (string user, string db, int port, string[] healthCmd)> EngineDefaults = new()
    {
        ["mysql"] = ("root", "localdev", 3306, ["mysqladmin", "ping", "-h", "localhost"]),
        ["postgres"] = ("postgres", "localdev", 5432, ["pg_isready", "-U", "postgres"]),
        ["mariadb"] = ("root", "localdev", 3306, ["mariadb-admin", "ping", "-h", "localhost"]),
        ["mongo"] = ("root", "localdev", 27017, ["mongosh", "--eval", "db.runCommand('ping')"]),
        ["redis"] = ("default", "0", 6379, ["redis-cli", "ping"]),
        ["memcached"] = ("root", "", 11211, []),
        ["cassandra"] = ("cassandra", "", 9042, ["cqlsh", "-e", "SELECT now() FROM system.local"]),
    };

    public DatastoreService(
        Datastore cfg, string projectRoot, string project, IDockerClient docker, ILogger? logger = null)
    {
        _cfg = cfg;
        _projectRoot = projectRoot;
        _project = project;
        _docker = docker;
        _logger = logger;

        if (!EngineMap.TryGetValue(cfg.Type, out var engine))
            throw new InvalidOperationException(
                $"Unknown datastore type: {cfg.Type}");

        _engineImage = $"{engine}:{cfg.Version}";
        _password = "localdev"; // local-only, deterministic
    }

    public string Name => _cfg.Name;
    public IReadOnlyList<string> DependsOn => [];

    private string ContainerName => Naming.Container(_project, _cfg.Name);

    public async Task StartAsync(CancellationToken ct)
    {
        var engine = _engineImage.Split(':')[0];

        if (!await _docker.ImageExistsAsync(_engineImage, ct))
        {
            _logger?.LogInformation("Pulling {Image}...", _engineImage);
            await _docker.PullImageAsync(_engineImage, ct);
        }

        var defaults = EngineDefaults.GetValueOrDefault(engine);
        var env = BuildEnv(engine, defaults);

        var spec = new ContainerSpec
        {
            Name = ContainerName,
            Image = _engineImage,
            Env = env,
            // Dynamic host port (0 = auto-assign) to avoid collisions between
            // multiple datastores or projects.
            Ports = defaults.port > 0
                ? new Dictionary<int, int> { [defaults.port] = 0 }
                : null,
            Networks = [Naming.Network(_project), LocalStackManager.NetworkName],
            // Other containers reach this datastore by its short name (e.g.
            // "primary-db"), which is what GetEnvContribution emits as *_HOST.
            Aliases = [_cfg.Name],
            Healthcheck = defaults.healthCmd.Length > 0
                ? new ContainerHealthcheck
                {
                    Test = [.. defaults.healthCmd],
                    Interval = "5s",
                    Timeout = "3s",
                    Retries = 10
                }
                : null,
            Labels = new Dictionary<string, string>
            {
                [Labels.ManagedBy] = Labels.ManagedByValue,
                [Labels.Project] = _project,
                [Labels.Component] = _cfg.Name,
                [Labels.ComponentType] = "datastore"
            }
        };

        _logger?.LogInformation("Creating {Name} ({Image})...", _cfg.Name, _engineImage);
        _containerId = await _docker.CreateContainerAsync(spec, ct);
        _logger?.LogInformation("{Name} started", _cfg.Name);

        // Apply schema if configured
        if (!string.IsNullOrEmpty(_cfg.Schema))
        {
            _logger?.LogInformation("Waiting for {Name} to be ready before applying schema...", _cfg.Name);
            await WaitForHealthy(ct);
            await ApplySchema(engine, ct);
        }
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _docker.StopContainerAsync(ContainerName, ct);
        await _docker.RemoveContainerAsync(ContainerName, ct);
        _containerId = null;
    }

    public async Task<Exception?> HealthcheckAsync(CancellationToken ct)
    {
        try
        {
            var containers = await _docker.ListContainersAsync(ct: ct);
            var container = containers.FirstOrDefault(c => c.Name == ContainerName);
            if (container is null)
                return new InvalidOperationException($"Datastore {_cfg.Name} not found");
            if (container.State != "running")
                return new InvalidOperationException($"Datastore {_cfg.Name} is {container.State}");
            return container.Health == "unhealthy"
                ? new InvalidOperationException($"Datastore {_cfg.Name} is unhealthy")
                : null;
        }
        catch (Exception ex) { return ex; }
    }

    // In-container view: other containers reach this datastore by its network
    // alias (_cfg.Name) on the engine's standard container port.
    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        var defaults = EngineDefaults.GetValueOrDefault(_engineImage.Split(':')[0]);
        return ComposeEnv(_cfg.Name, defaults.port);
    }

    // Host view: a process on the host reaches the datastore at localhost on the
    // dynamically-published host port (only known after the container starts).
    public IReadOnlyDictionary<string, string> GetHostEnvContribution(int hostPort)
        => ComposeEnv("localhost", hostPort);

    private IReadOnlyDictionary<string, string> ComposeEnv(string host, int port)
    {
        var engine = _engineImage.Split(':')[0];
        var defaults = EngineDefaults.GetValueOrDefault(engine);
        var db = defaults.db;

        return new Dictionary<string, string>
        {
            [$"{_cfg.Name.ToUpperInvariant()}_HOST"] = host,
            [$"{_cfg.Name.ToUpperInvariant()}_PORT"] = port.ToString(),
            [$"{_cfg.Name.ToUpperInvariant()}_USER"] = defaults.user,
            [$"{_cfg.Name.ToUpperInvariant()}_PASSWORD"] = _password,
            [$"{_cfg.Name.ToUpperInvariant()}_DATABASE"] = db,
            // Connection string convenience
            [$"{_cfg.Name.ToUpperInvariant()}_CONNECTION_STRING"] = engine switch
            {
                "mysql" or "mariadb" =>
                    $"Server={host};Port={port};Database={db};Uid={defaults.user};Pwd={_password};",
                "postgres" =>
                    $"Host={host};Port={port};Database={db};Username={defaults.user};Password={_password};",
                "mongo" =>
                    $"mongodb://{defaults.user}:{_password}@{host}:{port}/{db}?authSource=admin",
                _ => $"{engine}://{defaults.user}:{_password}@{host}:{port}"
            }
        };
    }

    public async IAsyncEnumerable<string> StreamLogsAsync(
        bool follow, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var line in _docker.StreamLogsAsync(ContainerName, follow, ct))
            yield return line;
    }

    private async Task WaitForHealthy(CancellationToken ct)
    {
        for (var i = 0; i < 60; i++)
        {
            var err = await HealthcheckAsync(ct);
            if (err is null) return;
            await Task.Delay(1000, ct);
        }
        throw new InvalidOperationException(
            $"Datastore {_cfg.Name} did not become healthy within 60s");
    }

    private async Task ApplySchema(string engine, CancellationToken ct)
    {
        var schemaPath = Path.Combine(_projectRoot, _cfg.Schema);
        if (!File.Exists(schemaPath))
        {
            _logger?.LogWarning("Schema file not found: {Path}", schemaPath);
            return;
        }

        _logger?.LogInformation("Applying schema {Path} to {Name}...",
            _cfg.Schema, _cfg.Name);

        // Build the shell command depending on engine
        var cmd = engine switch
        {
            "mysql" or "mariadb" => new[]
            {
                "sh", "-c",
                $"mysql -u root -p{_password} {GetDatabaseName(engine)} < /tmp/schema.sql"
            },
            "postgres" => new[]
            {
                "sh", "-c",
                $"PGPASSWORD={_password} psql -U postgres -d {GetDatabaseName(engine)} -f /tmp/schema.sql"
            },
            _ => null
        };

        if (cmd is null)
        {
            _logger?.LogInformation(
                "Schema application not supported for {Engine}; " +
                "the engine may support init scripts via volume mount instead", engine);
            return;
        }

        // 1. docker cp schema.sql → /tmp/schema.sql inside container
        await _docker.CopyFileToContainerAsync(
            ContainerName, schemaPath, "/tmp", ct);

        // 2. docker exec ...
        var exitCode = await _docker.ExecAsync(ContainerName, cmd, ct);

        if (exitCode == 0)
            _logger?.LogInformation("Schema applied successfully to {Name}", _cfg.Name);
        else
            _logger?.LogWarning(
                "Schema application to {Name} exited with code {ExitCode}",
                _cfg.Name, exitCode);
    }

    private static string GetDatabaseName(string engine)
    {
        return EngineDefaults.TryGetValue(engine, out var d) ? d.db : "localdev";
    }

    private static Dictionary<string, string> BuildEnv(
        string engine, (string user, string db, int port, string[] healthCmd) defaults)
    {
        return engine switch
        {
            "mysql" or "mariadb" => new()
            {
                ["MYSQL_ROOT_PASSWORD"] = "localdev",
                ["MYSQL_DATABASE"] = defaults.db
            },
            "postgres" => new()
            {
                ["POSTGRES_PASSWORD"] = "localdev",
                ["POSTGRES_DB"] = defaults.db
            },
            "mongo" => new()
            {
                ["MONGO_INITDB_ROOT_USERNAME"] = defaults.user,
                ["MONGO_INITDB_ROOT_PASSWORD"] = "localdev",
                ["MONGO_INITDB_DATABASE"] = defaults.db
            },
            _ => new()
        };
    }
}
