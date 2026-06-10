using Localdev.Observe;

namespace Localdev.LocalStack;

/// <summary>Enumerates the AWS primitives that actually exist inside the shared
/// LocalStack instance — S3 buckets, SQS queues, SNS topics, etc.
///
/// <para><see cref="Observer"/> reconstructs <b>container</b> state from Docker
/// labels, but resources have no container of their own — they live <i>inside</i>
/// the single LocalStack container and are invisible to Docker label
/// introspection. This interface is the missing seam: it answers "what resources
/// are really there?" by querying LocalStack's AWS APIs.</para>
///
/// <para>It is intentionally declared in Core, with no AWS SDK dependency, so the
/// pure observation layer stays decoupled — exactly like <c>IDockerClient</c>.
/// The concrete implementation belongs in the LocalStack assembly (which owns the
/// AWS SDK clients), and gets injected into <see cref="Observer"/> so it can
/// populate <see cref="State.Resources"/> instead of returning an empty list.</para>
///
/// <para>Note on scoping: LocalStack is shared across every project on the machine
/// and resources carry no project label, so an implementation must decide how to
/// attribute a resource to a project (e.g. cross-referencing the desired set from
/// config, or a naming convention). That decision is left to the implementer.</para>
/// </summary>
public interface ILocalStackInspector
{
    /// <summary>Returns the resources currently present in LocalStack.
    /// Each returned <see cref="ResourceState"/> represents something that exists
    /// (<see cref="ResourceState.Exists"/> = <c>true</c>).</summary>
    Task<IReadOnlyList<ResourceState>> ListResourcesAsync(CancellationToken ct = default);
}
