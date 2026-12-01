namespace ZoneCore;

/// <summary>Expected, user-facing failure (bad input, missing rights, hardware refused).</summary>
public sealed class ZoneException : Exception
{
    public ZoneException(string message) : base(message) { }
    public ZoneException(string message, Exception inner) : base(message, inner) { }
}
