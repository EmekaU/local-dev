using Localdev.Config;
using Localdev.Docker;
using Localdev.Services;
using Moq;

namespace Localdev.Infrastructure.Tests;

public class EcsServiceTests
{
    private readonly Mock<IDockerClient> _docker = new();

    private static EcsComponent Component(
        int port = 8080, Dictionary<string, string>? env = null) => new()
    {
        Name = "api",
        Dockerfile = "./Dockerfile",
        Port = port,
        Env = env ?? []
    };

    private EcsService Service(EcsComponent cfg) =>
        new(cfg, "test", ".", _docker.Object);

    private void SetupDocker(string imageId, ContainerInfo? running)
    {
        _docker.Setup(d => d.BuildImageAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(imageId);
        _docker.Setup(d => d.ListContainersAsync(
                It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(running is null ? [] : [running]);
        _docker.Setup(d => d.CreateContainerAsync(
                It.IsAny<ContainerSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("new-id");
    }

    [Fact]
    public async Task StartAsync_StampsSpecHashLabel()
    {
        var svc = Service(Component());
        SetupDocker("img1", running: null);

        ContainerSpec? captured = null;
        _docker.Setup(d => d.CreateContainerAsync(
                It.IsAny<ContainerSpec>(), It.IsAny<CancellationToken>()))
            .Callback<ContainerSpec, CancellationToken>((s, _) => captured = s)
            .ReturnsAsync("id");

        await svc.StartAsync(CancellationToken.None);

        Assert.Equal(svc.ComputeSpecHash(), captured!.Labels![Labels.SpecHash]);
    }

    [Fact]
    public async Task StartAsync_ImageAndSpecUnchanged_NoRecreate()
    {
        var svc = Service(Component());
        SetupDocker("img1", new ContainerInfo
        {
            Id = "old",
            Name = "localdev-test-api",
            State = "running",
            ImageId = "img1",
            Labels = new Dictionary<string, string> { [Labels.SpecHash] = svc.ComputeSpecHash() }
        });

        await svc.StartAsync(CancellationToken.None);

        _docker.Verify(d => d.CreateContainerAsync(
            It.IsAny<ContainerSpec>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StartAsync_SpecChanged_SameImage_Recreates()
    {
        // Running container was created from the same image but with a
        // different spec (e.g. an env var edit) — must be recreated.
        var svc = Service(Component(env: new() { ["LOG_LEVEL"] = "debug" }));
        SetupDocker("img1", new ContainerInfo
        {
            Id = "old",
            Name = "localdev-test-api",
            State = "running",
            ImageId = "img1",
            Labels = new Dictionary<string, string> { [Labels.SpecHash] = "stale-hash" }
        });

        await svc.StartAsync(CancellationToken.None);

        _docker.Verify(d => d.RemoveContainerAsync(
            "localdev-test-api", It.IsAny<CancellationToken>()), Times.Once);
        _docker.Verify(d => d.CreateContainerAsync(
            It.IsAny<ContainerSpec>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartAsync_ImageChanged_Recreates()
    {
        var svc = Service(Component());
        SetupDocker("img2", new ContainerInfo
        {
            Id = "old",
            Name = "localdev-test-api",
            State = "running",
            ImageId = "img1",
            Labels = new Dictionary<string, string> { [Labels.SpecHash] = svc.ComputeSpecHash() }
        });

        await svc.StartAsync(CancellationToken.None);

        _docker.Verify(d => d.CreateContainerAsync(
            It.IsAny<ContainerSpec>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void ComputeSpecHash_EnvOrderIrrelevant()
    {
        var a = Service(Component(env: new() { ["A"] = "1", ["B"] = "2" }));
        var b = Service(Component(env: new() { ["B"] = "2", ["A"] = "1" }));
        Assert.Equal(a.ComputeSpecHash(), b.ComputeSpecHash());
    }

    [Fact]
    public void ComputeSpecHash_PortChange_ChangesHash()
    {
        var a = Service(Component(port: 8080));
        var b = Service(Component(port: 9090));
        Assert.NotEqual(a.ComputeSpecHash(), b.ComputeSpecHash());
    }
}
