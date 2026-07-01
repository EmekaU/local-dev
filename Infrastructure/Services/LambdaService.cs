using Localdev.Config;
using Localdev.Docker;
using Localdev.LocalStack;
using Microsoft.Extensions.Logging;

namespace Localdev.Services;

/// <summary>A container-based Lambda function. Builds the Docker image, then
/// registers the function and wires up S3/SQS/SNS event triggers through the
/// LocalStack gateway. LocalStack handles container lifecycle for invocations.</summary>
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

    private string DockerignorePath => Path.Combine(_projectRoot, ".localdev", ".dockerignore");

    public async Task StartAsync(CancellationToken ct)
    {
        var imageTag = $"localdev-lambda-{_project}-{_cfg.Name}:latest";
        var dockerfilePath = Path.GetFullPath(Path.Combine(_projectRoot, _cfg.Dockerfile));
        var contextDir = Path.GetDirectoryName(dockerfilePath) ?? ".";

        if (!await _docker.ImageExistsAsync(imageTag, ct))
        {
            _logger?.LogInformation(
                "Building Lambda {Name} from {Dockerfile}...",
                _cfg.Name, Path.GetFileName(dockerfilePath));
            await _docker.BuildImageAsync(
                contextDir, Path.GetFileName(dockerfilePath), imageTag, DockerignorePath, ct);
        }

        _functionArn = await _localStack.RegisterFunctionAsync(
            new LambdaSpec
            {
                Name = _cfg.Name,
                ImageUri = imageTag,
                TimeoutSeconds = _cfg.Timeout,
                MemoryMb = _cfg.Memory,
                Environment = _cfg.Environment
            }, ct);

        await ConfigureEventTriggersAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        if (_functionArn is not null)
            await _localStack.RemoveEventSourcesAsync(_cfg.Name, _functionArn, ct);

        await _localStack.DeleteFunctionAsync(_cfg.Name, ct);
        _functionArn = null;
    }

    public async Task<Exception?> HealthcheckAsync(CancellationToken ct)
    {
        try
        {
            return await _localStack.FunctionExistsAsync(_cfg.Name, ct)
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
            [$"LAMBDA_{_cfg.Name.ToUpperInvariant()}_NAME"] = _cfg.Name,
            [$"LAMBDA_{_cfg.Name.ToUpperInvariant()}_ARN"] =
                _functionArn ?? $"arn:aws:lambda:us-east-1:000000000000:function:{_cfg.Name}",
        };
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
                            _cfg.Name, _functionArn, Naming.Resource(_project, ev.Bucket), ev.S3Events, ct);
                        break;
                    case "sqs":
                        await _localStack.WireSqsTriggerAsync(
                            _cfg.Name, Naming.Resource(_project, ev.Queue), ev.BatchSize, ct);
                        break;
                    case "sns":
                        await _localStack.WireSnsTriggerAsync(
                            _cfg.Name, _functionArn, Naming.Resource(_project, ev.Topic), ct);
                        break;
                    case "api":
                        _logger?.LogInformation(
                            "Lambda {Name}: API event '{Event}' — " +
                            "invoke directly via HTTP POST to the Lambda RIE",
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
