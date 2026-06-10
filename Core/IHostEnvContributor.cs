namespace Localdev;

/// <summary>An <see cref="IEnvContributor"/> whose values depend on the
/// runtime-assigned host port — e.g. a datastore published on a dynamic
/// host port. <see cref="IEnvContributor.GetEnvContribution"/> returns the
/// in-container view (reachable by network alias on the container port);
/// this returns the host view (reachable at localhost on the published port).</summary>
public interface IHostEnvContributor : IEnvContributor
{
    IReadOnlyDictionary<string, string> GetHostEnvContribution(int hostPort);
}
