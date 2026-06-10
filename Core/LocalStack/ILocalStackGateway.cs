namespace Localdev.LocalStack;

/// <summary>The LocalStack operations localdev needs to provision and wire AWS
/// primitives. A narrow, AWS-SDK-free seam — exactly like <c>IDockerClient</c> —
/// so the Infrastructure layer (resources, Lambda service) depends only on Core
/// and never touches the AWS SDK directly. The concrete implementation lives in
/// the LocalStack assembly, which owns the SDK clients.
///
/// <para>Every method is idempotent: creating an existing resource or deleting a
/// missing one is a no-op, mirroring the <see cref="IResource"/> contract.</para></summary>
public interface ILocalStackGateway
{
    // ── S3 ─────────────────────────────────────────────────────
    Task CreateBucketAsync(string name, CancellationToken ct = default);
    Task DeleteBucketAsync(string name, CancellationToken ct = default);

    // ── SQS ────────────────────────────────────────────────────
    /// <summary>Creates a queue, optionally with a paired dead-letter queue
    /// (<c>{name}-dlq</c>) wired in via a redrive policy.</summary>
    Task CreateQueueAsync(string name, bool withDeadLetterQueue, CancellationToken ct = default);
    Task DeleteQueueAsync(string name, CancellationToken ct = default);

    // ── SNS ────────────────────────────────────────────────────
    Task CreateTopicAsync(string name, CancellationToken ct = default);
    Task DeleteTopicAsync(string name, CancellationToken ct = default);

    // ── Lambda ─────────────────────────────────────────────────
    /// <summary>Registers a container-based function (idempotent) and returns its ARN.</summary>
    Task<string> RegisterFunctionAsync(LambdaSpec spec, CancellationToken ct = default);
    Task DeleteFunctionAsync(string name, CancellationToken ct = default);

    /// <summary>True if a function with this name is registered. Used for healthchecks;
    /// transport-level failures propagate so the caller can surface them.</summary>
    Task<bool> FunctionExistsAsync(string name, CancellationToken ct = default);

    // ── Event wiring ───────────────────────────────────────────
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

    /// <summary>Removes every event source mapping and SNS subscription pointing at
    /// the function. Best-effort — used during teardown.</summary>
    Task RemoveEventSourcesAsync(string functionName, string functionArn,
        CancellationToken ct = default);
}
