using YamlDotNet.Serialization;

namespace Localdev.Config;

/// <summary>Root of .localdev/config.yaml.</summary>
public class Config
{
    [YamlMember(Alias = "project")]
    public string Project { get; set; } = string.Empty;

    [YamlMember(Alias = "ecs")]
    public List<EcsComponent> Ecs { get; set; } = [];

    [YamlMember(Alias = "lambdas")]
    public List<LambdaFunction> Lambdas { get; set; } = [];

    [YamlMember(Alias = "datastores")]
    public List<Datastore> Datastores { get; set; } = [];

    [YamlMember(Alias = "resources")]
    public Resources Resources { get; set; } = new();
}

/// <summary>A long-running container component.</summary>
public class EcsComponent
{
    [YamlMember(Alias = "name")]
    public string Name { get; set; } = string.Empty;

    [YamlMember(Alias = "dockerfile")]
    public string Dockerfile { get; set; } = string.Empty;

    /// <summary>Container port. Set to 0 to omit.</summary>
    [YamlMember(Alias = "port")]
    public int Port { get; set; }

    [YamlMember(Alias = "volumes")]
    public List<string> Volumes { get; set; } = [];

    [YamlMember(Alias = "depends_on")]
    public List<string> DependsOn { get; set; } = [];

    /// <summary>Optional HTTP endpoint for Docker healthcheck
    /// (e.g. "health" or "healthz"). Omitted if empty.</summary>
    [YamlMember(Alias = "health_endpoint")]
    public string HealthEndpoint { get; set; } = string.Empty;

    [YamlMember(Alias = "env")]
    public Dictionary<string, string> Env { get; set; } = [];
}

/// <summary>A container-based Lambda function.</summary>
public class LambdaFunction
{
    [YamlMember(Alias = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Dockerfile path, resolved relative to .localdev/.</summary>
    [YamlMember(Alias = "dockerfile")]
    public string Dockerfile { get; set; } = string.Empty;

    /// <summary>
    /// Entry point string Lambda invokes.
    /// .NET: "Assembly::Namespace.Class::Method"
    /// Python: "module.function"
    /// Node: "file.exportedFunction"
    /// </summary>
    [YamlMember(Alias = "handler")]
    public string Handler { get; set; } = string.Empty;

    [YamlMember(Alias = "memory")]
    public int Memory { get; set; }

    [YamlMember(Alias = "timeout")]
    public int Timeout { get; set; }

    [YamlMember(Alias = "environment")]
    public Dictionary<string, string> Environment { get; set; } = [];

    /// <summary>Event sources keyed by an identifier used in logs.</summary>
    [YamlMember(Alias = "events")]
    public Dictionary<string, LambdaEvent> Events { get; set; } = [];

    /// <summary>Components or resources that must be ready before deployment.</summary>
    [YamlMember(Alias = "depends_on")]
    public List<string> DependsOn { get; set; } = [];
}

/// <summary>A trigger source for a Lambda function.</summary>
public class LambdaEvent
{
    [YamlMember(Alias = "type")]
    public string Type { get; set; } = string.Empty;

    [YamlMember(Alias = "path")]
    public string Path { get; set; } = string.Empty;

    [YamlMember(Alias = "method")]
    public string Method { get; set; } = string.Empty;

    [YamlMember(Alias = "bucket")]
    public string Bucket { get; set; } = string.Empty;

    [YamlMember(Alias = "s3_events")]
    public List<string> S3Events { get; set; } = [];

    [YamlMember(Alias = "queue")]
    public string Queue { get; set; } = string.Empty;

    [YamlMember(Alias = "batch_size")]
    public int BatchSize { get; set; }

    [YamlMember(Alias = "topic")]
    public string Topic { get; set; } = string.Empty;
}

/// <summary>A managed database instance.</summary>
public class Datastore
{
    /// <summary>AWS service name (e.g. "aurora-mysql").</summary>
    [YamlMember(Alias = "type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>Engine version. Required — no defaults.</summary>
    [YamlMember(Alias = "version")]
    public string Version { get; set; } = string.Empty;

    [YamlMember(Alias = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional path to a schema file, applied at up.</summary>
    [YamlMember(Alias = "schema")]
    public string Schema { get; set; } = string.Empty;
}

/// <summary>AWS primitives provisioned in LocalStack.</summary>
public class Resources
{
    [YamlMember(Alias = "s3")]
    public List<S3Bucket> S3 { get; set; } = [];

    [YamlMember(Alias = "sqs")]
    public List<SQSQueue> SQS { get; set; } = [];

    [YamlMember(Alias = "sns")]
    public List<SNSTopic> SNS { get; set; } = [];
}

public class S3Bucket
{
    [YamlMember(Alias = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>CFN-compatible env var name used by the app in production.</summary>
    [YamlMember(Alias = "param_name")]
    public string ParamName { get; set; } = string.Empty;
}

public class SQSQueue
{
    [YamlMember(Alias = "name")]
    public string Name { get; set; } = string.Empty;

    [YamlMember(Alias = "dlq")]
    public bool DLQ { get; set; }

    /// <summary>CFN-compatible env var name used by the app in production.</summary>
    [YamlMember(Alias = "param_name")]
    public string ParamName { get; set; } = string.Empty;
}

public class SNSTopic
{
    [YamlMember(Alias = "name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>CFN-compatible env var name used by the app in production.</summary>
    [YamlMember(Alias = "param_name")]
    public string ParamName { get; set; } = string.Empty;
}
