using Localdev.Observe;

namespace Localdev.LocalStack;

/// <summary>Enumerates the AWS primitives that exist inside the shared LocalStack
/// instance, so the observer can report resource state that Docker labels cannot
/// see. AWS-SDK-free; implemented in the LocalStack assembly.</summary>
public interface ILocalStackInspector
{
    /// <summary>Returns the resources in LocalStack that belong to the given
    /// project, reported under their logical (config) names.</summary>
    Task<IReadOnlyList<ResourceState>> ListResourcesAsync(
        string project, CancellationToken ct = default);
}
