namespace Localdev;

/// <summary>Implemented by Services and Resources that contribute
/// env vars to the generated .env file. Components with no env
/// contribution skip this interface entirely.</summary>
public interface IEnvContributor
{
    IReadOnlyDictionary<string, string> GetEnvContribution();
}
