using Localdev.Plan;

namespace Localdev.Core.Tests.Plan;

public class PlanBuilderTests
{
    [Fact]
    public void BuildUp_Empty_ReturnsEmptyPlan()
    {
        var plan = PlanBuilder.BuildUp([], []);
        Assert.Empty(plan.Layers);
    }

    [Fact]
    public void BuildUp_SingleService_ReturnsOneLayer()
    {
        var svc = new StubService("api");
        var plan = PlanBuilder.BuildUp([svc], []);

        Assert.Single(plan.Layers);
        var layer = plan.Layers[0];
        Assert.Single(layer.Steps);
        Assert.IsType<StartServiceStep>(layer.Steps[0]);
        Assert.Equal("api", layer.Steps[0].Name);
    }

    [Fact]
    public void BuildUp_Dependency_OrdersCorrectly()
    {
        // api depends on db → db must be in an earlier layer
        var api = new StubService("api", ["db"]);
        var db = new StubService("db");

        var plan = PlanBuilder.BuildUp([api, db], []);

        Assert.Equal(2, plan.Layers.Count);
        // layer 0: db (no deps)
        Assert.Equal("db", plan.Layers[0].Steps[0].Name);
        // layer 1: api (depends on db)
        Assert.Equal("api", plan.Layers[1].Steps[0].Name);
    }

    [Fact]
    public void BuildUp_IndependentServices_SameLayer()
    {
        var a = new StubService("a");
        var b = new StubService("b");

        var plan = PlanBuilder.BuildUp([a, b], []);

        Assert.Single(plan.Layers);
        Assert.Equal(2, plan.Layers[0].Steps.Count);
    }

    [Fact]
    public void BuildUp_Chain_ProducesCorrectLayerCount()
    {
        // c → b → a
        var a = new StubService("a");
        var b = new StubService("b", ["a"]);
        var c = new StubService("c", ["b"]);

        var plan = PlanBuilder.BuildUp([c, b, a], []);

        Assert.Equal(3, plan.Layers.Count);
        Assert.Equal("a", plan.Layers[0].Steps[0].Name);
        Assert.Equal("b", plan.Layers[1].Steps[0].Name);
        Assert.Equal("c", plan.Layers[2].Steps[0].Name);
    }

    [Fact]
    public void BuildUp_Diamond_FlattensCommonDeps()
    {
        // a and b both depend on db; db goes in layer 0, a and b together in layer 1
        var a = new StubService("a", ["db"]);
        var b = new StubService("b", ["db"]);
        var db = new StubService("db");

        var plan = PlanBuilder.BuildUp([a, b, db], []);

        Assert.Equal(2, plan.Layers.Count);
        Assert.Equal("db", plan.Layers[0].Steps[0].Name);
        Assert.Equal(2, plan.Layers[1].Steps.Count);
    }

    [Fact]
    public void BuildUp_UnknownDependency_Throws()
    {
        var api = new StubService("api", ["ghost"]);
        Assert.Throws<InvalidOperationException>(() =>
            PlanBuilder.BuildUp([api], []));
    }

    [Fact]
    public void BuildUp_DuplicateName_Throws()
    {
        var a = new StubService("api");
        var b = new StubService("api");
        Assert.Throws<InvalidOperationException>(() =>
            PlanBuilder.BuildUp([a, b], []));
    }

    [Fact]
    public void BuildUp_Cycle_Throws()
    {
        var a = new StubService("a", ["b"]);
        var b = new StubService("b", ["a"]);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            PlanBuilder.BuildUp([a, b], []));
        Assert.Contains("Cycle", ex.Message);
    }

    [Fact]
    public void BuildUp_Resource_CreatesCorrectStep()
    {
        var s3 = new StubResource("uploads", "s3");
        var plan = PlanBuilder.BuildUp([], [s3]);

        Assert.Single(plan.Layers);
        var step = plan.Layers[0].Steps[0];
        Assert.IsType<CreateBucketStep>(step);
        Assert.Equal("uploads", step.Name);
    }

    [Fact]
    public void BuildUp_ResourceWithDeps_OrdersCorrectly()
    {
        // ECS service depends on an S3 bucket — the bucket goes first
        var api = new StubService("api", ["uploads"]);
        var s3 = new StubResource("uploads", "s3");

        var plan = PlanBuilder.BuildUp([api], [s3]);

        Assert.Equal(2, plan.Layers.Count);
        Assert.IsType<CreateBucketStep>(plan.Layers[0].Steps[0]);
        Assert.IsType<StartServiceStep>(plan.Layers[1].Steps[0]);
    }

    [Fact]
    public void BuildDown_ReversesOrder()
    {
        var api = new StubService("api", ["db"]);
        var db = new StubService("db");

        var plan = PlanBuilder.BuildDown([api, db], []);

        Assert.Equal(2, plan.Layers.Count);
        // layer 0: api stopped first — and it must be a STOP step, not start
        Assert.Equal("api", plan.Layers[0].Steps[0].Name);
        Assert.IsType<StopServiceStep>(plan.Layers[0].Steps[0]);
        // layer 1: db
        Assert.Equal("db", plan.Layers[1].Steps[0].Name);
        Assert.IsType<StopServiceStep>(plan.Layers[1].Steps[0]);
    }

    [Fact]
    public void BuildDown_DropsResourceSteps()
    {
        var api = new StubService("api", ["db", "uploads"]);
        var db = new StubService("db");
        var s3 = new StubResource("uploads", "s3");

        var plan = PlanBuilder.BuildDown([api, db], [s3]);

        // Only service stop-steps survive; resources are torn down with LocalStack.
        var steps = plan.Layers.SelectMany(l => l.Steps).ToList();
        Assert.All(steps, s => Assert.IsType<StopServiceStep>(s));
        Assert.Equal(["api", "db"], steps.Select(s => s.Name));
    }

    [Fact]
    public void BuildUp_ServiceAndResourceMixed_DependencyHonored()
    {
        var api = new StubService("api", ["db", "uploads"]);
        var db = new StubService("db");
        var s3 = new StubResource("uploads", "s3");

        var plan = PlanBuilder.BuildUp([api, db], [s3]);

        Assert.Equal(2, plan.Layers.Count);
        // layer 0: db + s3 (both have no deps)
        Assert.Equal(2, plan.Layers[0].Steps.Count);
        // layer 1: api
        Assert.Equal("api", plan.Layers[1].Steps[0].Name);
    }

    // ── test doubles ───────────────────────────────────────────

    private sealed class StubService : IService
    {
        private readonly string[] _deps;

        public StubService(string name, string[]? deps = null)
        {
            Name = name;
            _deps = deps ?? [];
        }

        public string Name { get; }
        public IReadOnlyList<string> DependsOn => _deps;

        public Task StartAsync(CancellationToken ct) =>
            Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) =>
            Task.CompletedTask;

        public Task<Exception?> HealthcheckAsync(CancellationToken ct) =>
            Task.FromResult<Exception?>(null);
    }

    private sealed class StubResource : IResource
    {
        public StubResource(string name, string type)
        {
            Name = name;
            Type = type;
        }

        public string Name { get; }
        public string Type { get; }
        public IReadOnlyList<string> DependsOn => [];

        public Task CreateAsync(CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeleteAsync(CancellationToken ct) =>
            Task.CompletedTask;
    }
}
