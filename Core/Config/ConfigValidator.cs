using System.Text.RegularExpressions;

namespace Localdev.Config;

/// <summary>Validates a parsed <see cref="Config"/> and returns every
/// problem found. An empty list means the config is valid.</summary>
public static partial class ConfigValidator
{
    private static readonly Regex NameRegex = GetNameRegex();

    // Must stay in step with DatastoreService.EngineMap (Infrastructure) —
    // every type listed here has a concrete engine mapping there.
    private static readonly HashSet<string> SupportedDatastoreTypes =
    [
        "aurora-mysql", "aurora-postgres", "rds-mysql", "rds-postgres", "rds-mariadb",
        "documentdb", "elasticache-redis", "elasticache-memcached", "keyspaces"
    ];

    private static readonly HashSet<string> SupportedLambdaEventTypes =
        ["api", "s3", "sqs", "sns"];

    public static List<string> Validate(Config? cfg)
    {
        var errors = new List<string>();
        if (cfg is null)
        {
            errors.Add("config is null");
            return errors;
        }

        var names = CollectNames(cfg);
        ValidateProject(cfg.Project, errors);
        ValidateUniqueNames(names, errors);
        ValidateEcs(cfg.Ecs, names, errors);
        ValidateLambdas(cfg.Lambdas, names, cfg.Resources, errors);
        ValidateDatastores(cfg.Datastores, errors);
        ValidateResources(cfg.Resources, errors);
        return errors;
    }

    private record NameOccurrence(string Name, string Section);

    private static List<NameOccurrence> CollectNames(Config cfg)
    {
        var names = cfg.Ecs.Select(c => new NameOccurrence(c.Name, "ecs")).ToList();
        names.AddRange(cfg.Lambdas.Select(l => new NameOccurrence(l.Name, "lambdas")));
        names.AddRange(cfg.Datastores.Select(d => new NameOccurrence(d.Name, "datastores")));
        names.AddRange(cfg.Resources.S3.Select(b => new NameOccurrence(b.Name, "resources.s3")));
        names.AddRange(cfg.Resources.SQS.Select(q => new NameOccurrence(q.Name, "resources.sqs")));
        names.AddRange(cfg.Resources.SNS.Select(t => new NameOccurrence(t.Name, "resources.sns")));
        return names;
    }

    private static void ValidateProject(string project, List<string> errors)
    {
        if (string.IsNullOrEmpty(project))
            errors.Add("project name is required");
        else if (!NameRegex.IsMatch(project))
            errors.Add($"invalid project name \"{project}\": must match {NameRegex}");
    }

    private static void ValidateUniqueNames(List<NameOccurrence> names, List<string> errors)
    {
        var seen = new Dictionary<string, string>();
        foreach (var n in names)
        {
            if (seen.TryGetValue(n.Name, out var first))
                errors.Add($"duplicate name \"{n.Name}\" (in {first} and {n.Section})");
            else
                seen[n.Name] = n.Section;
        }
    }

    private static void ValidateEcs(
        List<EcsComponent> components, List<NameOccurrence> names, List<string> errors)
    {
        foreach (var c in components)
        {
            if (!NameRegex.IsMatch(c.Name))
                errors.Add($"invalid ecs component name \"{c.Name}\": must match {NameRegex}");
            if (string.IsNullOrWhiteSpace(c.Dockerfile))
                errors.Add($"ecs component \"{c.Name}\": dockerfile is required");
            if (c.Port is < 0 or > 65535)
                errors.Add($"ecs component \"{c.Name}\": invalid port {c.Port} (must be 1-65535, or 0 to omit)");

            ValidateEnv($"ecs component \"{c.Name}\"", c.Env, errors);
            ValidateDependsOn($"ecs component \"{c.Name}\"", c.DependsOn, names, errors);
        }

        // Host ports are pinned to container ports, so two components sharing a
        // port would race for the same localhost binding.
        var portClashes = components
            .Where(c => c.Port > 0)
            .GroupBy(c => c.Port)
            .Where(g => g.Count() > 1);
        foreach (var clash in portClashes)
            errors.Add(
                $"port {clash.Key} is declared by multiple ecs components " +
                $"({string.Join(", ", clash.Select(c => c.Name))}); ports are " +
                "published on localhost as-is, so each must be unique");
    }

    private static void ValidateEnv(string context, Dictionary<string, string> env, List<string> errors)
    {
        foreach (var kv in env)
        {
            var key = kv.Key.Trim();
            if (key.Length == 0)
                errors.Add($"{context}: empty environment variable key");
            else if (key.Contains(' ') || key.Contains('\t') || key.Contains('\n') || key.Contains('='))
                errors.Add($"{context}: invalid environment variable key \"{kv.Key}\"");
        }
    }

    private static void ValidateDependsOn(
        string context, List<string> deps, List<NameOccurrence> names, List<string> errors)
    {
        var known = new HashSet<string>(names.Select(n => n.Name));
        errors.AddRange(
            from dep in deps where !known.Contains(dep)
            select $"{context}: depends_on references unknown name \"{dep}\"");
    }

    private static void ValidateLambdas(
        List<LambdaFunction> lambdas, List<NameOccurrence> names,
        Resources resources, List<string> errors)
    {
        foreach (var lambda in lambdas)
        {
            if (!NameRegex.IsMatch(lambda.Name))
                errors.Add($"invalid lambda name \"{lambda.Name}\": must match {NameRegex}");
            if (string.IsNullOrWhiteSpace(lambda.Dockerfile))
                errors.Add($"lambda \"{lambda.Name}\": dockerfile is required");
            if (string.IsNullOrWhiteSpace(lambda.Handler))
                errors.Add($"lambda \"{lambda.Name}\": handler is required");

            ValidateEnv($"lambda \"{lambda.Name}\"", lambda.Environment, errors);
            ValidateDependsOn($"lambda \"{lambda.Name}\"", lambda.DependsOn, names, errors);
            ValidateLambdaEvents(lambda.Name, lambda.Events, resources, errors);
        }
    }

    private static void  ValidateLambdaEvents(
        string lambdaName, Dictionary<string, LambdaEvent> events,
        Resources resources, List<string> errors)
    {
        foreach (var (eventName, ev) in events)
        {
            var ctx = $"lambda \"{lambdaName}\" event \"{eventName}\"";
            if (!SupportedLambdaEventTypes.Contains(ev.Type))
            {
                errors.Add($"{ctx}: unsupported event type \"{ev.Type}\"");
                continue;
            }

            switch (ev.Type)
            {
                case "api":
                    if (!string.IsNullOrEmpty(ev.Path) && !ev.Path.StartsWith('/'))
                        errors.Add($"{ctx}: path \"{ev.Path}\" must start with /");
                    if (string.IsNullOrEmpty(ev.Method))
                        errors.Add($"{ctx}: method is required");
                    break;
                case "s3":
                    if (!BucketDeclared(ev.Bucket, resources.S3))
                        errors.Add($"{ctx}: bucket \"{ev.Bucket}\" not declared in resources.s3");
                    if (ev.S3Events.Count == 0)
                        errors.Add($"{ctx}: s3_events list is required");
                    break;
                case "sqs":
                    if (!QueueDeclared(ev.Queue, resources.SQS))
                        errors.Add($"{ctx}: queue \"{ev.Queue}\" not declared in resources.sqs");
                    if (ev.BatchSize < 0)
                        errors.Add($"{ctx}: batch_size cannot be negative");
                    break;
                case "sns":
                    if (!TopicDeclared(ev.Topic, resources.SNS))
                        errors.Add($"{ctx}: topic \"{ev.Topic}\" not declared in resources.sns");
                    break;
            }
        }
    }

    private static bool BucketDeclared(string name, List<S3Bucket> buckets) =>
        buckets.Any(b => b.Name == name);

    private static bool QueueDeclared(string name, List<SQSQueue> queues) =>
        queues.Any(q => q.Name == name);

    private static bool TopicDeclared(string name, List<SNSTopic> topics) =>
        topics.Any(t => t.Name == name);

    private static void ValidateResources(Resources resources, List<string> errors)
    {
        foreach (var name in resources.S3.Select(b => b.Name))
            if (!NameRegex.IsMatch(name))
                errors.Add($"invalid s3 bucket name \"{name}\": must match {NameRegex}");
        foreach (var name in resources.SQS.Select(q => q.Name))
            if (!NameRegex.IsMatch(name))
                errors.Add($"invalid sqs queue name \"{name}\": must match {NameRegex}");
        foreach (var name in resources.SNS.Select(t => t.Name))
            if (!NameRegex.IsMatch(name))
                errors.Add($"invalid sns topic name \"{name}\": must match {NameRegex}");
    }

    private static void ValidateDatastores(List<Datastore> datastores, List<string> errors)
    {
        foreach (var d in datastores)
        {
            if (!NameRegex.IsMatch(d.Name))
                errors.Add($"invalid datastore name \"{d.Name}\": must match {NameRegex}");
            if (!SupportedDatastoreTypes.Contains(d.Type))
                errors.Add($"datastore \"{d.Name}\": unsupported type \"{d.Type}\"");
            if (string.IsNullOrWhiteSpace(d.Version))
                errors.Add($"datastore \"{d.Name}\": version is required");
        }
    }

    [GeneratedRegex(@"^[a-z](?:[a-z0-9-]{0,16}[a-z0-9])?$", RegexOptions.Compiled)]
    private static partial Regex GetNameRegex();
}
