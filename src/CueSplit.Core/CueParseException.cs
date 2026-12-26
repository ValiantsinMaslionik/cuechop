namespace CueSplit.Core;

/// <summary>Thrown when a cue sheet is malformed. Carries the 1-based line number.</summary>
public sealed class CueParseException : Exception
{
    public CueParseException(string message, int lineNumber)
        : base($"Line {lineNumber}: {message}")
    {
        LineNumber = lineNumber;
    }

    public int LineNumber { get; }
}
