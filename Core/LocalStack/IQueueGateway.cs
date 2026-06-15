namespace Localdev.LocalStack;

/// <summary>Message-queue provisioning (SQS and work-alikes). A narrow,
/// AWS-SDK-free capability seam. Every method is idempotent.</summary>
public interface IQueueGateway
{
    /// <summary>Creates a queue, optionally with a paired dead-letter queue
    /// (<c>{name}-dlq</c>) wired in via a redrive policy.</summary>
    Task CreateQueueAsync(string name, bool withDeadLetterQueue, CancellationToken ct = default);
    Task DeleteQueueAsync(string name, CancellationToken ct = default);
}
