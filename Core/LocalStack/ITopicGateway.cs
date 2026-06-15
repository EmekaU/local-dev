namespace Localdev.LocalStack;

/// <summary>Pub/sub topic provisioning (SNS and work-alikes). A narrow,
/// AWS-SDK-free capability seam. Every method is idempotent.</summary>
public interface ITopicGateway
{
    Task CreateTopicAsync(string name, CancellationToken ct = default);
    Task DeleteTopicAsync(string name, CancellationToken ct = default);
}
