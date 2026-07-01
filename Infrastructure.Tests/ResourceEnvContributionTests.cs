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
    public void S3Bucket_WithParamName_ReturnsProjectPrefixedName()
    {
        var res = new S3BucketResource(
            new S3Bucket { Name = "uploads", ParamName = "UploadsBucketName" }, "proj", Buckets);

        var env = res.GetEnvContribution();
        Assert.Equal("localdev-proj-uploads", env["UploadsBucketName"]);
    }

    [Fact]
    public void S3Bucket_WithoutParamName_ReturnsEmpty()
    {
        var res = new S3BucketResource(new S3Bucket { Name = "uploads" }, "proj", Buckets);

        var env = res.GetEnvContribution();
        Assert.Empty(env);
    }

    [Fact]
    public void SqsQueue_WithParamName_ReturnsProjectPrefixedEndpoint()
    {
        var res = new SqsQueueResource(
            new SQSQueue { Name = "tasks", ParamName = "TaskQueueUrl" }, "proj", Queues);

        var env = res.GetEnvContribution();
        Assert.StartsWith("http://localhost:4566/000000000000/localdev-proj-tasks",
            env["TaskQueueUrl"]);
    }

    [Fact]
    public void SqsQueue_WithoutParamName_ReturnsEmpty()
    {
        var res = new SqsQueueResource(new SQSQueue { Name = "tasks" }, "proj", Queues);

        var env = res.GetEnvContribution();
        Assert.Empty(env);
    }

    [Fact]
    public void SnsTopic_WithParamName_ReturnsProjectPrefixedArn()
    {
        var res = new SnsTopicResource(
            new SNSTopic { Name = "events", ParamName = "EventBusArn" }, "proj", Topics);

        var env = res.GetEnvContribution();
        Assert.EndsWith(":localdev-proj-events", env["EventBusArn"]);
    }

    [Fact]
    public void SnsTopic_WithoutParamName_ReturnsEmpty()
    {
        var res = new SnsTopicResource(new SNSTopic { Name = "events" }, "proj", Topics);

        var env = res.GetEnvContribution();
        Assert.Empty(env);
    }
}
