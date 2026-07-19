namespace Localdev.LocalStack;

/// <summary>The minimal description a caller hands to
/// <see cref="IFunctionGateway.RegisterFunctionAsync"/> to deploy a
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

    /// <summary>Hash of everything that defines the function — image, handler,
    /// limits, environment, triggers. The gateway stores it as a tag on the
    /// function and replaces the function when a later registration carries a
    /// different hash.</summary>
    public string? SpecHash { get; init; }
}

/// <summary>Result of <see cref="IFunctionGateway.RegisterFunctionAsync"/>.
/// <see cref="Created"/> is <see langword="true"/> when the function was created
/// or replaced this call — the signal that event triggers need wiring.</summary>
public sealed record FunctionRegistration(string FunctionArn, bool Created);
