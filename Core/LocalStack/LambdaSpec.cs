namespace Localdev.LocalStack;

/// <summary>The minimal description a caller hands to
/// <see cref="ILocalStackGateway.RegisterFunctionAsync"/> to deploy a
/// container-based Lambda. Deliberately free of AWS SDK types so the
/// Infrastructure layer never references the SDK — the gateway translates
/// this into a <c>CreateFunctionRequest</c> internally.</summary>
public sealed record LambdaSpec
{
    /// <summary>Function name, used as the LocalStack function identifier.</summary>
    public required string Name { get; init; }

    /// <summary>Docker image tag LocalStack runs when the function is invoked.</summary>
    public required string ImageUri { get; init; }

    /// <summary>Invocation timeout in seconds. Non-positive means "use the default".</summary>
    public int TimeoutSeconds { get; init; }

    /// <summary>Memory allocation in MB. Non-positive means "use the default".</summary>
    public int MemoryMb { get; init; }

    /// <summary>User-supplied environment variables for the function. The gateway
    /// adds the LocalStack endpoint variables on top of these.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; }
        = new Dictionary<string, string>();
}
