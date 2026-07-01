using Localdev.Docker;
using Localdev.LocalStack;
using Localdev.Resources;
using Localdev.Services;
using LocaldevConfig = Localdev.Config.Config;

namespace Localdev;

/// <summary>Converts config types into domain Services and Resources.
/// When a new service or resource type is added, only this file changes.
/// The orchestrator, plan, and apply packages work entirely through
/// <see cref="IService"/> and <see cref="IResource"/>.</summary>
public static class Translator
{
    public static IReadOnlyList<IService> Services(
        LocaldevConfig cfg, string projectRoot, IDockerClient docker,
        IFunctionGateway functions,
        Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        var services = new List<IService>();
        foreach (var ecs in cfg.Ecs)
            services.Add(new EcsService(ecs, cfg.Project, projectRoot, docker, logger));
        foreach (var ds in cfg.Datastores)
            services.Add(new DatastoreService(ds, projectRoot, cfg.Project, docker, logger));
        foreach (var lambda in cfg.Lambdas)
            services.Add(new LambdaService(lambda, cfg.Project, projectRoot, docker, functions, logger));
        return services;
    }

    public static IReadOnlyList<IResource> Resources(
        LocaldevConfig cfg,
        IBucketGateway buckets, IQueueGateway queues, ITopicGateway topics)
    {
        var resources = new List<IResource>();
        foreach (var s3 in cfg.Resources.S3)
            resources.Add(new S3BucketResource(s3, cfg.Project, buckets));
        foreach (var sqs in cfg.Resources.SQS)
            resources.Add(new SqsQueueResource(sqs, cfg.Project, queues));
        foreach (var sns in cfg.Resources.SNS)
            resources.Add(new SnsTopicResource(sns, cfg.Project, topics));
        return resources;
    }

    /// <summary>Collects every Service and Resource that contributes env vars.</summary>
    public static IReadOnlyList<IEnvContributor> EnvContributors(
        IEnumerable<IService> services, IEnumerable<IResource> resources)
    {
        var contributors = new List<IEnvContributor>();
        foreach (var svc in services)
            if (svc is IEnvContributor ec) contributors.Add(ec);
        foreach (var res in resources)
            if (res is IEnvContributor ec) contributors.Add(ec);
        return contributors;
    }
}
