using Localdev.Translate.Resources;
using Localdev.Translate.Services;
using LocaldevConfig = Localdev.Config.Config;

namespace Localdev.Translate;

/// <summary>Converts config types into domain Services and Resources.
/// When a new service or resource type is added, only this file changes.
/// The orchestrator, plan, and apply packages work entirely through
/// <see cref="IService"/> and <see cref="IResource"/>.</summary>
public static class Translator
{
    public static IReadOnlyList<IService> Services(
        LocaldevConfig cfg, Localdev.Docker.IDockerClient docker)
    {
        var services = new List<IService>();
        foreach (var ecs in cfg.Ecs)
            services.Add(new EcsService(ecs, docker));
        foreach (var ds in cfg.Datastores)
            services.Add(new DatastoreService(ds, docker));
        return services;
    }

    public static IReadOnlyList<IResource> Resources(
        LocaldevConfig cfg, AwsClients aws)
    {
        var resources = new List<IResource>();
        foreach (var s3 in cfg.Resources.S3)
            resources.Add(new S3BucketResource(s3));
        foreach (var sqs in cfg.Resources.SQS)
            resources.Add(new SqsQueueResource(sqs));
        foreach (var sns in cfg.Resources.SNS)
            resources.Add(new SnsTopicResource(sns));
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
