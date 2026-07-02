using Localdev.Docker;
using Localdev.LocalStack;
using Localdev.Observe;
using Moq;

namespace Localdev.Core.Tests.Observe;

public class ObserverTests
{
    private readonly Mock<IDockerClient> _docker = new();
    private readonly Mock<ILocalStackInspector> _inspector = new();

    public ObserverTests()
    {
        _inspector
            .Setup(i => i.ListResourcesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
    }

    [Fact]
    public async Task ObserveAsync_NoContainers_ReturnsEmptyState()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("my-project");

        Assert.Equal("my-project", state.Project);
        Assert.Empty(state.Services);
        Assert.Empty(state.Resources);
    }

    [Fact]
    public async Task ObserveAsync_RunningContainer_MapsServiceState()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ContainerInfo
                {
                    Id = "abc",
                    Name = "localdev-my-project-api",
                    State = "running",
                    Health = "healthy",
                    Ports = new Dictionary<int, int> { [8080] = 32768 },
                    Labels = new Dictionary<string, string>
                    {
                        [Labels.Component] = "api",
                        [Labels.ComponentType] = "ecs"
                    }
                }
            ]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("my-project");

        var svc = Assert.Single(state.Services);
        Assert.Equal("api", svc.Name);
        Assert.Equal("ecs", svc.Type);
        Assert.True(svc.Running);
        Assert.True(svc.Healthy);
        Assert.Equal(32768, svc.HostPort);
    }

    [Fact]
    public async Task ObserveAsync_StoppedContainer_RunningFalse()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ContainerInfo
                {
                    Id = "x", Name = "db", State = "exited",
                    Labels = new Dictionary<string, string>
                    {
                        [Labels.Component] = "db",
                        [Labels.ComponentType] = "datastore"
                    }
                }
            ]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("p");

        Assert.False(state.Services[0].Running);
    }

    [Fact]
    public async Task ObserveAsync_UnhealthyContainer_HealthyFalse()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ContainerInfo
                {
                    Id = "x", Name = "sick", State = "running", Health = "unhealthy",
                    Labels = new Dictionary<string, string>
                    {
                        [Labels.Component] = "sick",
                        [Labels.ComponentType] = "ecs"
                    }
                }
            ]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("p");

        Assert.False(state.Services[0].Healthy);
    }

    [Fact]
    public async Task ObserveAsync_MissingLabels_FallsBackToContainerName()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ContainerInfo { Id = "x", Name = "localdev-p-api", State = "running", Labels = null }
            ]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("p");

        Assert.Equal("localdev-p-api", state.Services[0].Name);
        Assert.Equal("unknown", state.Services[0].Type);
    }

    [Fact]
    public async Task ObserveAsync_EmptyPortsDictionary_NullHostPort()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ContainerInfo
                {
                    Id = "x", Name = "worker", State = "running",
                    Ports = new Dictionary<int, int>(),
                    Labels = new Dictionary<string, string>
                    {
                        [Labels.Component] = "worker",
                        [Labels.ComponentType] = "ecs"
                    }
                }
            ]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("p");

        Assert.Null(state.Services[0].HostPort);
    }

    [Fact]
    public async Task ObserveAsync_NoExposedPort_NullHostPort()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ContainerInfo
                {
                    Id = "x", Name = "worker", State = "running", Ports = null,
                    Labels = new Dictionary<string, string>
                    {
                        [Labels.Component] = "worker",
                        [Labels.ComponentType] = "ecs"
                    }
                }
            ]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("p");

        Assert.Null(state.Services[0].HostPort);
    }

    [Fact]
    public async Task ObserveAsync_FiltersByProjectLabel()
    {
        Dictionary<string, string>? captured = null;
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<Dictionary<string, string>?, string?, CancellationToken>((f, _, _) => captured ??= f)
            .ReturnsAsync([]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        await observer.ObserveAsync("project-a");

        Assert.NotNull(captured);
        Assert.Equal(Labels.ManagedByValue, captured![Labels.ManagedBy]);
        Assert.Equal("project-a", captured[Labels.Project]);
    }

    [Fact]
    public async Task ObserveAsync_LocalStackNotRunning_SkipsResourceQuery()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("p");

        Assert.Empty(state.Resources);
        _inspector.Verify(
            i => i.ListResourcesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ObserveAsync_LocalStackRunning_QueriesResources()
    {
        _docker.Setup(d => d.ListContainersAsync(It.IsAny<Dictionary<string, string>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new ContainerInfo
                {
                    Id = "ls", Name = LocalStackDefaults.ContainerName, State = "running"
                }
            ]);
        _inspector
            .Setup(i => i.ListResourcesAsync("p", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ResourceState { Name = "uploads", Type = "s3", Exists = true }]);

        var observer = new Observer(_docker.Object, _inspector.Object);
        var state = await observer.ObserveAsync("p");

        var res = Assert.Single(state.Resources);
        Assert.Equal("uploads", res.Name);
    }
}
