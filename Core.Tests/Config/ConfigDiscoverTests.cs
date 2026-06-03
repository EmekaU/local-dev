using Localdev.Config;

namespace Localdev.Core.Tests.Config;

public class ConfigDiscoverTests : IDisposable
{
    private readonly List<string> _tempDirs = [];

    private string WriteConfig(string? dir = null)
    {
        dir ??= CreateTempDir();
        var localdevDir = Path.Combine(dir, ".localdev");
        Directory.CreateDirectory(localdevDir);
        var configPath = Path.Combine(localdevDir, "config.yaml");
        File.WriteAllText(configPath, "project: test");
        return configPath;
    }

    private string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "localdev-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _tempDirs.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void Discover_FindsConfigInCurrentDir()
    {
        var dir = CreateTempDir();
        var want = WriteConfig(dir);
        var got = ConfigDiscover.Discover(dir);
        Assert.Equal(Path.GetFullPath(want), Path.GetFullPath(got));
    }

    [Fact]
    public void Discover_FindsConfigInParentDir()
    {
        var root = CreateTempDir();
        var want = WriteConfig(root);
        var nested = Path.Combine(root, "a", "b", "c");
        Directory.CreateDirectory(nested);
        var got = ConfigDiscover.Discover(nested);
        Assert.Equal(Path.GetFullPath(want), Path.GetFullPath(got));
    }

    [Fact]
    public void Discover_NotFound()
    {
        var dir = CreateTempDir();
        var ex = Assert.Throws<ConfigNotFoundException>(() => ConfigDiscover.Discover(dir));
        Assert.Contains("config not found", ex.Message);
    }

    [Fact]
    public void Discover_RelativePath()
    {
        var dir = CreateTempDir();
        WriteConfig(dir);

        var originalCwd = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = dir;
            var got = ConfigDiscover.Discover(".");
            Assert.True(File.Exists(got));
            Assert.Equal("project: test", File.ReadAllText(got).Trim());
        }
        finally
        {
            Environment.CurrentDirectory = originalCwd;
        }
    }

    [Fact]
    public void Discover_ConfigPathIsDirectory()
    {
        var dir = CreateTempDir();
        var configAsDir = Path.Combine(dir, ".localdev", "config.yaml");
        Directory.CreateDirectory(configAsDir);
        var ex = Assert.Throws<ConfigException>(() => ConfigDiscover.Discover(dir));
        Assert.Contains("is a directory", ex.Message);
    }
}
