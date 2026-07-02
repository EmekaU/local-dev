using DockerContainerSpec = Localdev.Docker.ContainerSpec;
using Docker.DotNet.Models;
using Localdev.Docker;

namespace Localdev.Docker.Tests;

public class DockerClientTests
{

    [Theory]
    [InlineData("30s", 30)]
    [InlineData("5s", 5)]
    [InlineData("2m", 120)]
    [InlineData("1h", 3600)]
    [InlineData("500ms", 0.5)]
    public void ParseDuration_Valid_ReturnsExpected(string input, double seconds)
    {
        var result = DockerClient.ParseDuration(input);
        Assert.NotNull(result);
        Assert.Equal(TimeSpan.FromSeconds(seconds), result.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ParseDuration_NullOrEmpty_ReturnsNull(string? input)
    {
        Assert.Null(DockerClient.ParseDuration(input));
    }

    [Fact]
    public void ParseDuration_InvalidFormat_ReturnsNull()
    {
        Assert.Null(DockerClient.ParseDuration("not-a-duration"));
    }

    [Fact]
    public void ToCreateParameters_MinimalSpec_SetsNameAndImage()
    {
        var spec = new DockerContainerSpec { Name = "api", Image = "my-app:latest" };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.Equal("api", p.Name);
        Assert.Equal("my-app:latest", p.Image);
        Assert.Null(p.Cmd);
        Assert.Null(p.Env);
    }

    [Fact]
    public void ToCreateParameters_WithCommand_SetsCmd()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Cmd = ["echo", "hello"]
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.Equal(["echo", "hello"], p.Cmd);
    }

    [Fact]
    public void ToCreateParameters_WithEnv_FormatsKeyValue()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Env = new Dictionary<string, string> { ["KEY"] = "value", ["DB_HOST"] = "localhost" }
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.Contains("KEY=value", p.Env);
        Assert.Contains("DB_HOST=localhost", p.Env);
    }

    [Fact]
    public void ToCreateParameters_WithPorts_SetsExposedAndBindings()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Ports = new Dictionary<int, int> { [8080] = 0, [5432] = 5432 }
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.NotNull(p.ExposedPorts);
        Assert.Contains("8080/tcp", p.ExposedPorts.Keys);
        Assert.Contains("5432/tcp", p.ExposedPorts.Keys);

        Assert.NotNull(p.HostConfig?.PortBindings);
        Assert.Equal("", p.HostConfig.PortBindings["8080/tcp"][0].HostPort);
        Assert.Equal("5432", p.HostConfig.PortBindings["5432/tcp"][0].HostPort);
    }

    [Fact]
    public void ToCreateParameters_WithNamedVolumes_CreatesBinds()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Volumes = [new VolumeMount { Source = "data", Target = "/data" }]
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.NotNull(p.HostConfig?.Binds);
        Assert.Contains("data:/data", p.HostConfig.Binds);
    }

    [Fact]
    public void ToCreateParameters_WithBindMounts_CreatesMounts()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Volumes = [new VolumeMount
            {
                Source = "/host/path",
                Target = "/container/path",
                ReadOnly = true
            }]
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.NotNull(p.HostConfig?.Mounts);
        var mount = p.HostConfig.Mounts[0];
        Assert.Equal("bind", mount.Type);
        Assert.Equal("/host/path", mount.Source);
        Assert.Equal("/container/path", mount.Target);
        Assert.True(mount.ReadOnly);
    }

    [Fact]
    public void ToCreateParameters_WithLabels_SetsLabels()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Labels = new Dictionary<string, string> { ["env"] = "dev" }
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.Equal("dev", p.Labels?["env"]);
    }

    [Fact]
    public void ToCreateParameters_WithHealthcheck_SetsHealthConfig()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Healthcheck = new ContainerHealthcheck
            {
                Test = ["CMD", "curl", "localhost:8080"],
                Interval = "10s",
                Timeout = "3s",
                Retries = 5
            }
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.NotNull(p.Healthcheck);
        Assert.Equal(["CMD", "curl", "localhost:8080"], p.Healthcheck.Test);
        Assert.Equal(TimeSpan.FromSeconds(10), p.Healthcheck.Interval);
        Assert.Equal(TimeSpan.FromSeconds(3), p.Healthcheck.Timeout);
        Assert.Equal(5, p.Healthcheck.Retries);
    }

    [Fact]
    public void ToCreateParameters_NoHealthcheck_NullHealthConfig()
    {
        var spec = new DockerContainerSpec { Name = "api", Image = "alpine" };
        var p = DockerClient.ToCreateParameters(spec);
        Assert.Null(p.Healthcheck);
    }

    [Fact]
    public void ToCreateParameters_WithAliases_SetsPrimaryNetworkEndpointAliases()
    {
        var spec = new DockerContainerSpec
        {
            Name = "localdev-proj-primary-db",
            Image = "postgres:16",
            Networks = ["localdev-proj", "localdev-shared"],
            Aliases = ["primary-db"]
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.Equal("localdev-proj", p.HostConfig.NetworkMode);
        Assert.NotNull(p.NetworkingConfig);
        var endpoint = Assert.Contains("localdev-proj", p.NetworkingConfig.EndpointsConfig);
        Assert.Equal(["primary-db"], endpoint.Aliases);
    }

    [Fact]
    public void ToCreateParameters_NoAliases_NullNetworkingConfig()
    {
        var spec = new DockerContainerSpec
        {
            Name = "api",
            Image = "alpine",
            Networks = ["localdev-proj"]
        };

        var p = DockerClient.ToCreateParameters(spec);

        Assert.Null(p.NetworkingConfig);
    }

    [Fact]
    public void ToContainerInfo_MapsFields()
    {
        var response = new ContainerListResponse
        {
            ID = "abc123",
            Names = ["/my-container"],
            State = "running",
            Status = "Up 2 hours (healthy)",
            Ports =
            [
                new Port { PrivatePort = 8080, PublicPort = 32768 }
            ],
            Labels = new Dictionary<string, string> { ["env"] = "dev" }
        };

        var info = DockerClient.ToContainerInfo(response);

        Assert.Equal("abc123", info.Id);
        Assert.Equal("my-container", info.Name);
        Assert.Equal("running", info.State);
        Assert.Equal("healthy", info.Health);
        Assert.Equal(32768, info.Ports?[8080]);
        Assert.Equal("dev", info.Labels?["env"]);
    }

    [Fact]
    public void ToContainerInfo_UnhealthyStatus()
    {
        var response = new ContainerListResponse
        {
            ID = "x",
            Names = ["/sick"],
            State = "running",
            Status = "Up 1 minute (unhealthy)"
        };

        var info = DockerClient.ToContainerInfo(response);
        Assert.Equal("unhealthy", info.Health);
    }

    [Fact]
    public void ToContainerInfo_StartingHealth_MapsToStarting()
    {
        var response = new ContainerListResponse
        {
            ID = "x",
            Names = ["/warming-up"],
            State = "running",
            Status = "Up 3 seconds (health: starting)"
        };

        var info = DockerClient.ToContainerInfo(response);
        Assert.Equal("starting", info.Health);
    }

    [Fact]
    public void ToContainerInfo_NoHealthInStatus()
    {
        var response = new ContainerListResponse
        {
            ID = "x",
            Names = ["/plain"],
            State = "running",
            Status = "Up 1 minute"
        };

        var info = DockerClient.ToContainerInfo(response);
        Assert.Null(info.Health);
    }

    [Fact]
    public void ToContainerInfo_UnpublishedExposedPort_Excluded()
    {
        // mysql:8.0 exposes 33060 without publishing it — PublicPort comes
        // back 0 and must not shadow the real published port.
        var response = new ContainerListResponse
        {
            ID = "x",
            Names = ["/db"],
            State = "running",
            Status = "Up",
            Ports =
            [
                new Port { PrivatePort = 33060, PublicPort = 0 },
                new Port { PrivatePort = 3306, PublicPort = 32808 }
            ]
        };

        var info = DockerClient.ToContainerInfo(response);

        var port = Assert.Single(info.Ports!);
        Assert.Equal(3306, port.Key);
        Assert.Equal(32808, port.Value);
    }

    [Fact]
    public void ToContainerInfo_Ipv4AndIpv6Entries_Deduplicated()
    {
        var response = new ContainerListResponse
        {
            ID = "x",
            Names = ["/api"],
            State = "running",
            Status = "Up",
            Ports =
            [
                new Port { PrivatePort = 8080, PublicPort = 32810, IP = "0.0.0.0" },
                new Port { PrivatePort = 8080, PublicPort = 32810, IP = "::" }
            ]
        };

        var info = DockerClient.ToContainerInfo(response);

        Assert.Equal(32810, Assert.Single(info.Ports!).Value);
    }

    [Fact]
    public void ToContainerInfo_NoLabels()
    {
        var response = new ContainerListResponse
        {
            ID = "x",
            Names = ["/nolabel"],
            State = "running",
            Status = "Up"
        };

        var info = DockerClient.ToContainerInfo(response);
        Assert.Null(info.Labels);
    }

    [Theory]
    [InlineData("node_modules", "node_modules", true)]
    [InlineData("node_modules/pkg/index.js", "node_modules", true)]
    [InlineData("src/node_modules/x", "node_modules", false)]
    [InlineData("bin", "bin/", true)]
    [InlineData("app.log", "*.log", true)]
    [InlineData("logs/app.log", "*.log", false)]
    [InlineData("deep/a/b.txt", "**/*.txt", true)]
    [InlineData(".env", ".env", true)]
    [InlineData(".env.local", ".env.*", true)]
    [InlineData(".env", ".env.*", false)]
    public void IsIgnored_MatchesDockerignoreSemantics(string path, string pattern, bool expected)
    {
        Assert.Equal(expected, DockerClient.IsIgnored(path, pattern));
    }

    [Fact]
    public void IsIgnored_AnyOfMultiplePatternsMatches()
    {
        Assert.True(DockerClient.IsIgnored("obj/Debug/app.dll", "bin/", "obj/", "*.log"));
        Assert.False(DockerClient.IsIgnored("src/Program.cs", "bin/", "obj/", "*.log"));
    }
}
