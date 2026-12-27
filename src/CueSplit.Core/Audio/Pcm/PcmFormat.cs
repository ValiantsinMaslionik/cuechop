namespace CueSplit.Core.Audio.Pcm;

internal enum PcmContainer
{
    Wav,
    Aiff,
    Aifc,
}

/// <summary>Describes a parsed, uncompressed PCM audio source (WAV, AIFF or AIFC).</summary>
internal sealed class PcmFormat
{
    public required PcmContainer Container { get; init; }

    public required string Codec { get; init; }

    public required int SampleRate { get; init; }

    public required int Channels { get; init; }

    public required int BitsPerSample { get; init; }

    public required int BlockAlign { get; init; }

    public required bool IsFloat { get; init; }

    public required long DataOffset { get; init; }

    public required long DataLength { get; init; }

    /// <summary>Tags found in the source file, keyed by canonical name (see <see cref="AudioTags"/>).</summary>
    public IReadOnlyDictionary<string, string> Tags { get; set; } = AudioTags.CreateDictionary();

    public long TotalSamples => DataLength / BlockAlign;
}
