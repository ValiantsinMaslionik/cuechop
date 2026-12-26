namespace CueSplit.Core.Audio;

/// <summary>Thrown when an audio file cannot be probed or split by a splitter backend.</summary>
public sealed class AudioSplitException : Exception
{
    public AudioSplitException(string message)
        : base(message)
    {
    }

    public AudioSplitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
