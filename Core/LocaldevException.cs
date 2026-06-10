namespace Localdev;

/// <summary>Base exception for user-facing errors. Messages are
/// surfaced cleanly without stack traces by Program.Main.</summary>
public class LocaldevException : Exception
{
    public LocaldevException(string message) : base(message) { }
    public LocaldevException(string message, Exception inner) : base(message, inner) { }
}
