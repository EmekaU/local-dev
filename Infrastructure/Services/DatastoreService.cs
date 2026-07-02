using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using Microsoft.Extensions.Logging;

namespace Localdev.Services;

/// <summary>A managed database container. Maps AWS datastore type names
/// to concrete Docker images, manages credentials, applies schemas.</summary>
internal sealed class DatastoreService : IService, IEnvContributor, IHostEnvContributor
{
    private readonly Datastore _cfg;
    private readonly string _projectRoot;
    private readonly string _project;
    private readonly IDockerClient _docker;
    private readonly ILogger? _logger;
    private readonly string _engineImage;
    private readonly string _password;
    private string? _containerId;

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

    // Health probes go over TCP (127.0.0.1, never the unix socket): mysql and
    // postgres run a socket-only temporary server during first-run init, so a
    // socket probe reports "ready" long before the real server exists.
    private static readonly Dictionary<string, (string user, string db, int port, string[] healthCmd)> EngineDefaults = new()
    {
        ["mysql"] = ("root", "localdev", 3306, ["mysqladmin", "ping", "-h", "127.0.0.1"]),
        ["postgres"] = ("postgres", "localdev", 5432, ["pg_isready", "-h", "127.0.0.1", "-U", "postgres"]),
        ["mariadb"] = ("root", "localdev", 3306, ["mariadb-admin", "ping", "-h", "127.0.0.1"]),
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
        _password = "localdev";
    }

    public string Name => _cfg.Name;
    public IReadOnlyList<string> DependsOn => [];

    private string ContainerName => Naming.Container(_project, _cfg.Name);

    public async Task StartAsync(CancellationToken ct)
    {
        var engine = _engineImage.Split(':')[0];

        var existing = (await _docker.ListContainersAsync(ct: ct))
            .FirstOrDefault(c => c.Name == ContainerName);
        if (existing is { State: "running" })
        {
            _logger?.LogInformation("{Name} already running; leaving as-is", _cfg.Name);
            _containerId = existing.Id;
            return;
        }
        if (existing is not null)
            await _docker.RemoveContainerAsync(ContainerName, ct);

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
            Ports = defaults.port > 0
                ? new Dictionary<int, int> { [defaults.port] = 0 }
                : null,
            Networks = [Naming.Network(_project), LocalStackDefaults.NetworkName],
            Aliases = [_cfg.Name],
            Healthcheck = defaults.healthCmd.Length > 0
                ? new ContainerHealthcheck
                {
                    // Docker requires the directive prefix; without it the
                    // healthcheck is silently discarded and the container
                    // never reports a health status.
                    Test = ["CMD", .. defaults.healthCmd],
                    Interval = "5s",
                    Timeout = "3s",
                    // Generous: first-run init (mysql builds its data dir) can
                    // take well over a minute, and consecutive probe failures
                    // during init must not tip the container into "unhealthy".
                    Retries = 30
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

        if (!string.IsNullOrEmpty(_cfg.Schema))
        {
            _logger?.LogInformation("Waiting for {Name} to be ready before applying schema...", _cfg.Name);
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

            // When the engine has a healthcheck, require a positive verdict:
            // Docker reports no health at all during the "starting" window,
            // which must not count as healthy.
            var hasHealthcheck = EngineDefaults
                .GetValueOrDefault(_engineImage.Split(':')[0]).healthCmd is { Length: > 0 };
            if (hasHealthcheck && container.Health != "healthy")
                return new InvalidOperationException(
                    $"Datastore {_cfg.Name} is {container.Health ?? "starting"}");

            return null;
        }
        catch (Exception ex) { return ex; }
    }

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        var defaults = EngineDefaults.GetValueOrDefault(_engineImage.Split(':')[0]);
        return ComposeEnv(_cfg.Name, defaults.port);
    }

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

    /// <summary>Polls the database with a real client query over TCP until it
    /// answers. TCP is deliberate: mysql/postgres first-run init serves a
    /// socket-only temporary server, so only a network connection proves the
    /// final server is up.</summary>
    private async Task WaitForReady(string engine, CancellationToken ct)
    {
        var probe = engine switch
        {
            "mysql" or "mariadb" => new[]
            {
                "sh", "-c",
                $"mysql -h 127.0.0.1 -u root -p{_password} {GetDatabaseName(engine)} -e 'SELECT 1'"
            },
            "postgres" => new[]
            {
                "sh", "-c",
                $"PGPASSWORD={_password} psql -h 127.0.0.1 -U postgres -d {GetDatabaseName(engine)} -c 'SELECT 1'"
            },
            _ => null
        };
        if (probe is null) return;

        for (var i = 0; i < 120; i++)
        {
            try
            {
                if (await _docker.ExecAsync(ContainerName, probe, ct) == 0) return;
            }
            catch when (!ct.IsCancellationRequested)
            {
                // Exec can fail outright while the container is mid-init.
            }
            await Task.Delay(1000, ct);
        }

        throw new LocaldevException(
            $"Datastore {_cfg.Name} did not become ready within 120s. " +
            $"First-run initialization can take a couple of minutes — check " +
            $"`docker logs {ContainerName}` and re-run `localdev up` to resume.");
    }

    private async Task ApplySchema(string engine, CancellationToken ct)
    {
        var schemaPath = Path.Combine(_projectRoot, _cfg.Schema);
        if (!File.Exists(schemaPath))
        {
            _logger?.LogWarning("Schema file not found: {Path}", schemaPath);
            return;
        }

        var cmd = engine switch
        {
            "mysql" or "mariadb" => new[]
            {
                "sh", "-c",
                $"mysql -h 127.0.0.1 -u root -p{_password} {GetDatabaseName(engine)} < /tmp/schema.sql"
            },
            "postgres" => new[]
            {
                "sh", "-c",
                $"PGPASSWORD={_password} psql -h 127.0.0.1 -U postgres -d {GetDatabaseName(engine)} -f /tmp/schema.sql"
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

        await WaitForReady(engine, ct);

        _logger?.LogInformation("Applying schema {Path} to {Name}...",
            _cfg.Schema, _cfg.Name);

        await _docker.CopyFileToContainerAsync(
            ContainerName, schemaPath, "/tmp", ct);

        var exitCode = await _docker.ExecAsync(ContainerName, cmd, ct);

        if (exitCode != 0)
            throw new LocaldevException(
                $"Schema {_cfg.Schema} failed against {_cfg.Name} (exit {exitCode}). " +
                $"Check the SQL for errors; the file must be re-runnable " +
                $"(e.g. CREATE TABLE IF NOT EXISTS) since it is applied on every fresh start.");

        _logger?.LogInformation("Schema applied successfully to {Name}", _cfg.Name);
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
