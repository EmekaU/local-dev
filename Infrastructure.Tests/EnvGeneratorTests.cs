using Localdev.Env;

namespace Localdev.Infrastructure.Tests;

public class EnvGeneratorTests
{
    [Fact]
    public void Generate_NoContributors_ReturnsDefaultLocalStackEnv()
    {
        var env = EnvGenerator.Generate([]);
        Assert.Equal("http://localhost:4566", env["LOCALSTACK_ENDPOINT"]);
        Assert.Equal("us-east-1", env["AWS_DEFAULT_REGION"]);
        Assert.Equal("test", env["AWS_ACCESS_KEY_ID"]);
        Assert.Equal("test", env["AWS_SECRET_ACCESS_KEY"]);
        Assert.Equal("us-east-1", env["AWS_REGION"]);
    }

    [Fact]
    public void Generate_SingleContributor_IncludesContribution()
    {
        var env = EnvGenerator.Generate([
            new StubContributor(new() { ["MY_KEY"] = "my-value" })
        ]);
        Assert.Equal("my-value", env["MY_KEY"]);
    }

    [Fact]
    public void Generate_MultipleContributors_MergesAll()
    {
        var env = EnvGenerator.Generate([
            new StubContributor(new() { ["A"] = "1" }),
            new StubContributor(new() { ["B"] = "2" })
        ]);
        Assert.Equal("1", env["A"]);
        Assert.Equal("2", env["B"]);
    }

    [Fact]
    public void Generate_ContributorsWithSameKeySameValue_Accepted()
    {
        var env = EnvGenerator.Generate([
            new StubContributor(new() { ["KEY"] = "same" }),
            new StubContributor(new() { ["KEY"] = "same" })
        ]);
        Assert.Equal("same", env["KEY"]);
    }

    [Fact]
    public void Generate_ContributorsWithSameKeyDifferentValue_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            EnvGenerator.Generate([
                new StubContributor(new() { ["KEY"] = "one" }),
                new StubContributor(new() { ["KEY"] = "two" })
            ]));
    }

    [Fact]
    public void Generate_EmptyContributor_Skipped()
    {
        var env = EnvGenerator.Generate([
            new StubContributor(new())
        ]);
        Assert.Equal("http://localhost:4566", env["LOCALSTACK_ENDPOINT"]);
    }

    [Fact]
    public async Task WriteEnvFile_WritesCorrectContent()
    {
        var dir = Path.Combine(Path.GetTempPath(), "localdev-env-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var env = new Dictionary<string, string> { ["KEY"] = "value", ["DB_HOST"] = "localhost" };
            await EnvGenerator.WriteEnvFileAsync(dir, env);

            var content = await File.ReadAllTextAsync(Path.Combine(dir, ".env"));
            Assert.Contains("KEY=value", content);
            Assert.Contains("DB_HOST=localhost", content);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task WriteContainerEnv_OverridesEndpoint()
    {
        var dir = Path.Combine(Path.GetTempPath(), "localdev-env-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var hostEnv = new Dictionary<string, string> { ["LOCALSTACK_ENDPOINT"] = "http://localhost:4566" };
            await EnvGenerator.WriteContainerEnvAsync(dir, hostEnv);

            var content = await File.ReadAllTextAsync(Path.Combine(dir, ".env.container"));
            Assert.Contains("LOCALSTACK_ENDPOINT=http://localstack:4566", content);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task WriteContainerEnv_RewritesEndpointEmbeddedInValues()
    {
        var dir = Path.Combine(Path.GetTempPath(), "localdev-env-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var env = new Dictionary<string, string>
            {
                ["TaskQueueUrl"] = "http://localhost:4566/000000000000/localdev-p-tasks",
                ["UNRELATED"] = "localhost"
            };
            await EnvGenerator.WriteContainerEnvAsync(dir, env);

            var content = await File.ReadAllTextAsync(Path.Combine(dir, ".env.container"));
            Assert.Contains("TaskQueueUrl=http://localstack:4566/000000000000/localdev-p-tasks", content);
            Assert.Contains("UNRELATED=localhost", content);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void GenerateHostEnv_UsesHostPortForHostContributor()
    {
        var svc = new StubHostService("db");
        var env = EnvGenerator.GenerateHostEnv([svc], new Dictionary<string, int> { ["db"] = 55000 });

        Assert.Equal("localhost", env["DB_HOST"]);
        Assert.Equal("55000", env["DB_PORT"]);
    }

    [Fact]
    public void GenerateHostEnv_NoHostPort_FallsBackToContainerView()
    {
        var svc = new StubHostService("db");
        var env = EnvGenerator.GenerateHostEnv([svc], new Dictionary<string, int>());

        Assert.Equal("db", env["DB_HOST"]);
        Assert.Equal("5432", env["DB_PORT"]);
    }

    [Fact]
    public void GenerateHostEnv_PlainContributor_Unaffected()
    {
        var env = EnvGenerator.GenerateHostEnv(
            [new StubContributor(new() { ["MY_KEY"] = "my-value" })],
            new Dictionary<string, int>());

        Assert.Equal("my-value", env["MY_KEY"]);
    }

    private sealed class StubContributor(
        Dictionary<string, string> contribution) : IEnvContributor
    {
        public IReadOnlyDictionary<string, string> GetEnvContribution() => contribution;
    }

    private sealed class StubHostService(string name) : IService, IHostEnvContributor
    {
        public string Name => name;
        public IReadOnlyList<string> DependsOn => [];
        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<Exception?> HealthcheckAsync(CancellationToken ct = default) => Task.FromResult<Exception?>(null);

        public IReadOnlyDictionary<string, string> GetEnvContribution() => new Dictionary<string, string>
        {
            ["DB_HOST"] = name,
            ["DB_PORT"] = "5432"
        };

        public IReadOnlyDictionary<string, string> GetHostEnvContribution(int hostPort) => new Dictionary<string, string>
        {
            ["DB_HOST"] = "localhost",
            ["DB_PORT"] = hostPort.ToString()
        };
    }
}
