namespace Localdev.LocalStack;

/// <summary>Container-based function provisioning and event-trigger wiring (Lambda
/// and work-alikes). A narrow, AWS-SDK-free capability seam; every operation is
/// idempotent.</summary>
public interface IFunctionGateway
{
    /// <summary>Registers a container-based function and returns its ARN. When a
    /// function with the same name already exists and its stored spec hash
    /// matches <see cref="LambdaSpec.SpecHash"/>, the existing function is
    /// reused; otherwise it is replaced.</summary>
    Task<FunctionRegistration> RegisterFunctionAsync(LambdaSpec spec, CancellationToken ct = default);

    /// <summary>Removes the function together with every event source mapping and
    /// subscription attached to it, or does nothing if it is already gone.</summary>
    Task RemoveFunctionAsync(string name, CancellationToken ct = default);

    /// <summary>Determines whether a function with the given name is registered.</summary>
    Task<bool> FunctionExistsAsync(string name, CancellationToken ct = default);

    /// <summary>Grants S3 invoke permission and adds a bucket notification that
    /// invokes the function for the given CloudFormation-style S3 event names.</summary>
    Task WireS3TriggerAsync(string functionName, string functionArn, string bucket,
        IReadOnlyList<string> s3Events, CancellationToken ct = default);

    /// <summary>Creates an event source mapping from the queue to the function.</summary>
    Task WireSqsTriggerAsync(string functionName, string queue, int batchSize,
        CancellationToken ct = default);

    /// <summary>Subscribes the function to the topic and grants SNS invoke permission.</summary>
    Task WireSnsTriggerAsync(string functionName, string functionArn, string topic,
        CancellationToken ct = default);
}
