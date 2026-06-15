using Amazon.S3;

namespace Localdev.LocalStack;

/// <summary>S3 provisioning against LocalStack. Implements the
/// <see cref="IBucketGateway"/> capability seam.</summary>
internal sealed class S3Gateway(IAmazonS3 s3) : IBucketGateway
{
    public async Task CreateBucketAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await s3.PutBucketAsync(name, ct);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "BucketAlreadyOwnedByYou")
        {
        }
    }

    public Task DeleteBucketAsync(string name, CancellationToken ct = default) =>
        s3.DeleteBucketAsync(name, ct);
}
