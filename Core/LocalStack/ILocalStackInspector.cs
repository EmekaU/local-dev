using Localdev.Observe;

namespace Localdev.LocalStack;

/// <summary>Enumerates the AWS primitives that exist inside the shared LocalStack
/// instance, so the observer can report resource state that Docker labels cannot
/// see. AWS-SDK-free; implemented in the LocalStack assembly.</summary>
public interface ILocalStackInspector
{
    /// <summary>Returns the resources currently present in LocalStack.</summary>
    Task<IReadOnlyList<ResourceState>> ListResourcesAsync(CancellationToken ct = default);
}
