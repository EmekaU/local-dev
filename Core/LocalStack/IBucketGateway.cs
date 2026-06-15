namespace Localdev.LocalStack;

/// <summary>Object-store provisioning (S3 and work-alikes). A narrow, AWS-SDK-free
/// capability seam; every operation is idempotent.</summary>
public interface IBucketGateway
{
    /// <summary>Creates the bucket, or does nothing if it already exists.</summary>
    Task CreateBucketAsync(string name, CancellationToken ct = default);

    /// <summary>Deletes the bucket, or does nothing if it is already gone.</summary>
    Task DeleteBucketAsync(string name, CancellationToken ct = default);
}
