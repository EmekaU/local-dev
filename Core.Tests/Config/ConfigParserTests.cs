using System.Text;
using Localdev.Config;

namespace Localdev.Core.Tests.Config;

public class ConfigParserTests
{
    [Fact]
    public void Decode_MinimalValidConfig()
    {
        var cfg = DecodeYaml("project: foo\n");
        Assert.Equal("foo", cfg.Project);
    }

    [Fact]
    public void Decode_FullStructurePopulatesAllSections()
    {
        const string input = """
                             project: my-service
                             ecs:
                               - name: main-api
                                 dockerfile: ./Dockerfile
                                 port: 8080
                                 depends_on: [primary-db]
                             datastores:
                               - type: aurora-mysql
                                 version: "8.0"
                                 name: primary-db
                             resources:
                               s3:
                                 - name: uploads-bucket
                                   param_name: UploadsBucketName
                               sqs:
                                 - name: tasks-queue
                                   dlq: true
                               sns:
                                 - name: events-topic
                             """;

        var cfg = DecodeYaml(input);

        Assert.Equal("my-service", cfg.Project);
        Assert.Single(cfg.Ecs);
        Assert.Equal("main-api", cfg.Ecs[0].Name);
        Assert.Single(cfg.Datastores);
        Assert.Equal("aurora-mysql", cfg.Datastores[0].Type);
        Assert.Single(cfg.Resources.S3);
        Assert.Equal("UploadsBucketName", cfg.Resources.S3[0].ParamName);
        Assert.Single(cfg.Resources.SQS);
        Assert.True(cfg.Resources.SQS[0].DLQ);
        Assert.Single(cfg.Resources.SNS);
    }

    [Fact]
    public void Decode_OmittedOptionalFieldsDecodeAsDefaultValues()
    {
        const string input = """
                             project: foo
                             datastores:
                               - type: aurora-mysql
                                 version: "8.0"
                                 name: db
                             """;

        var cfg = DecodeYaml(input);
        Assert.Equal("", cfg.Datastores[0].Schema);
    }

    [Fact]
    public void Decode_UnknownTopLevelFieldIsRejected()
    {
        Assert.Throws<ConfigException>(() => DecodeYaml("project: foo\nbogus: bar\n"));
    }

    [Fact]
    public void Decode_UnknownNestedFieldIsRejected()
    {
        const string input = """
                             project: foo
                             ecs:
                               - name: api
                                 dockerfile: ./Dockerfile
                                 bogus: nope
                             """;
        Assert.Throws<ConfigException>(() => DecodeYaml(input));
    }

    [Fact]
    public void Decode_MalformedYamlIsRejected()
    {
        Assert.Throws<ConfigException>(() => DecodeYaml("project: foo\n  bad: indent\n: : :"));
    }

    [Fact]
    public void Decode_EmptyInputIsRejected()
    {
        Assert.Throws<ConfigException>(() => DecodeYaml(""));
    }

    private static Localdev.Config.Config DecodeYaml(string yaml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(yaml));
        return ConfigParser.Decode(stream);
    }
}
