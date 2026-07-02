namespace Localdev.LocalStack;

/// <summary>Coordinates of the single shared LocalStack instance. These are
/// domain facts — fixed for the application, not user-configurable — so they
/// live in Core (SDK-free) where both the Infrastructure services (which attach
/// containers to <see cref="NetworkName"/>) and the LocalStack assembly's
/// manager can reference them without Infrastructure taking an AWS-SDK
/// dependency.</summary>
public static class LocalStackDefaults
{
    /// <summary>Container name of the shared LocalStack instance.</summary>
    public const string ContainerName = "localdev-localstack";

    /// <summary>Docker network every project shares to reach LocalStack.</summary>
    public const string NetworkName = "localdev-shared";

    /// <summary>LocalStack image the manager pulls and runs.</summary>
    public const string DefaultImage = "localstack/localstack:3.8";

    /// <summary>Edge port LocalStack exposes for all AWS services.</summary>
    public const int DefaultPort = 4566;

    /// <summary>Endpoint as seen from the host machine.</summary>
    public const string HostEndpoint = "http://localhost:4566";

    /// <summary>Endpoint as seen from inside a project container, via the
    /// shared network alias.</summary>
    public const string ContainerEndpoint = "http://localstack:4566";
}
