using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using ConfigRes = Localdev.Config.Resources;
using Moq;

namespace Localdev.Infrastructure.Tests;

public class TranslatorTests
{
    private readonly Mock<IDockerClient> _docker = new();
    private readonly IFunctionGateway _functions = new Mock<IFunctionGateway>().Object;
    private readonly IBucketGateway _buckets = new Mock<IBucketGateway>().Object;
    private readonly IQueueGateway _queues = new Mock<IQueueGateway>().Object;
    private readonly ITopicGateway _topics = new Mock<ITopicGateway>().Object;

    [Fact]
    public void Services_EmptyConfig_ReturnsEmpty()
    {
        var cfg = new Config.Config { Project = "test" };
        var services = Translator.Services(cfg, ".", _docker.Object, _functions);
        Assert.Empty(services);
    }

    [Fact]
    public void Services_EcsComponent_ReturnsSingleService()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Ecs = [new EcsComponent { Name = "api", Dockerfile = "./Dockerfile" }]
        };

        var services = Translator.Services(cfg, ".", _docker.Object, _functions);
        Assert.Single(services);
        Assert.Equal("api", services[0].Name);
    }

    [Fact]
    public void Services_Datastore_ReturnsDatastoreService()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Datastores = [new Datastore { Name = "db", Type = "aurora-mysql", Version = "8.0" }]
        };

        var services = Translator.Services(cfg, ".", _docker.Object, _functions);
        Assert.Single(services);
        Assert.Equal("db", services[0].Name);
    }

    [Fact]
    public void Services_Lambda_ReturnsLambdaService()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Lambdas = [new LambdaFunction
            {
                Name = "fn",
                Dockerfile = "./Dockerfile",
                Handler = "app.handler"
            }]
        };

        var services = Translator.Services(cfg, ".", _docker.Object, _functions);
        Assert.Single(services);
        Assert.Equal("fn", services[0].Name);
    }

    [Fact]
    public void Services_Mixed_ReturnsAllTypes()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Ecs = [new EcsComponent { Name = "api", Dockerfile = "./Dockerfile" }],
            Datastores = [new Datastore { Name = "db", Type = "aurora-mysql", Version = "8.0" }],
            Lambdas = [new LambdaFunction { Name = "fn", Dockerfile = "./Dockerfile", Handler = "h.h" }]
        };

        var services = Translator.Services(cfg, ".", _docker.Object, _functions);
        Assert.Equal(3, services.Count);
    }

    [Fact]
    public void Resources_EmptyConfig_ReturnsEmpty()
    {
        var cfg = new Config.Config { Project = "test" };
        var resources = Translator.Resources(cfg, _buckets, _queues, _topics);
        Assert.Empty(resources);
    }

    [Fact]
    public void Resources_S3Bucket_ReturnsBucketResource()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Resources = new ConfigRes { S3 = [new S3Bucket { Name = "uploads" }] }
        };

        var resources = Translator.Resources(cfg, _buckets, _queues, _topics);
        Assert.Single(resources);
        Assert.Equal("uploads", resources[0].Name);
        Assert.Equal("s3", resources[0].Type);
    }

    [Fact]
    public void Resources_SqsQueue_ReturnsQueueResource()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Resources = new ConfigRes { SQS = [new SQSQueue { Name = "tasks", DLQ = true }] }
        };

        var resources = Translator.Resources(cfg, _buckets, _queues, _topics);
        Assert.Single(resources);
        Assert.Equal("tasks", resources[0].Name);
        Assert.Equal("sqs", resources[0].Type);
    }

    [Fact]
    public void Resources_SnsTopic_ReturnsTopicResource()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Resources = new ConfigRes { SNS = [new SNSTopic { Name = "events" }] }
        };

        var resources = Translator.Resources(cfg, _buckets, _queues, _topics);
        Assert.Single(resources);
        Assert.Equal("events", resources[0].Name);
        Assert.Equal("sns", resources[0].Type);
    }

    [Fact]
    public void Resources_Mixed_ReturnsAllTypes()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Resources = new ConfigRes
            {
                S3 = [new S3Bucket { Name = "b1" }],
                SQS = [new SQSQueue { Name = "q1" }],
                SNS = [new SNSTopic { Name = "t1" }]
            }
        };

        var resources = Translator.Resources(cfg, _buckets, _queues, _topics);
        Assert.Equal(3, resources.Count);
    }

    [Fact]
    public void EcsService_HonorsDependencies()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Ecs = [new EcsComponent
            {
                Name = "api",
                Dockerfile = "./Dockerfile",
                DependsOn = ["db", "uploads"]
            }]
        };

        var services = Translator.Services(cfg, ".", _docker.Object, _functions);
        var api = services[0];
        Assert.Equal(["db", "uploads"], api.DependsOn);
    }

    [Fact]
    public void EnvContributors_CollectsFromBoth()
    {
        var cfg = new Config.Config
        {
            Project = "test",
            Resources = new ConfigRes
            {
                S3 = [new S3Bucket { Name = "b", ParamName = "BucketName" }],
                SQS = [new SQSQueue { Name = "q", ParamName = "QueueUrl" }]
            }
        };

        var resources = Translator.Resources(cfg, _buckets, _queues, _topics);
        var services = Translator.Services(cfg, ".", _docker.Object, _functions);
        var contributors = Translator.EnvContributors(services, resources);

        Assert.Equal(2, contributors.Count);
    }
}
