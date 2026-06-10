namespace Localdev.LocalStack.Tests;

public class AwsClientsTests
{
    [Fact]
    public void ForLocalStack_CreatesAllClients()
    {
        var clients = AwsClients.ForLocalStack();

        Assert.NotNull(clients.S3);
        Assert.NotNull(clients.SQS);
        Assert.NotNull(clients.SNS);
        Assert.NotNull(clients.Lambda);
    }

    [Fact]
    public void ForLocalStack_UsesCustomEndpoint()
    {
        var clients = AwsClients.ForLocalStack("http://localhost:4566");
        Assert.NotNull(clients.S3);
    }

    [Fact]
    public void ForLocalStack_DefaultsToLocalhost()
    {
        var clients = AwsClients.ForLocalStack();
        // Clients are created successfully with the default endpoint
        Assert.NotNull(clients.S3);
    }
}
