namespace Localdev.LocalStack;

/// <summary>LocalStack uses a fixed account and region, so resource ARNs are
/// deterministic. Centralised here so every service module builds them the same
/// way.</summary>
internal static class Arn
{
    public const string Account = "000000000000";
    public const string Region = "us-east-1";

    public static string Topic(string name) => $"arn:aws:sns:{Region}:{Account}:{name}";
    public static string Queue(string name) => $"arn:aws:sqs:{Region}:{Account}:{name}";
    public static string Bucket(string name) => $"arn:aws:s3:::{name}";
    public static string Function(string name) => $"arn:aws:lambda:{Region}:{Account}:function:{name}";
}
