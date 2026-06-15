using Microsoft.Extensions.Logging;

namespace Localdev.LocalStack;

/// <summary>Builds one set of AWS SDK clients pointed at LocalStack and exposes
/// the capability seams the rest of localdev depends on. Swapping backends means
/// providing a sibling bundle that returns different implementations of these
/// same interfaces.</summary>
public sealed class LocalStackProvider
{
    public IBucketGateway Buckets { get; }
    public IQueueGateway Queues { get; }
    public ITopicGateway Topics { get; }
    public IFunctionGateway Functions { get; }
    public ILocalStackInspector Inspector { get; }

    public LocalStackProvider(
        ILogger? logger = null, string serviceUrl = "http://localhost:4566")
    {
        var aws = AwsClients.ForLocalStack(serviceUrl);
        Buckets = new S3Gateway(aws.S3);
        Queues = new SqsGateway(aws.SQS);
        Topics = new SnsGateway(aws.SNS);
        Functions = new LambdaGateway(aws.Lambda, aws.S3, aws.SNS, logger);
        Inspector = new LocalStackInspector(aws);
    }
}
