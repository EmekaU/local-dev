using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Localdev.Config;

/// <summary>Parses .localdev/config.yaml. Unknown fields are rejected
/// — there is no silent ignoring of mis-typed keys.</summary>
public static class ConfigParser
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .Build();

    /// <summary>Loads and decodes a config from <paramref name="path"/>.</summary>
    public static Config Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Decode(stream);
    }

    /// <summary>Decodes YAML from a stream. Throws <see cref="ConfigException"/>
    /// on malformed input or unknown fields.</summary>
    public static Config Decode(Stream stream)
    {
        using var reader = new StreamReader(stream);
        var yaml = reader.ReadToEnd();

        try
        {
            var cfg = Deserializer.Deserialize<Config>(yaml);
            return cfg ?? throw new ConfigException("decoded config is null");
        }
        catch (YamlException ex)
        {
            throw new ConfigException($"error decoding config file: {ex.Message}", ex);
        }
    }
}

/// <summary>Base exception for user-facing config errors. These are
/// surfaced cleanly to the user without stack traces.</summary>
public class ConfigException : Exception
{
    public ConfigException(string message) : base(message) { }
    public ConfigException(string message, Exception inner) : base(message, inner) { }
}
