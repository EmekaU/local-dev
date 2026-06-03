namespace Localdev.Config;

/// <summary>Locates .localdev/config.yaml by walking up from the
/// current directory. Follows the same pattern as git, package.json,
/// and Cargo.toml discovery.</summary>
public static class ConfigDiscover
{
    /// <summary>Walks up from <paramref name="startDir"/> and returns
    /// the absolute path to the first .localdev/config.yaml found.</summary>
    public static string Discover(string startDir)
    {
        var dir = Path.GetFullPath(startDir);

        while (true)
        {
            var path = Path.Combine(dir, ".localdev", "config.yaml");

            if (File.Exists(path))
                return path;

            if (Directory.Exists(path))
                throw new ConfigException($"{path} exists but is a directory");

            var parent = Path.GetDirectoryName(dir);
            if (parent is null || parent == dir)
                break;

            dir = parent;
        }

        throw new ConfigNotFoundException(
            $"config not found: searched from {startDir} upward");
    }
}

public class ConfigNotFoundException(string message) : ConfigException(message);
