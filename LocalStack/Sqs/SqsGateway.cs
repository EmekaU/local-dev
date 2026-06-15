using Amazon.SQS;
using Amazon.SQS.Model;

namespace Localdev.LocalStack;

/// <summary>SQS provisioning against LocalStack. Implements the
/// <see cref="IQueueGateway"/> capability seam.</summary>
internal sealed class SqsGateway(IAmazonSQS sqs) : IQueueGateway
{
    public async Task CreateQueueAsync(string name, bool withDeadLetterQueue,
        CancellationToken ct = default)
    {
        try
        {
            await sqs.GetQueueUrlAsync(name, ct);
            return;
        }
        catch (QueueDoesNotExistException)
        {
        }

        var createResp = await sqs.CreateQueueAsync(
            new CreateQueueRequest { QueueName = name }, ct);

        if (!withDeadLetterQueue) return;

        var dlqResp = await sqs.CreateQueueAsync(
            new CreateQueueRequest { QueueName = $"{name}-dlq" }, ct);

        var dlqAttrs = await sqs.GetQueueAttributesAsync(
            new GetQueueAttributesRequest
            {
                QueueUrl = dlqResp.QueueUrl,
                AttributeNames = ["QueueArn"]
            }, ct);

        await sqs.SetQueueAttributesAsync(
            new SetQueueAttributesRequest
            {
                QueueUrl = createResp.QueueUrl,
                Attributes = new Dictionary<string, string>
                {
                    ["RedrivePolicy"] =
                        $"{{\"deadLetterTargetArn\":\"{dlqAttrs.QueueARN}\",\"maxReceiveCount\":\"3\"}}"
                }
            }, ct);
    }

    public async Task DeleteQueueAsync(string name, CancellationToken ct = default)
    {
        try
        {
            var url = (await sqs.GetQueueUrlAsync(name, ct)).QueueUrl;
            await sqs.DeleteQueueAsync(url, ct);
        }
        catch (QueueDoesNotExistException)
        {
        }
    }
}
