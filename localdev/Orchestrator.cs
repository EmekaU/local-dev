using Localdev.Apply;
using Localdev.Config;
using Localdev.Docker;
using Localdev.Env;
using Localdev.LocalStack;
using Localdev.Observe;
using Localdev.Plan;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LocaldevConfig = Localdev.Config.Config;

namespace Localdev;

/// <summary>Coordinates a project's lifecycle — config discovery, LocalStack,
/// translation to services and resources, planning, apply, health, and env
/// generation. Thin: the real work lives in the packages it wires together.</summary>
public class Orchestrator
{
    private readonly IDockerClient _docker;
    private readonly LocalStackManager _localStack;
    private readonly LocalStackProvider _provider;
    private readonly Observer _observer;
    private readonly HealthChecker _health;
    private readonly ILogger _logger;

    public Orchestrator(IDockerClient docker, ILogger? logger = null)
    {
        _docker = docker;
        _localStack = new LocalStackManager(docker, logger);
        _provider = new LocalStackProvider(logger);
        _observer = new Observer(docker, _provider.Inspector);
        _health = new HealthChecker(logger);
        _logger = logger ?? NullLogger.Instance;
    }

    public async Task UpAsync(
        string? startDir = null,
        IProgress<OrchestratorStep>? progress = null,
        CancellationToken ct = default)
    {
        var (config, configPath) = LoadAndReport(startDir, progress);
        var projectRoot = Path.GetDirectoryName(Path.GetDirectoryName(configPath))!;

        await EnsureProjectNetwork(config, progress, ct);
        await _localStack.StartAsync(ct);
        Report(progress, "LocalStack", "Ready", OrchestratorStepStatus.Done);

        var services = Translator.Services(config, projectRoot, _docker, _provider.Functions, _logger);
        var resources = Translator.Resources(config, _provider.Buckets, _provider.Queues, _provider.Topics);

        // Everything reconciles itself on up: build-backed services rebuild and
        // recreate only when their image changed, datastores no-op when already
        // running, and resource creation is idempotent (create-if-missing). All
        // of them go through the plan each time — pre-diffing resources would
        // also drop graph nodes that services declare in depends_on.
        if (services.Count == 0 && resources.Count == 0)
        {
            _logger.LogInformation("Project {Project} has nothing to start", config.Project);
            return;
        }

        await ApplyPlan(services, resources, progress, ct);
        await _health.WaitAllAsync(services, ct);
        Report(progress, "Health", "All services healthy", OrchestratorStepStatus.Done);

        await GenerateEnv(config, projectRoot, services, resources, progress, ct);

        _logger.LogInformation("Project {Project} is up", config.Project);
    }

    /// <summary>Tears the project down from live state alone — no config needed
    /// beyond the project name. Removes every container carrying the project
    /// label, deletes the project's LocalStack resources by prefix, removes the
    /// network, and releases the shared LocalStack. Best-effort throughout.</summary>
    public async Task DownAsync(
        string? startDir = null, CancellationToken ct = default)
    {
        var project = DiscoverProject(startDir);

        var containers = await _docker.ListContainersAsync(
            new Dictionary<string, string>
            {
                [Labels.ManagedBy] = Labels.ManagedByValue,
                [Labels.Project] = project
            }, ct: ct);

        // Containers are independent at teardown — stop and remove them all
        // concurrently; each is individually best-effort.
        await Task.WhenAll(containers.Select(c =>
            TryOrLog(async () =>
            {
                await _docker.StopContainerAsync(c.Name, ct);
                await _docker.RemoveContainerAsync(c.Name, ct);
            }, $"container {c.Name}")));

        // TODO(lambda): this tears down containers and S3/SQS/SNS by prefix, but
        // not Lambda functions — they live inside LocalStack (not as containers)
        // and are not prefixed or listed by the inspector. When Lambda is
        // productionized, prefix function names and delete the project's
        // functions here too. The teardown logic currently sits unused in
        // LambdaService.StopAsync (RemoveEventSources + DeleteFunction).
        await DeleteProjectResources(project, ct);

        await TryOrLog(() => _docker.RemoveNetworkAsync(Naming.Network(project), ct), "network");
        await TryOrLog(() => _localStack.StopAsync(ct), "LocalStack");

        _logger.LogInformation("Project {Project} torn down", project);
    }

    public async Task<State> StatusAsync(
        string? startDir = null, CancellationToken ct = default)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        var config = ConfigParser.Load(configPath);
        return await _observer.ObserveAsync(config.Project, ct);
    }

    private static void Report(
        IProgress<OrchestratorStep>? progress,
        string phase, string detail, OrchestratorStepStatus status) =>
        progress?.Report(new OrchestratorStep(phase, detail, status));

    private static (LocaldevConfig config, string configPath) LoadConfig(string? startDir)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        var config = ConfigParser.Load(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
            throw new ConfigException($"Validation failed:\n{string.Join('\n', errors)}");
        return (config, configPath);
    }

    private static (LocaldevConfig config, string configPath) LoadAndReport(
        string? startDir, IProgress<OrchestratorStep>? progress)
    {
        Report(progress, "Config", "Loading...", OrchestratorStepStatus.Running);
        var (config, configPath) = LoadConfig(startDir);
        Report(progress, "Config", $"Loaded ({config.Project})", OrchestratorStepStatus.Done);
        return (config, configPath);
    }

    /// <summary>Reads only the project name — enough to tear down without
    /// validating or translating the rest of the config.</summary>
    private static string DiscoverProject(string? startDir)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        return ConfigParser.Load(configPath).Project;
    }

    private async Task EnsureProjectNetwork(
        LocaldevConfig config,
        IProgress<OrchestratorStep>? progress,
        CancellationToken ct)
    {
        Report(progress, "Network", "Creating...", OrchestratorStepStatus.Running);
        var network = Naming.Network(config.Project);
        await _docker.EnsureNetworkAsync(network,
            Labels.ProjectLabels(config.Project, "0.0.0"), ct);
        Report(progress, "Network", network, OrchestratorStepStatus.Done);
    }

    private async Task DeleteProjectResources(string project, CancellationToken ct)
    {
        var resources = await _provider.Inspector.ListResourcesAsync(project, ct);
        foreach (var r in resources)
        {
            var physical = Naming.Resource(project, r.Name);
            await TryOrLog(() => r.Type switch
            {
                "s3" => _provider.Buckets.DeleteBucketAsync(physical, ct),
                "sqs" => _provider.Queues.DeleteQueueAsync(physical, ct),
                "sns" => _provider.Topics.DeleteTopicAsync(physical, ct),
                _ => Task.CompletedTask
            }, $"resource {r.Name}");
        }
    }

    private async Task ApplyPlan(
        IReadOnlyList<IService> services,
        IReadOnlyList<IResource> resources,
        IProgress<OrchestratorStep>? progress,
        CancellationToken ct)
    {
        Report(progress, "Plan", "Building execution plan...", OrchestratorStepStatus.Running);
        var plan = PlanBuilder.BuildUp(services, resources);
        var executor = new Executor(services, resources);

        var stepProgress = new Progress<PlanStep>(step =>
        {
            var detail = step switch
            {
                StartServiceStep => "Starting...",
                CreateBucketStep => "Creating S3 bucket...",
                CreateQueueStep => "Creating SQS queue...",
                CreateTopicStep => "Creating SNS topic...",
                _ => "Running..."
            };
            Report(progress, step.Name, detail, OrchestratorStepStatus.Running);
        });

        Report(progress, "Apply", "Applying...", OrchestratorStepStatus.Running);
        try
        {
            await executor.ExecuteAsync(plan, stepProgress, ct: ct);
        }
        catch (Exception ex)
        {
            Report(progress, "Apply", ex.Message, OrchestratorStepStatus.Failed);
            throw;
        }

        foreach (var svc in services)
            Report(progress, svc.Name, "Started", OrchestratorStepStatus.Done);
        foreach (var res in resources)
            Report(progress, res.Name, "Created", OrchestratorStepStatus.Done);
    }

    private async Task GenerateEnv(
        LocaldevConfig config,
        string projectRoot,
        IReadOnlyList<IService> services,
        IReadOnlyList<IResource> resources,
        IProgress<OrchestratorStep>? progress,
        CancellationToken ct)
    {
        Report(progress, "Env", "Generating .env...", OrchestratorStepStatus.Running);
        var finalState = await _observer.ObserveAsync(config.Project, ct);

        var hostPorts = finalState.Services
            .Where(s => s.HostPort is not null)
            .ToDictionary(s => s.Name, s => s.HostPort!.Value);

        var contributors = Translator.EnvContributors(services, resources);
        var hostEnv = EnvGenerator.GenerateHostEnv(contributors, hostPorts);
        var containerEnv = EnvGenerator.Generate(contributors);
        await EnvGenerator.WriteEnvFileAsync(projectRoot, hostEnv, ct);
        await EnvGenerator.WriteContainerEnvAsync(projectRoot, containerEnv, ct);
        Report(progress, "Env", ".env written", OrchestratorStepStatus.Done);
    }

    private async Task TryOrLog(Func<Task> action, string label)
    {
        try { await action(); }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed during {Label}", label); }
    }
}
