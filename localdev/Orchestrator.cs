using Localdev.Apply;
using Localdev.Config;
using Localdev.Docker;
using Localdev.Env;
using Localdev.LocalStack;
using Localdev.Observe;
using Localdev.Plan;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Localdev;

/// <summary>Coordinates the full lifecycle: discover config, manage
/// LocalStack, translate to services/resources, build plan, apply,
/// health-check, and generate env files. Thin — all logic lives in
/// the packages it wires together.</summary>
public class Orchestrator
{
    private readonly IDockerClient _docker;
    private readonly LocalStackManager _localStack;
    private readonly ILocalStackGateway _gateway;
    private readonly Observer _observer;
    private readonly ILogger _logger;

    public Orchestrator(IDockerClient docker, ILogger? logger = null)
    {
        _docker = docker;
        _localStack = new LocalStackManager(docker, logger);
        var localStackClient = new LocalStackClient(logger);
        _gateway = localStackClient;
        _observer = new Observer(docker, localStackClient);
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>Brings a project up. Idempotent — services already
    /// running are skipped. Handles LocalStack, network, containers,
    /// health checks, and env file generation.</summary>
    public async Task UpAsync(
        string? startDir = null,
        IProgress<OrchestratorStep>? progress = null,
        CancellationToken ct = default)
    {
        void Report(string phase, string detail, OrchestratorStepStatus status) =>
            progress?.Report(new OrchestratorStep(phase, detail, status));

        // Discover and load config once
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        Report("Config", "Loading...", OrchestratorStepStatus.Running);
        var config = ConfigParser.Load(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
            throw new ConfigException($"Validation failed:\n{string.Join('\n', errors)}");
        Report("Config", $"Loaded ({config.Project})", OrchestratorStepStatus.Done);

        var projectRoot = Path.GetDirectoryName(Path.GetDirectoryName(configPath))!;

        // Ensure project network
        Report("Network", "Creating...", OrchestratorStepStatus.Running);
        var projectNetwork = Naming.Network(config.Project);
        await _docker.EnsureNetworkAsync(projectNetwork,
            Labels.ProjectLabels(config.Project, "0.0.0"), ct);
        Report("Network", projectNetwork, OrchestratorStepStatus.Done);

        // Start shared LocalStack (refcounted)
        Report("LocalStack", "Starting...", OrchestratorStepStatus.Running);
        await _localStack.StartAsync(ct);
        Report("LocalStack", "Ready", OrchestratorStepStatus.Done);

        // Translate config to domain types
        var services = Translator.Services(config, projectRoot, _docker, _gateway, _logger);
        var resources = Translator.Resources(config, _gateway);

        // Diff desired vs observed — skip already-running services.
        // Also check cached state for config drift (stale .env, etc.).
        var observed = await _observer.ObserveAsync(config.Project, ct);
        var runningNames = new HashSet<string>(
            observed.Services.Where(s => s.Running).Select(s => s.Name));
        var toStart = services.Where(s => !runningNames.Contains(s.Name)).ToList();

        var existingResourceNames = new HashSet<string>(
            observed.Resources.Where(r => r.Exists).Select(r => r.Name));
        var toCreate = resources.Where(r => !existingResourceNames.Contains(r.Name)).ToList();

        var configHash = ComputeConfigHash(configPath);
        var cachedState = await ProjectState.LoadAsync(projectRoot, ct);
        var configChanged = cachedState.ConfigHash is not null &&
                            cachedState.ConfigHash != configHash;

        if (toStart.Count == 0 && toCreate.Count == 0 && !configChanged)
        {
            _logger.LogInformation("Project {Project} is already up", config.Project);
            return;
        }

        if (configChanged)
            _logger.LogInformation("Config changed — regenerating .env and restarting affected services");

        // Build and execute plan — dependency ordering via topological sort,
        // parallel execution within each layer.
        Report("Plan", "Building execution plan...", OrchestratorStepStatus.Running);
        var plan = PlanBuilder.BuildUp(toStart, toCreate);
        var executor = new Executor(toStart, toCreate);

        var stepProgress = new Progress<PlanStep>(step =>
        {
            Report(step.Name, step switch
            {
                StartServiceStep => "Starting...",
                CreateBucketStep => "Creating S3 bucket...",
                CreateQueueStep => "Creating SQS queue...",
                CreateTopicStep => "Creating SNS topic...",
                _ => "Running..."
            }, OrchestratorStepStatus.Running);
        });

        Report("Apply", "Applying...", OrchestratorStepStatus.Running);
        try
        {
            await executor.ExecuteAsync(plan, stepProgress, ct: ct);
        }
        catch (Exception ex)
        {
            Report("Apply", ex.Message, OrchestratorStepStatus.Failed);
            throw;
        }

        // Mark all planned steps as done
        foreach (var svc in toStart)
            Report(svc.Name, "Started", OrchestratorStepStatus.Done);
        foreach (var res in toCreate)
            Report(res.Name, "Created", OrchestratorStepStatus.Done);

        // Wait for healthy
        Report("Health", "Waiting for services to become healthy...", OrchestratorStepStatus.Running);
        await WaitForHealthy(toStart, ct);
        Report("Health", "All services healthy", OrchestratorStepStatus.Done);

        // Observe final state once — gives us the dynamically-assigned host
        // ports needed for the host-facing .env, and feeds drift detection.
        var finalState = await _observer.ObserveAsync(config.Project, ct);
        var hostPorts = finalState.Services
            .Where(s => s.HostPort is not null)
            .ToDictionary(s => s.Name, s => s.HostPort!.Value);

        // Generate env files. The host .env reaches datastores at
        // localhost:<assigned-port>; .env.container reaches them by alias on the
        // container port (and LocalStack at http://localstack:4566).
        Report("Env", "Generating .env...", OrchestratorStepStatus.Running);
        var contributors = Translator.EnvContributors(services, resources);
        var hostEnv = EnvGenerator.GenerateHostEnv(contributors, hostPorts);
        var containerEnv = EnvGenerator.Generate(contributors);
        await EnvGenerator.WriteEnvFileAsync(projectRoot, hostEnv, ct);
        await EnvGenerator.WriteContainerEnvAsync(projectRoot, containerEnv, ct);
        Report("Env", ".env written", OrchestratorStepStatus.Done);

        // Persist state with config hash for drift detection
        var projectState = ProjectState.FromObserverState(finalState, configHash);
        await projectState.SaveAsync(projectRoot, ct);

        _logger.LogInformation("Project {Project} is up", config.Project);
    }

    /// <summary>Tears a project down. Idempotent. Stops containers,
    /// removes networks, and handles LocalStack refcounting. Failures
    /// in individual components are logged and skipped — one stuck
    /// container should never prevent the rest from tearing down.</summary>
    public async Task DownAsync(
        string? startDir = null, CancellationToken ct = default)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        var config = ConfigParser.Load(configPath);
        var errors = ConfigValidator.Validate(config);
        if (errors.Count > 0)
            throw new ConfigException(
                $"Validation failed:\n{string.Join('\n', errors)}");

        var projectRoot = Path.GetDirectoryName(Path.GetDirectoryName(configPath))!;

        var services = Translator.Services(config, projectRoot, _docker, _gateway, _logger);
        var resources = Translator.Resources(config, _gateway);

        // Build and execute reverse plan — dependents stop before dependencies
        var plan = PlanBuilder.BuildDown(services, resources);
        var executor = new Executor(services, resources);

        var failures = new List<string>();

        try
        {
            await executor.ExecuteAsync(plan, continueOnError: true, ct: ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error during teardown");
            failures.Add(ex.Message);
        }

        // Remove project network (best-effort)
        try
        {
            var projectNetwork = Naming.Network(config.Project);
            await _docker.RemoveNetworkAsync(projectNetwork, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to remove project network");
        }

        // Decrement LocalStack refcount — stops if last project
        try
        {
            await _localStack.StopAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to stop LocalStack");
        }

        if (failures.Count > 0)
        {
            _logger.LogWarning(
                "Project {Project} torn down with {Count} failure(s):\n{Details}",
                config.Project, failures.Count, string.Join('\n', failures));
        }
        else
        {
            _logger.LogInformation("Project {Project} torn down", config.Project);
        }

        // Clear persisted state
        try
        {
            var state = ProjectState.Empty(config.Project);
            await state.SaveAsync(projectRoot, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write state.json");
        }
    }

    /// <summary>Returns the observed state of a project.</summary>
    public async Task<State> StatusAsync(
        string? startDir = null, CancellationToken ct = default)
    {
        var configPath = ConfigDiscover.Discover(startDir ?? ".");
        var config = ConfigParser.Load(configPath);
        return await _observer.ObserveAsync(config.Project, ct);
    }

    /// <summary>Flushes cached state and reloads from Docker labels.</summary>
    public async Task<State> RefreshStatusAsync(
        string project, CancellationToken ct = default)
    {
        return await _observer.ObserveAsync(project, ct);
    }

    // ── helpers ────────────────────────────────────────────────

    private static string ComputeConfigHash(string configPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(configPath);
            var hash = System.Security.Cryptography.SHA256.HashData(bytes);
            return Convert.ToHexStringLower(hash);
        }
        catch
        {
            return string.Empty; // best-effort
        }
    }

    private async Task WaitForHealthy(
        IReadOnlyList<IService> services, CancellationToken ct)
    {
        await Task.WhenAll(services.Select(svc => WaitForSingleHealthy(svc, ct)));
    }

    private async Task WaitForSingleHealthy(IService svc, CancellationToken ct)
    {
        _logger.LogInformation("Waiting for {Name} to be healthy...", svc.Name);
        for (var i = 0; i < 60; i++)
        {
            var err = await svc.HealthcheckAsync(ct);
            if (err is null)
            {
                _logger.LogInformation("{Name} is healthy", svc.Name);
                return;
            }
            if (i == 59)
                throw new InvalidOperationException(
                    $"{svc.Name} did not become healthy within 60s: {err.Message}");
            await Task.Delay(1000, ct);
        }
    }
}
