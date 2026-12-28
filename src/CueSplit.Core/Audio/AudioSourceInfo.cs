namespace CueSplit.Core.Audio;

/// <summary>Describes the audio stream of a source file.</summary>
/// <param name="FilePath">Absolute path to the source file.</param>
/// <param name="TotalSamples">Total sample frames (per channel), not interleaved samples.</param>
/// <param name="SampleRate">Sample rate in Hz.</param>
/// <param name="Channels">Channel count.</param>
/// <param name="BitsPerSample">Bits per sample for PCM (e.g. 16, 24), 0 when not applicable.</param>
/// <param name="Codec">Short codec identifier, e.g. "pcm_s16le", "pcm_f32le", "flac", "mp3".</param>
public sealed record AudioSourceInfo(
    string FilePath,
    long TotalSamples,
    int SampleRate,
    int Channels,
    int BitsPerSample,
    string Codec)
{
    /// <summary>
    /// Tags embedded in the source file, keyed by canonical lower-case name
    /// (<c>title</c>, <c>artist</c>, <c>album</c>, <c>album_artist</c>, <c>genre</c>, <c>date</c>, <c>track</c>).
    /// Empty when the source has no readable tags.
    /// </summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = EmptyTags;

    internal int ApeCompressionLevel { get; init; }

    private static readonly IReadOnlyDictionary<string, string> EmptyTags =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    public TimeSpan Duration =>
        SampleRate > 0 ? TimeSpan.FromSeconds(TotalSamples / (double)SampleRate) : TimeSpan.Zero;
}
