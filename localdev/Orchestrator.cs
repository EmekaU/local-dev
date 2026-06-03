using Localdev.Apply;
using Localdev.Config;
using Localdev.Docker;
using Localdev.Observe;
using Localdev.Plan;
using Localdev.Translate;

namespace Localdev;

/// <summary>Coordinates the full lifecycle: discover config, translate
/// to services/resources, build plan, apply. Thin — all logic lives in
/// the packages it wires together.</summary>
public class Orchestrator(IDockerClient docker)
{
    /// <summary>Brings a project up. Idempotent — services already
    /// running are skipped.</summary>
    public async Task UpAsync(string? startDir = null, CancellationToken ct = default)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        var config = ConfigParser.Load(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
            throw new ConfigException(
                $"Validation failed:\n{string.Join('\n', errors)}");

        var services = Translator.Services(config, docker);
        var resources = Translator.Resources(config, new AwsClients());

        // TODO: diff with observed state for true idempotency
        var plan = PlanBuilder.BuildUp(services, resources);

        var executor = new Executor(services, resources);
        await executor.ExecuteAsync(plan, ct);
    }

    /// <summary>Tears a project down. Idempotent.</summary>
    public async Task DownAsync(string? startDir = null, CancellationToken ct = default)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        var config = ConfigParser.Load(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
            throw new ConfigException(
                $"Validation failed:\n{string.Join('\n', errors)}");

        var services = Translator.Services(config, docker);
        var resources = Translator.Resources(config, new AwsClients());

        var plan = PlanBuilder.BuildDown(services, resources);

        var executor = new Executor(services, resources);
        await executor.ExecuteAsync(plan, ct);
    }

    /// <summary>Returns the observed state of a project.</summary>
    public async Task<State> StatusAsync(string? startDir = null, CancellationToken ct = default)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        var config = ConfigParser.Load(configPath);

        var observer = new Observer(docker);
        return await observer.ObserveAsync(config.Project, ct);
    }
}
