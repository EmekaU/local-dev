using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.S3;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Moq;
using ResourceNotFoundException = Amazon.Lambda.Model.ResourceNotFoundException;

namespace Localdev.LocalStack.Tests;

public class LambdaGatewayTests
{
    private readonly Mock<IAmazonLambda> _lambda = new();
    private readonly Mock<IAmazonS3> _s3 = new();
    private readonly Mock<IAmazonSimpleNotificationService> _sns = new();

    private LambdaGateway Gateway => new(_lambda.Object, _s3.Object, _sns.Object);

    private static LambdaSpec Spec(string? hash = "abc123") => new()
    {
        Name = "localdev-p-fn",
        ImageUri = "localdev-lambda-p-fn:latest",
        SpecHash = hash
    };

    private void SetupNoEventSources()
    {
        _lambda.Setup(l => l.ListEventSourceMappingsAsync(
                It.IsAny<ListEventSourceMappingsRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListEventSourceMappingsResponse { EventSourceMappings = [] });
        _sns.Setup(s => s.ListSubscriptionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListSubscriptionsResponse { Subscriptions = [] });
    }

    [Fact]
    public async Task Register_NewFunction_CreatesWithSpecHashTag()
    {
        _lambda.Setup(l => l.GetFunctionAsync(
                It.IsAny<GetFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ResourceNotFoundException("missing"));

        CreateFunctionRequest? captured = null;
        _lambda.Setup(l => l.CreateFunctionAsync(
                It.IsAny<CreateFunctionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateFunctionRequest, CancellationToken>((r, _) => captured = r)
            .ReturnsAsync(new CreateFunctionResponse { FunctionArn = "arn:new" });

        var result = await Gateway.RegisterFunctionAsync(Spec());

        Assert.True(result.Created);
        Assert.Equal("arn:new", result.FunctionArn);
        Assert.Equal("abc123", captured!.Tags["localdev.spec-hash"]);
    }

    [Fact]
    public async Task Register_UnchangedHash_ReusesExistingFunction()
    {
        _lambda.Setup(l => l.GetFunctionAsync(
                It.IsAny<GetFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetFunctionResponse
            {
                Configuration = new FunctionConfiguration { FunctionArn = "arn:existing" },
                Tags = new Dictionary<string, string> { ["localdev.spec-hash"] = "abc123" }
            });

        var result = await Gateway.RegisterFunctionAsync(Spec());

        Assert.False(result.Created);
        Assert.Equal("arn:existing", result.FunctionArn);
        _lambda.Verify(l => l.CreateFunctionAsync(
            It.IsAny<CreateFunctionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Register_ChangedHash_ReplacesFunction()
    {
        _lambda.Setup(l => l.GetFunctionAsync(
                It.IsAny<GetFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetFunctionResponse
            {
                Configuration = new FunctionConfiguration { FunctionArn = "arn:old" },
                Tags = new Dictionary<string, string> { ["localdev.spec-hash"] = "stale" }
            });
        SetupNoEventSources();
        _lambda.Setup(l => l.DeleteFunctionAsync(
                It.IsAny<DeleteFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeleteFunctionResponse());
        _lambda.Setup(l => l.CreateFunctionAsync(
                It.IsAny<CreateFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CreateFunctionResponse { FunctionArn = "arn:new" });

        var result = await Gateway.RegisterFunctionAsync(Spec());

        Assert.True(result.Created);
        Assert.Equal("arn:new", result.FunctionArn);
        _lambda.Verify(l => l.DeleteFunctionAsync(
            It.IsAny<DeleteFunctionRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RemoveFunction_Missing_DoesNotThrow()
    {
        _lambda.Setup(l => l.GetFunctionAsync(
                It.IsAny<GetFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ResourceNotFoundException("missing"));
        SetupNoEventSources();

        await Gateway.RemoveFunctionAsync("localdev-p-fn");

        _lambda.Verify(l => l.DeleteFunctionAsync(
            It.IsAny<DeleteFunctionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RemoveFunction_Existing_RemovesMappingsThenDeletes()
    {
        _lambda.Setup(l => l.GetFunctionAsync(
                It.IsAny<GetFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetFunctionResponse
            {
                Configuration = new FunctionConfiguration { FunctionArn = "arn:fn" }
            });
        _lambda.Setup(l => l.ListEventSourceMappingsAsync(
                It.IsAny<ListEventSourceMappingsRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListEventSourceMappingsResponse
            {
                EventSourceMappings = [new EventSourceMappingConfiguration { UUID = "m1" }]
            });
        _sns.Setup(s => s.ListSubscriptionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListSubscriptionsResponse { Subscriptions = [] });
        _lambda.Setup(l => l.DeleteFunctionAsync(
                It.IsAny<DeleteFunctionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeleteFunctionResponse());

        await Gateway.RemoveFunctionAsync("localdev-p-fn");

        _lambda.Verify(l => l.DeleteEventSourceMappingAsync(
            It.Is<DeleteEventSourceMappingRequest>(r => r.UUID == "m1"),
            It.IsAny<CancellationToken>()), Times.Once);
        _lambda.Verify(l => l.DeleteFunctionAsync(
            It.IsAny<DeleteFunctionRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
