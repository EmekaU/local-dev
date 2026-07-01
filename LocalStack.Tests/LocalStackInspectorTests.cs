using Localdev.Docker;
using Localdev.LocalStack;

namespace Localdev.LocalStack.Tests;

public class LocalStackInspectorTests
{
    [Fact]
    public void ScopeToProject_KeepsPrefixedAndStripsToLogicalName()
    {
        var prefix = Naming.ResourcePrefix("proj");
        string[] physical =
        [
            "localdev-proj-uploads",
            "localdev-other-uploads",
            "unmanaged-bucket"
        ];

        var scoped = LocalStackInspector.ScopeToProject(physical, prefix, "s3").ToList();

        var only = Assert.Single(scoped);
        Assert.Equal("uploads", only.Name);
        Assert.Equal("s3", only.Type);
        Assert.True(only.Exists);
    }

    [Fact]
    public void ScopeToProject_NoMatches_ReturnsEmpty()
    {
        var prefix = Naming.ResourcePrefix("proj");
        var scoped = LocalStackInspector.ScopeToProject(["localdev-other-x"], prefix, "sqs");
        Assert.Empty(scoped);
    }
}
