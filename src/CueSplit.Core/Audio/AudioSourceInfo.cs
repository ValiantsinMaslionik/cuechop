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
    public TimeSpan Duration =>
        SampleRate > 0 ? TimeSpan.FromSeconds(TotalSamples / (double)SampleRate) : TimeSpan.Zero;
}
