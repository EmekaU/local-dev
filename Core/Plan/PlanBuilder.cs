namespace Localdev.Plan;

/// <summary>Builds an execution Plan from Services and Resources using
/// Kahn's algorithm for topological sort. Pure logic — no side effects.</summary>
public static class PlanBuilder
{
    /// <summary>Builds an up plan. Components with no dependencies go in
    /// layer 0; dependents go in later layers. Independent steps within
    /// a layer can run in parallel.</summary>
    public static Plan BuildUp(
        IReadOnlyList<IService> services, IReadOnlyList<IResource> resources)
    {
        var nodes = BuildNodes(services, resources);
        var layers = Sort(nodes);
        return layers.Count == 0
            ? new Plan([])
            : new Plan(layers.Select(l => new PlanLayer(l)).ToList());
    }

    /// <summary>Builds a down plan by reversing the up dependency order so
    /// dependents stop before their dependencies. Only services are torn down
    /// here — resources live in LocalStack, which is stopped separately — so
    /// each <see cref="StartServiceStep"/> becomes a <see cref="StopServiceStep"/>
    /// and resource steps are dropped.</summary>
    public static Plan BuildDown(
        IReadOnlyList<IService> services, IReadOnlyList<IResource> resources)
    {
        var up = BuildUp(services, resources);
        var reversed = up.Layers
            .Reverse()
            .Select(layer => new PlanLayer(layer.Steps
                .OfType<StartServiceStep>()
                .Select(PlanStep (s) => new StopServiceStep(s.Name))
                .ToList()))
            .Where(layer => layer.Steps.Count > 0)
            .ToList();
        return new Plan(reversed);
    }

    private sealed record Node(
        string Name, IReadOnlyList<string> DependsOn, IReadOnlyList<PlanStep> Steps);

    private static List<Node> BuildNodes(
        IReadOnlyList<IService> services, IReadOnlyList<IResource> resources)
    {
        var nodes = new List<Node>();
        foreach (var svc in services)
            nodes.Add(new Node(svc.Name, svc.DependsOn,
                [new StartServiceStep(svc.Name)]));
        foreach (var res in resources)
            nodes.Add(new Node(res.Name, res.DependsOn,
                [BuildResourceStep(res)]));
        return nodes;
    }

    private static PlanStep BuildResourceStep(IResource res) => res switch
    {
        { Type: "s3" } => new CreateBucketStep(res.Name, res.Name),
        { Type: "sqs" } => new CreateQueueStep(res.Name, res.Name),
        { Type: "sns" } => new CreateTopicStep(res.Name, res.Name),
        _ => throw new InvalidOperationException($"Unknown resource type: {res.Type}")
    };

    private static List<List<PlanStep>> Sort(List<Node> nodes)
    {
        var graph = new Dictionary<string, Node>();
        foreach (var n in nodes)
        {
            if (!graph.TryAdd(n.Name, n))
                throw new InvalidOperationException($"Duplicate component name: {n.Name}");
        }

        var inDegree = new Dictionary<string, int>();
        var dependents = new Dictionary<string, List<string>>();

        foreach (var (name, node) in graph)
        {
            inDegree.TryAdd(name, 0);
            foreach (var dep in node.DependsOn)
            {
                if (!graph.ContainsKey(dep))
                    throw new InvalidOperationException(
                        $"'{name}' depends on unknown component '{dep}'");

                inDegree[name] = inDegree.GetValueOrDefault(name) + 1;
                if (!dependents.ContainsKey(dep))
                    dependents[dep] = [];
                dependents[dep].Add(name);
            }
        }

        var queue = new Queue<string>();
        foreach (var (name, degree) in inDegree)
            if (degree == 0) queue.Enqueue(name);

        var layers = new List<List<PlanStep>>();
        var processed = 0;

        while (queue.Count > 0)
        {
            var layerSize = queue.Count;
            var layer = new List<PlanStep>(layerSize);

            for (var i = 0; i < layerSize; i++)
            {
                var name = queue.Dequeue();
                processed++;
                layer.AddRange(graph[name].Steps);

                if (!dependents.TryGetValue(name, out var deps))
                    continue;
                foreach (var dep in deps)
                {
                    inDegree[dep]--;
                    if (inDegree[dep] == 0)
                        queue.Enqueue(dep);
                }
            }
            layers.Add(layer);
        }

        if (processed != graph.Count)
        {
            var remaining = graph.Keys
                .Where(n => inDegree.GetValueOrDefault(n) > 0).ToList();
            throw new InvalidOperationException(
                $"Cycle detected among components: {string.Join(", ", remaining)}");
        }

        return layers;
    }
}
