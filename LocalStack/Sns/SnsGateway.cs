using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;

namespace Localdev.LocalStack;

/// <summary>SNS provisioning against LocalStack. Implements the
/// <see cref="ITopicGateway"/> capability seam.</summary>
internal sealed class SnsGateway(IAmazonSimpleNotificationService sns) : ITopicGateway
{
    public async Task CreateTopicAsync(string name, CancellationToken ct = default)
    {
        await sns.CreateTopicAsync(new CreateTopicRequest { Name = name }, ct);
    }

    public async Task DeleteTopicAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await sns.DeleteTopicAsync(Arn.Topic(name), ct);
        }
        catch (NotFoundException)
        {
        }
    }
}
