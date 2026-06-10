using Localdev.Config;
using Localdev.Docker;
using Localdev.Services;
using Moq;

namespace Localdev.Infrastructure.Tests;

public class DatastoreServiceTests
{
    private readonly Mock<IDockerClient> _docker = new();

    [Theory]
    [InlineData("aurora-mysql", "mysql")]
    [InlineData("aurora-postgres", "postgres")]
    [InlineData("rds-mysql", "mysql")]
    [InlineData("rds-postgres", "postgres")]
    [InlineData("rds-mariadb", "mariadb")]
    [InlineData("documentdb", "mongo")]
    [InlineData("elasticache-redis", "redis")]
    [InlineData("elasticache-memcached", "memcached")]
    [InlineData("keyspaces", "cassandra")]
    public void Construction_MapsAwsTypeToEngine(string awsType, string expectedEngine)
    {
        var cfg = new Datastore { Name = "db", Type = awsType, Version = "1.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);

        var env = svc.GetEnvContribution();
        Assert.Contains("DB_HOST", env.Keys);

        // The exposed port is keyed off the *resolved engine* (EngineDefaults),
        // so asserting it proves awsType mapped to the expected engine.
        var expectedPort = expectedEngine switch
        {
            "mysql" or "mariadb" => "3306",
            "postgres" => "5432",
            "mongo" => "27017",
            "redis" => "6379",
            "memcached" => "11211",
            "cassandra" => "9042",
            _ => throw new ArgumentOutOfRangeException(nameof(expectedEngine), expectedEngine, null)
        };
        Assert.Equal(expectedPort, env["DB_PORT"]);

        // Verify the env contribution is well-formed for this engine.
        // Connection string format varies by engine — mysql/postgres use
        // ADO.NET format, mongo uses URI format, redis/others use URL format.
        var cs = env["DB_CONNECTION_STRING"];
        Assert.NotEmpty(cs);
        Assert.Contains("localdev", cs);
        Assert.Contains("db", cs);
    }

    [Fact]
    public void Construction_UnknownType_Throws()
    {
        var cfg = new Datastore { Name = "db", Type = "nonexistent", Version = "1.0" };
        Assert.Throws<InvalidOperationException>(
            () => new DatastoreService(cfg, ".", "test", _docker.Object));
    }

    [Fact]
    public void EnvContribution_MySql_ReturnsExpectedKeys()
    {
        var cfg = new Datastore { Name = "primary-db", Type = "aurora-mysql", Version = "8.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        var env = svc.GetEnvContribution();

        Assert.Equal("primary-db", env["PRIMARY-DB_HOST"]);
        Assert.Equal("3306", env["PRIMARY-DB_PORT"]);
        Assert.Equal("root", env["PRIMARY-DB_USER"]);
        Assert.Equal("localdev", env["PRIMARY-DB_PASSWORD"]);
        Assert.Equal("localdev", env["PRIMARY-DB_DATABASE"]);
    }

    [Fact]
    public void EnvContribution_Postgres_ReturnsExpectedKeys()
    {
        var cfg = new Datastore { Name = "mydb", Type = "aurora-postgres", Version = "15" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        var env = svc.GetEnvContribution();

        Assert.Equal("mydb", env["MYDB_HOST"]);
        Assert.Equal("5432", env["MYDB_PORT"]);
        Assert.Equal("postgres", env["MYDB_USER"]);
    }

    [Fact]
    public void EnvContribution_Mongo_ReturnsConnectionString()
    {
        var cfg = new Datastore { Name = "docdb", Type = "documentdb", Version = "7.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        var env = svc.GetEnvContribution();

        Assert.Equal("27017", env["DOCDB_PORT"]);
        Assert.Contains("mongodb://", env["DOCDB_CONNECTION_STRING"]);
    }

    [Fact]
    public void EnvContribution_Redis_ReturnsCorrectPort()
    {
        var cfg = new Datastore { Name = "cache", Type = "elasticache-redis", Version = "7.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        var env = svc.GetEnvContribution();

        Assert.Equal("6379", env["CACHE_PORT"]);
    }

    [Fact]
    public void HostEnvContribution_RemapsToLocalhostAndHostPort()
    {
        var cfg = new Datastore { Name = "primary-db", Type = "aurora-postgres", Version = "15" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);

        var env = svc.GetHostEnvContribution(54321);

        // Host view: localhost on the assigned host port, not the alias/container port.
        Assert.Equal("localhost", env["PRIMARY-DB_HOST"]);
        Assert.Equal("54321", env["PRIMARY-DB_PORT"]);
        // Connection string is rebuilt with the host coordinates.
        var cs = env["PRIMARY-DB_CONNECTION_STRING"];
        Assert.Contains("Host=localhost", cs);
        Assert.Contains("Port=54321", cs);
    }

    [Fact]
    public void Implements_IHostEnvContributor()
    {
        var cfg = new Datastore { Name = "db", Type = "aurora-mysql", Version = "8.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        Assert.IsAssignableFrom<IHostEnvContributor>(svc);
    }

    [Fact]
    public void Name_MatchesConfig()
    {
        var cfg = new Datastore { Name = "my-db", Type = "aurora-mysql", Version = "8.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        Assert.Equal("my-db", svc.Name);
    }

    [Fact]
    public void DependsOn_Empty()
    {
        var cfg = new Datastore { Name = "db", Type = "aurora-mysql", Version = "8.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        Assert.Empty(svc.DependsOn);
    }

    [Fact]
    public void Implements_IEnvContributor()
    {
        var cfg = new Datastore { Name = "db", Type = "aurora-mysql", Version = "8.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        Assert.IsAssignableFrom<IEnvContributor>(svc);
    }

    [Fact]
    public void Implements_ILogProvider()
    {
        var cfg = new Datastore { Name = "db", Type = "aurora-mysql", Version = "8.0" };
        var svc = new DatastoreService(cfg, ".", "test", _docker.Object);
        Assert.IsAssignableFrom<ILogProvider>(svc);
    }
}
