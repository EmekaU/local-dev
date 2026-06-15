using Localdev.Plan;
using Moq;

namespace Localdev.Core.Tests.Plan;

public class PlanBuilderTests
{
    private static IService Svc(string name, string[]? deps = null)
    {
        var mock = new Mock<IService>();
        mock.Setup(s => s.Name).Returns(name);
        mock.Setup(s => s.DependsOn).Returns(deps ?? []);
        return mock.Object;
    }

    private static IResource Res(string name, string type, string[]? deps = null)
    {
        var mock = new Mock<IResource>();
        mock.Setup(r => r.Name).Returns(name);
        mock.Setup(r => r.Type).Returns(type);
        mock.Setup(r => r.DependsOn).Returns(deps ?? []);
        return mock.Object;
    }

    [Fact]
    public void BuildUp_Empty_ReturnsEmptyPlan()
    {
        var plan = PlanBuilder.BuildUp([], []);
        Assert.Empty(plan.Layers);
    }

    [Fact]
    public void BuildUp_SingleService_ReturnsOneLayerWithStartStep()
    {
        var api = Svc("api");
        var plan = PlanBuilder.BuildUp([api], []);

        Assert.Single(plan.Layers);
        var step = Assert.Single(plan.Layers[0].Steps);
        var start = Assert.IsType<StartServiceStep>(step);
        Assert.Equal("api", start.Name);
    }

    [Fact]
    public void BuildUp_SingleBucket_ReturnsCreateBucketStep()
    {
        var uploads = Res("uploads", "s3");
        var plan = PlanBuilder.BuildUp([], [uploads]);

        var step = Assert.Single(plan.Layers[0].Steps);
        Assert.IsType<CreateBucketStep>(step);
        Assert.Equal("uploads", step.Name);
    }

    [Fact]
    public void BuildUp_SingleQueue_ReturnsCreateQueueStep()
    {
        var tasks = Res("tasks", "sqs");
        var plan = PlanBuilder.BuildUp([], [tasks]);

        var step = Assert.Single(plan.Layers[0].Steps);
        Assert.IsType<CreateQueueStep>(step);
    }

    [Fact]
    public void BuildUp_SingleTopic_ReturnsCreateTopicStep()
    {
        var events = Res("events", "sns");
        var plan = PlanBuilder.BuildUp([], [events]);

        var step = Assert.Single(plan.Layers[0].Steps);
        Assert.IsType<CreateTopicStep>(step);
    }

    [Fact]
    public void BuildUp_Chain_ProducesCorrectLayerCount()
    {
        var a = Svc("a");
        var b = Svc("b", ["a"]);
        var c = Svc("c", ["b"]);

        var plan = PlanBuilder.BuildUp([c, b, a], []);

        Assert.Equal(3, plan.Layers.Count);
        Assert.Equal("a", plan.Layers[0].Steps[0].Name);
        Assert.Equal("b", plan.Layers[1].Steps[0].Name);
        Assert.Equal("c", plan.Layers[2].Steps[0].Name);
    }

    [Fact]
    public void BuildUp_Independent_SameLayer()
    {
        var x = Svc("x");
        var y = Svc("y");

        var plan = PlanBuilder.BuildUp([x, y], []);
        Assert.Single(plan.Layers);
        Assert.Equal(2, plan.Layers[0].Steps.Count);
    }

    [Fact]
    public void BuildUp_IndependentResources_SameLayerAsIndependentServices()
    {
        var api = Svc("api");
        var bucket = Res("uploads", "s3");

        var plan = PlanBuilder.BuildUp([api], [bucket]);
        Assert.Single(plan.Layers);
        Assert.Equal(2, plan.Layers[0].Steps.Count);
    }

    [Fact]
    public void BuildUp_Diamond_MultipleDependentsOnSameNode()
    {
        var a = Svc("a", ["x"]);
        var b = Svc("b", ["x"]);
        var x = Svc("x");

        var plan = PlanBuilder.BuildUp([a, b, x], []);

        Assert.Equal(2, plan.Layers.Count);
        Assert.Equal("x", plan.Layers[0].Steps[0].Name);
        Assert.Equal(2, plan.Layers[1].Steps.Count);
        Assert.Contains(plan.Layers[1].Steps, s => s.Name == "a");
        Assert.Contains(plan.Layers[1].Steps, s => s.Name == "b");
    }

    [Fact]
    public void BuildUp_Diamond_ServiceAndResourceSharedParent()
    {
        var api = Svc("api", ["db", "uploads"]);
        var db = Svc("db");
        var uploads = Res("uploads", "s3");

        var plan = PlanBuilder.BuildUp([api, db], [uploads]);

        Assert.Equal(2, plan.Layers.Count);

        Assert.Equal(2, plan.Layers[0].Steps.Count);
        Assert.Contains(plan.Layers[0].Steps, s => s.Name == "db");
        Assert.Contains(plan.Layers[0].Steps, s => s.Name == "uploads");

        Assert.Equal("api", plan.Layers[1].Steps[0].Name);
    }

    [Fact]
    public void BuildUp_ResourceDependsOnResource()
    {
        var q = Res("q", "sqs", ["b"]);
        var b = Res("b", "s3");

        var plan = PlanBuilder.BuildUp([], [q, b]);

        Assert.Equal(2, plan.Layers.Count);
        Assert.IsType<CreateBucketStep>(plan.Layers[0].Steps[0]);
        Assert.IsType<CreateQueueStep>(plan.Layers[1].Steps[0]);
    }

    [Fact]
    public void BuildUp_ServiceDependsOnResource()
    {
        var api = Svc("api", ["uploads"]);
        var uploads = Res("uploads", "s3");

        var plan = PlanBuilder.BuildUp([api], [uploads]);

        Assert.Equal(2, plan.Layers.Count);
        Assert.IsType<CreateBucketStep>(plan.Layers[0].Steps[0]);
        Assert.IsType<StartServiceStep>(plan.Layers[1].Steps[0]);
    }

    [Fact]
    public void BuildUp_UnknownDependency_Throws()
    {
        var api = Svc("api", ["ghost"]);
        Assert.Throws<InvalidOperationException>(() =>
            PlanBuilder.BuildUp([api], []));
    }

    [Fact]
    public void BuildUp_UnknownResourceType_Throws()
    {
        var weird = Res("weird", "dynamodb");
        Assert.Throws<InvalidOperationException>(() =>
            PlanBuilder.BuildUp([], [weird]));
    }

    [Fact]
    public void BuildUp_DuplicateName_Throws()
    {
        var a = Svc("dupe");
        var b = Svc("dupe");
        Assert.Throws<InvalidOperationException>(() =>
            PlanBuilder.BuildUp([a, b], []));
    }

    [Fact]
    public void BuildUp_Cycle_Throws()
    {
        var a = Svc("a", ["b"]);
        var b = Svc("b", ["a"]);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            PlanBuilder.BuildUp([a, b], []));
        Assert.Contains("Cycle", ex.Message);
    }

    [Fact]
    public void BuildDown_ReversesServiceOrder()
    {
        var api = Svc("api", ["db"]);
        var db = Svc("db");

        var plan = PlanBuilder.BuildDown([api, db], []);

        Assert.Equal(2, plan.Layers.Count);
        var stopA = Assert.IsType<StopServiceStep>(plan.Layers[0].Steps[0]);
        Assert.Equal("api", stopA.Name);
        var stopB = Assert.IsType<StopServiceStep>(plan.Layers[1].Steps[0]);
        Assert.Equal("db", stopB.Name);
    }

    [Fact]
    public void BuildDown_MapsCreateBucketToDelete()
    {
        var b = Res("uploads", "s3");
        var plan = PlanBuilder.BuildDown([], [b]);

        var step = Assert.Single(plan.Layers[0].Steps);
        var del = Assert.IsType<DeleteResourceStep>(step);
        Assert.Equal("uploads", del.Name);
        Assert.Equal("s3", del.ResourceType);
    }

    [Fact]
    public void BuildDown_MapsCreateQueueToDelete()
    {
        var q = Res("tasks", "sqs");
        var plan = PlanBuilder.BuildDown([], [q]);

        var del = Assert.IsType<DeleteResourceStep>(plan.Layers[0].Steps[0]);
        Assert.Equal("sqs", del.ResourceType);
    }

    [Fact]
    public void BuildDown_MapsCreateTopicToDelete()
    {
        var t = Res("events", "sns");
        var plan = PlanBuilder.BuildDown([], [t]);

        var del = Assert.IsType<DeleteResourceStep>(plan.Layers[0].Steps[0]);
        Assert.Equal("sns", del.ResourceType);
    }

    [Fact]
    public void BuildDown_DeletesResourcesAfterDependentsStop()
    {
        var api = Svc("api", ["db", "uploads"]);
        var db = Svc("db");
        var uploads = Res("uploads", "s3");

        var plan = PlanBuilder.BuildDown([api, db], [uploads]);

        Assert.Equal(2, plan.Layers.Count);
        
        Assert.IsType<StopServiceStep>(plan.Layers[0].Steps[0]);
        Assert.Equal("api", plan.Layers[0].Steps[0].Name);

        Assert.Equal(2, plan.Layers[1].Steps.Count);
        Assert.Contains(plan.Layers[1].Steps, s =>
            s is StopServiceStep && s.Name == "db");
        Assert.Contains(plan.Layers[1].Steps, s =>
            s is DeleteResourceStep { ResourceType: "s3" } && s.Name == "uploads");
    }

    [Fact]
    public void BuildDown_Empty_ReturnsEmptyPlan()
    {
        var plan = PlanBuilder.BuildDown([], []);
        Assert.Empty(plan.Layers);
    }
}
