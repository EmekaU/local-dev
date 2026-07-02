using System.Text;
using Localdev.Config;

namespace Localdev.Core.Tests.Config;

public class ConfigValidatorTests
{
    [Fact]
    public void Validate_NullConfig_ReturnsError()
    {
        var errors = ConfigValidator.Validate(null!);
        Assert.Contains("config is null", errors);
    }

    [Fact]
    public void Validate_EmptyProjectName_ReturnsError()
    {
        var cfg = Parse("project: ''");
        var errors = ConfigValidator.Validate(cfg);
        Assert.Contains(errors, e => e.Contains("project name is required"));
    }

    [Fact]
    public void Validate_InvalidProjectName_ReturnsError()
    {
        var cfg = Parse("project: Invalid_Name!");
        var errors = ConfigValidator.Validate(cfg);
        Assert.Contains(errors, e => e.Contains("invalid project name"));
    }

    [Fact]
    public void Validate_DuplicateNames_ReturnsError()
    {
        var input = """
            project: foo
            ecs:
              - name: api
                dockerfile: ./Dockerfile
            datastores:
              - type: aurora-mysql
                version: "8.0"
                name: api
            """;
        var cfg = Parse(input);
        var errors = ConfigValidator.Validate(cfg);
        Assert.Contains(errors, e => e.Contains("duplicate name"));
    }

    [Fact]
    public void Validate_ValidMinimalConfig_ReturnsNoErrors()
    {
        var cfg = Parse("project: foo");
        var errors = ConfigValidator.Validate(cfg);
        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_ValidFullConfig_ReturnsNoErrors()
    {
        var input = """
            project: my-service
            ecs:
              - name: main-api
                dockerfile: ./Dockerfile
                port: 8080
                depends_on: [primary-db]
            lambdas:
              - name: worker
                dockerfile: ./lambda.Dockerfile
                handler: handler.handler
                events:
                  process:
                    type: sqs
                    queue: tasks-queue
                depends_on: [primary-db]
            datastores:
              - type: aurora-mysql
                version: "8.0"
                name: primary-db
            resources:
              s3:
                - name: uploads-bucket
              sqs:
                - name: tasks-queue
              sns:
                - name: events-topic
            """;
        var cfg = Parse(input);
        var errors = ConfigValidator.Validate(cfg);
        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_ECS_MissingDockerfile_ReturnsError()
    {
        var input = """
            project: foo
            ecs:
              - name: api
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("dockerfile is required"));
    }

    [Fact]
    public void Validate_ECS_InvalidPort_ReturnsError()
    {
        var input = """
            project: foo
            ecs:
              - name: api
                dockerfile: ./Dockerfile
                port: 99999
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("invalid port"));
    }

    [Fact]
    public void Validate_ECS_DuplicatePort_ReturnsError()
    {
        var input = """
            project: foo
            ecs:
              - name: api
                dockerfile: ./Dockerfile
                port: 8080
              - name: admin
                dockerfile: ./Dockerfile
                port: 8080
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e =>
            e.Contains("port 8080") && e.Contains("api") && e.Contains("admin"));
    }

    [Fact]
    public void Validate_ECS_PortZero_NotTreatedAsClash()
    {
        var input = """
            project: foo
            ecs:
              - name: worker-a
                dockerfile: ./Dockerfile
              - name: worker-b
                dockerfile: ./Dockerfile
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_ECS_DependsOnUnknown_ReturnsError()
    {
        var input = """
            project: foo
            ecs:
              - name: api
                dockerfile: ./Dockerfile
                depends_on: [ghost]
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("depends_on references unknown name"));
    }

    [Fact]
    public void Validate_ECS_EmptyEnvKey_ReturnsError()
    {
        var input = """
            project: foo
            ecs:
              - name: api
                dockerfile: ./Dockerfile
                env:
                  "": value
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("empty environment variable key"));
    }

    [Fact]
    public void Validate_ECS_InvalidEnvKey_ReturnsError()
    {
        var input = """
            project: foo
            ecs:
              - name: api
                dockerfile: ./Dockerfile
                env:
                  "bad key": value
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("invalid environment variable key"));
    }

    [Fact]
    public void Validate_Lambda_MissingHandler_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("handler is required"));
    }

    [Fact]
    public void Validate_Lambda_UnsupportedEventType_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: kinesis
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("unsupported event type"));
    }

    [Fact]
    public void Validate_Lambda_ApiEvent_MissingMethod_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: api
                    path: /items
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("method is required"));
    }

    [Fact]
    public void Validate_Lambda_ApiEvent_PathMissingSlash_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: api
                    path: items
                    method: GET
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("path") && e.Contains("must start with /"));
    }

    [Fact]
    public void Validate_Lambda_S3Event_BucketNotDeclared_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: s3
                    bucket: missing-bucket
                    s3_events: [s3:ObjectCreated:*]
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("not declared in resources.s3"));
    }

    [Fact]
    public void Validate_Lambda_S3Event_MissingS3Events_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: s3
                    bucket: my-bucket
            resources:
              s3:
                - name: my-bucket
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("s3_events list is required"));
    }

    [Fact]
    public void Validate_Lambda_SQSEvent_QueueNotDeclared_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: sqs
                    queue: ghost-queue
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("not declared in resources.sqs"));
    }

    [Fact]
    public void Validate_Lambda_SQSEvent_NegativeBatchSize_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: sqs
                    queue: tasks
                    batch_size: -1
            resources:
              sqs:
                - name: tasks
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("batch_size cannot be negative"));
    }

    [Fact]
    public void Validate_Lambda_SNSEvent_TopicNotDeclared_ReturnsError()
    {
        var input = """
            project: foo
            lambdas:
              - name: fn
                dockerfile: ./Dockerfile
                handler: handler.handler
                events:
                  ev:
                    type: sns
                    topic: ghost-topic
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("not declared in resources.sns"));
    }

    [Fact]
    public void Validate_Datastore_UnsupportedType_ReturnsError()
    {
        var input = """
            project: foo
            datastores:
              - type: mongodb
                version: "7.0"
                name: db
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("unsupported type"));
    }

    [Theory]
    [InlineData("aurora-mysql")]
    [InlineData("aurora-postgres")]
    [InlineData("rds-mysql")]
    [InlineData("rds-postgres")]
    [InlineData("rds-mariadb")]
    [InlineData("documentdb")]
    [InlineData("elasticache-redis")]
    [InlineData("elasticache-memcached")]
    [InlineData("keyspaces")]
    public void Validate_Datastore_EveryMappedType_Accepted(string type)
    {
        var input = $"""
            project: foo
            datastores:
              - type: {type}
                version: "1.0"
                name: db
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.DoesNotContain(errors, e => e.Contains("unsupported type"));
    }

    [Fact]
    public void Validate_Datastore_MissingVersion_ReturnsError()
    {
        var input = """
            project: foo
            datastores:
              - type: aurora-mysql
                name: db
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("version is required"));
    }

    [Fact]
    public void Validate_Datastore_InvalidName_ReturnsError()
    {
        var input = """
            project: foo
            datastores:
              - type: aurora-mysql
                version: "8.0"
                name: INVALID
            """;
        var errors = ConfigValidator.Validate(Parse(input));
        Assert.Contains(errors, e => e.Contains("invalid datastore name"));
    }

    private static Localdev.Config.Config Parse(string yaml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(yaml));
        return ConfigParser.Decode(stream);
    }
}
