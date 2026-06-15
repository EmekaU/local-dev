using Amazon.Lambda;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.SimpleNotificationService;
using Amazon.SQS;

namespace Localdev.LocalStack;

/// <summary>Pre-configured AWS SDK clients pointing at LocalStack.
/// All clients share the same credentials and ServiceURL.
/// Internal to this assembly — callers go through the capability seams
/// (<see cref="IBucketGateway"/>, <see cref="IQueueGateway"/>,
/// <see cref="ITopicGateway"/>, <see cref="IFunctionGateway"/>) and
/// <see cref="ILocalStackInspector"/>, never the SDK clients directly.</summary>
internal sealed record AwsClients
{
    public required IAmazonS3 S3 { get; init; }
    public required IAmazonSQS SQS { get; init; }
    public required IAmazonSimpleNotificationService SNS { get; init; }
    public required IAmazonLambda Lambda { get; init; }

    /// <summary>Creates clients pointed at LocalStack's default endpoint.
    /// In the shared-LocalStack model, project containers reach it at
    /// http://localstack:4566; the tool itself reaches it at
    /// http://localhost:4566.</summary>
    public static AwsClients ForLocalStack(string serviceUrl = "http://localhost:4566")
    {
        var credentials = new BasicAWSCredentials("test", "test");

        return new AwsClients
        {
            S3 = new AmazonS3Client(credentials,
                new AmazonS3Config { ServiceURL = serviceUrl, ForcePathStyle = true, UseHttp = true }),
            SQS = new AmazonSQSClient(credentials,
                new AmazonSQSConfig { ServiceURL = serviceUrl, UseHttp = true }),
            SNS = new AmazonSimpleNotificationServiceClient(credentials,
                new AmazonSimpleNotificationServiceConfig { ServiceURL = serviceUrl, UseHttp = true }),
            Lambda = new AmazonLambdaClient(credentials,
                new AmazonLambdaConfig { ServiceURL = serviceUrl, UseHttp = true })
        };
    }
}
