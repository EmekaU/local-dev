using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using Localdev.Services;
using Moq;

namespace Localdev.Infrastructure.Tests;

public class LambdaServiceTests
{
    private readonly Mock<IDockerClient> _docker = new();
    private readonly Mock<IFunctionGateway> _gateway = new();

    private LambdaService Service(LambdaFunction cfg) =>
        new(cfg, "test", ".", _docker.Object, _gateway.Object);

    private static LambdaFunction Cfg() => new()
    {
        Name = "fn",
        Dockerfile = "./Dockerfile",
        Handler = "app.handler",
        Events = new Dictionary<string, LambdaEvent>
        {
            ["on-upload"] = new()
            {
                Type = "s3",
                Bucket = "uploads",
                S3Events = ["s3:ObjectCreated:*"]
            }
        }
    };

    private void SetupBuild(string imageId = "sha256:img1") =>
        _docker.Setup(d => d.BuildImageAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(imageId);

    [Fact]
    public async Task StartAsync_RegistersUnderProjectScopedName_WithSpecHash()
    {
        var svc = Service(Cfg());
        SetupBuild();

        LambdaSpec? captured = null;
        _gateway.Setup(g => g.RegisterFunctionAsync(
                It.IsAny<LambdaSpec>(), It.IsAny<CancellationToken>()))
            .Callback<LambdaSpec, CancellationToken>((s, _) => captured = s)
            .ReturnsAsync(new FunctionRegistration("arn:fn", Created: true));

        await svc.StartAsync(CancellationToken.None);

        Assert.Equal("localdev-test-fn", captured!.Name);
        Assert.Equal(svc.ComputeSpecHash("sha256:img1"), captured.SpecHash);
    }

    [Fact]
    public async Task StartAsync_Created_WiresTriggersWithPrefixedResources()
    {
        var svc = Service(Cfg());
        SetupBuild();
        _gateway.Setup(g => g.RegisterFunctionAsync(
                It.IsAny<LambdaSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FunctionRegistration("arn:fn", Created: true));

        await svc.StartAsync(CancellationToken.None);

        _gateway.Verify(g => g.WireS3TriggerAsync(
            "localdev-test-fn", "arn:fn", "localdev-test-uploads",
            It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task StartAsync_UpToDate_SkipsTriggerWiring()
    {
        var svc = Service(Cfg());
        SetupBuild();
        _gateway.Setup(g => g.RegisterFunctionAsync(
                It.IsAny<LambdaSpec>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FunctionRegistration("arn:fn", Created: false));

        await svc.StartAsync(CancellationToken.None);

        _gateway.Verify(g => g.WireS3TriggerAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task StopAsync_RemovesPhysicalFunction()
    {
        var svc = Service(Cfg());
        await svc.StopAsync(CancellationToken.None);

        _gateway.Verify(g => g.RemoveFunctionAsync(
            "localdev-test-fn", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void EnvContribution_UsesLogicalKeysAndPhysicalValues()
    {
        var env = Service(Cfg()).GetEnvContribution();

        Assert.Equal("localdev-test-fn", env["LAMBDA_FN_NAME"]);
        Assert.EndsWith(":function:localdev-test-fn", env["LAMBDA_FN_ARN"]);
    }

    [Fact]
    public void ComputeSpecHash_ChangesWithImageEnvAndEvents()
    {
        var baseline = Service(Cfg()).ComputeSpecHash("img1");

        Assert.NotEqual(baseline, Service(Cfg()).ComputeSpecHash("img2"));

        var withEnv = Cfg();
        withEnv.Environment["LOG_LEVEL"] = "debug";
        Assert.NotEqual(baseline, Service(withEnv).ComputeSpecHash("img1"));

        var withEvent = Cfg();
        withEvent.Events["on-upload"].S3Events.Add("s3:ObjectRemoved:*");
        Assert.NotEqual(baseline, Service(withEvent).ComputeSpecHash("img1"));

        Assert.Equal(baseline, Service(Cfg()).ComputeSpecHash("img1"));
    }
}
