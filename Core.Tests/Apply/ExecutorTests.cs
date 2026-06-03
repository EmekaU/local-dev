using Localdev.Apply;
using LocalPlan = Localdev.Plan.Plan;
using Localdev.Plan;

namespace Localdev.Core.Tests.Apply;

public class ExecutorTests
{
    [Fact]
    public async Task ExecuteAsync_EmptyPlan_DoesNothing()
    {
        var executor = new Executor([], []);
        await executor.ExecuteAsync(new LocalPlan([]));
    }

    [Fact]
    public async Task ExecuteAsync_SingleService_CallsStartAsync()
    {
        var svc = new TrackedService("api");
        var executor = new Executor([svc], []);
        var plan = PlanBuilder.BuildUp([svc], []);

        await executor.ExecuteAsync(plan);

        Assert.True(svc.StartCalled);
        Assert.False(svc.StopCalled);
    }

    [Fact]
    public async Task ExecuteAsync_StopService_CallsStopAsync()
    {
        var svc = new TrackedService("api");
        var executor = new Executor([svc], []);
        var plan = new LocalPlan([
            new PlanLayer([new StopServiceStep("api")])
        ]);

        await executor.ExecuteAsync(plan);

        Assert.True(svc.StopCalled);
        Assert.False(svc.StartCalled);
    }

    [Fact]
    public async Task ExecuteAsync_MultipleLayers_RunsSequentially()
    {
        // api depends on db — db must finish before api starts
        var order = new List<string>();
        var db = new TrackedService("db", () => order.Add("db"));
        var api = new TrackedService("api", () => order.Add("api"), ["db"]);

        var executor = new Executor([api, db], []);
        var plan = PlanBuilder.BuildUp([api, db], []);

        await executor.ExecuteAsync(plan);

        Assert.Equal(["db", "api"], order);
    }

    [Fact]
    public async Task ExecuteAsync_IndependentServices_RunsInParallel()
    {
        var tcs = new TaskCompletionSource();
        var a = new TrackedService("a", pause: tcs.Task);
        var b = new TrackedService("b", pause: tcs.Task);

        var executor = new Executor([a, b], []);
        var plan = PlanBuilder.BuildUp([a, b], []);

        var execution = executor.ExecuteAsync(plan);

        // Both should have started before either completes
        await Task.Delay(100);
        Assert.True(a.StartCalled);
        Assert.True(b.StartCalled);

        // Release and await completion
        tcs.SetResult();
        await execution;
    }

    [Fact]
    public async Task ExecuteAsync_Resource_CallsCreateAsync()
    {
        var s3 = new TrackedResource("uploads", "s3");
        var executor = new Executor([], [s3]);
        var plan = PlanBuilder.BuildUp([], [s3]);

        await executor.ExecuteAsync(plan);

        Assert.True(s3.CreateCalled);
    }

    [Fact]
    public async Task ExecuteAsync_SqsQueue_CallsCreateAsync()
    {
        var sqs = new TrackedResource("tasks", "sqs");
        var executor = new Executor([], [sqs]);
        var plan = PlanBuilder.BuildUp([], [sqs]);

        await executor.ExecuteAsync(plan);

        Assert.True(sqs.CreateCalled);
    }

    [Fact]
    public async Task ExecuteAsync_SnsTopic_CallsCreateAsync()
    {
        var sns = new TrackedResource("events", "sns");
        var executor = new Executor([], [sns]);
        var plan = PlanBuilder.BuildUp([], [sns]);

        await executor.ExecuteAsync(plan);

        Assert.True(sns.CreateCalled);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownStep_Throws()
    {
        var executor = new Executor([], []);
        var plan = new LocalPlan([
            new PlanLayer([new UnknownStep("x")])
        ]);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(plan));
    }

    // ── test doubles ───────────────────────────────────────────

    private sealed record UnknownStep(string Name) : PlanStep(Name);

    private sealed class TrackedService(
        string name,
        Action? onStart = null,
        string[]? deps = null,
        Task? pause = null)
        : IService
    {
        private readonly string[] _deps = deps ?? [];

        public string Name { get; } = name;
        public IReadOnlyList<string> DependsOn => _deps;
        public bool StartCalled { get; private set; }
        public bool StopCalled { get; private set; }

        public async Task StartAsync(CancellationToken ct)
        {
            StartCalled = true;
            onStart?.Invoke();
            if (pause is not null)
                await pause;
        }

        public Task StopAsync(CancellationToken ct)
        {
            StopCalled = true;
            return Task.CompletedTask;
        }

        public Task<Exception?> HealthcheckAsync(CancellationToken ct) =>
            Task.FromResult<Exception?>(null);
    }

    private sealed class TrackedResource(string name, string type) : IResource
    {
        public string Name { get; } = name;
        public string Type { get; } = type;
        public IReadOnlyList<string> DependsOn => [];
        public bool CreateCalled { get; private set; }

        public Task CreateAsync(CancellationToken ct)
        {
            CreateCalled = true;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
