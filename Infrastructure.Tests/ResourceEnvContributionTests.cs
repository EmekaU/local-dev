using Localdev.Config;
using Localdev.LocalStack;
using Localdev.Resources;
using Moq;

namespace Localdev.Infrastructure.Tests;

public class ResourceEnvContributionTests
{
    private static IBucketGateway Buckets => new Mock<IBucketGateway>().Object;
    private static IQueueGateway Queues => new Mock<IQueueGateway>().Object;
    private static ITopicGateway Topics => new Mock<ITopicGateway>().Object;

    [Fact]
    public void S3Bucket_WithParamName_ReturnsParamMapping()
    {
        var res = new S3BucketResource(
            new S3Bucket { Name = "uploads", ParamName = "UploadsBucketName" }, Buckets);

        var env = res.GetEnvContribution();
        Assert.Equal("uploads", env["UploadsBucketName"]);
    }

    [Fact]
    public void S3Bucket_WithoutParamName_ReturnsEmpty()
    {
        var res = new S3BucketResource(new S3Bucket { Name = "uploads" }, Buckets);

        var env = res.GetEnvContribution();
        Assert.Empty(env);
    }

    [Fact]
    public void SqsQueue_WithParamName_ReturnsQueueEndpoint()
    {
        var res = new SqsQueueResource(
            new SQSQueue { Name = "tasks", ParamName = "TaskQueueUrl" }, Queues);

        var env = res.GetEnvContribution();
        Assert.StartsWith("http://localhost:4566/000000000000/tasks",
            env["TaskQueueUrl"]);
    }

    [Fact]
    public void SqsQueue_WithoutParamName_ReturnsEmpty()
    {
        var res = new SqsQueueResource(new SQSQueue { Name = "tasks" }, Queues);

        var env = res.GetEnvContribution();
        Assert.Empty(env);
    }

    [Fact]
    public void SnsTopic_WithParamName_ReturnsTopicArn()
    {
        var res = new SnsTopicResource(
            new SNSTopic { Name = "events", ParamName = "EventBusArn" }, Topics);

        var env = res.GetEnvContribution();
        Assert.EndsWith(":events", env["EventBusArn"]);
    }

    [Fact]
    public void SnsTopic_WithoutParamName_ReturnsEmpty()
    {
        var res = new SnsTopicResource(new SNSTopic { Name = "events" }, Topics);

        var env = res.GetEnvContribution();
        Assert.Empty(env);
    }
}
