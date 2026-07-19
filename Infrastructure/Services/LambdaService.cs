using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using Microsoft.Extensions.Logging;

namespace Localdev.Services;

/// <summary>A container-based Lambda function. Builds the Docker image, then
/// registers the function under its project-scoped name and wires up S3/SQS/SNS
/// event triggers through the LocalStack gateway. LocalStack handles container
/// lifecycle for invocations.</summary>
internal sealed class LambdaService : IService, IEnvContributor
{
    private readonly LambdaFunction _cfg;
    private readonly string _project;
    private readonly string _projectRoot;
    private readonly IDockerClient _docker;
    private readonly IFunctionGateway _localStack;
    private readonly ILogger? _logger;
    private string? _functionArn;

    public LambdaService(
        LambdaFunction cfg, string project, string projectRoot,
        IDockerClient docker, IFunctionGateway localStack, ILogger? logger = null)
    {
        _cfg = cfg;
        _project = project;
        _projectRoot = projectRoot;
        _docker = docker;
        _localStack = localStack;
        _logger = logger;
    }

    public string Name => _cfg.Name;
    public IReadOnlyList<string> DependsOn => _cfg.DependsOn;

    private string PhysicalName => Naming.Resource(_project, _cfg.Name);
    private string DockerignorePath => Path.Combine(_projectRoot, ".localdev", ".dockerignore");

    /// <summary>Reconciles the function to its config and Dockerfile: rebuilds
    /// the image (an unchanged build is a cheap cache hit), registers the
    /// function under its project-scoped name, and rewires triggers only when
    /// the gateway actually created or replaced the function.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        var imageTag = $"localdev-lambda-{_project}-{_cfg.Name}:latest";
        var dockerfilePath = Path.GetFullPath(Path.Combine(_projectRoot, _cfg.Dockerfile));
        var contextDir = Path.GetDirectoryName(dockerfilePath) ?? ".";

        _logger?.LogInformation(
            "Building Lambda {Name} from {Dockerfile}...",
            _cfg.Name, Path.GetFileName(dockerfilePath));
        var imageId = await _docker.BuildImageAsync(
            contextDir, Path.GetFileName(dockerfilePath), imageTag, DockerignorePath, ct);

        var registration = await _localStack.RegisterFunctionAsync(
            new LambdaSpec
            {
                Name = PhysicalName,
                ImageUri = imageTag,
                TimeoutSeconds = _cfg.Timeout,
                MemoryMb = _cfg.Memory,
                Environment = _cfg.Environment,
                SpecHash = ComputeSpecHash(imageId)
            }, ct);

        _functionArn = registration.FunctionArn;

        if (registration.Created)
            await ConfigureEventTriggersAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        await _localStack.RemoveFunctionAsync(PhysicalName, ct);
        _functionArn = null;
    }

    public async Task<Exception?> HealthcheckAsync(CancellationToken ct)
    {
        try
        {
            return await _localStack.FunctionExistsAsync(PhysicalName, ct)
                ? null
                : new LocaldevException($"Lambda {_cfg.Name} is not registered");
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    public IReadOnlyDictionary<string, string> GetEnvContribution()
    {
        return new Dictionary<string, string>
        {
            [$"LAMBDA_{_cfg.Name.ToUpperInvariant()}_NAME"] = PhysicalName,
            [$"LAMBDA_{_cfg.Name.ToUpperInvariant()}_ARN"] =
                _functionArn ?? $"arn:aws:lambda:us-east-1:000000000000:function:{PhysicalName}",
        };
    }

    internal string ComputeSpecHash(string imageId)
    {
        var events = _cfg.Events
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => string.Join('|',
                kv.Key, kv.Value.Type, kv.Value.Bucket, kv.Value.Queue, kv.Value.Topic,
                kv.Value.BatchSize.ToString(), string.Join(',', kv.Value.S3Events)));

        var canonical = string.Join('\n',
            imageId,
            _cfg.Handler,
            _cfg.Timeout.ToString(),
            _cfg.Memory.ToString(),
            string.Join(',', _cfg.Environment.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key}={kv.Value}")),
            string.Join('\n', events));

        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexStringLower(hash)[..16];
    }

    private async Task ConfigureEventTriggersAsync(CancellationToken ct)
    {
        if (_functionArn is null) return;

        foreach (var (eventName, ev) in _cfg.Events)
        {
            try
            {
                switch (ev.Type)
                {
                    case "s3":
                        await _localStack.WireS3TriggerAsync(
                            PhysicalName, _functionArn, Naming.Resource(_project, ev.Bucket), ev.S3Events, ct);
                        break;
                    case "sqs":
                        await _localStack.WireSqsTriggerAsync(
                            PhysicalName, Naming.Resource(_project, ev.Queue), ev.BatchSize, ct);
                        break;
                    case "sns":
                        await _localStack.WireSnsTriggerAsync(
                            PhysicalName, _functionArn, Naming.Resource(_project, ev.Topic), ct);
                        break;
                    case "api":
                        _logger?.LogInformation(
                            "Lambda {Name}: API event '{Event}' is not supported yet — " +
                            "invoke the function directly through LocalStack instead",
                            _cfg.Name, eventName);
                        break;
                }

                _logger?.LogInformation(
                    "Lambda {Name}: wired {EventType} trigger '{Event}'",
                    _cfg.Name, ev.Type, eventName);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex,
                    "Lambda {Name}: failed to wire {EventType} trigger '{Event}'",
                    _cfg.Name, ev.Type, eventName);
            }
        }
    }
}
