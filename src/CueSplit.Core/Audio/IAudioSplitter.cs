namespace CueSplit.Core.Audio;

/// <summary>
/// Splits a source audio file into per-track files while keeping the source container and codec.
/// Implementations must never modify the source file.
/// </summary>
public interface IAudioSplitter
{
    /// <summary>
    /// Returns <see langword="true"/> when this backend can handle the file's content/format.
    /// Inspects the file (by content, not only by extension) and must not throw for unrecognized files.
    /// </summary>
    bool CanHandle(string filePath);

    /// <summary>Reads stream information (duration, sample rate, channels, codec) from the source file.</summary>
    Task<AudioSourceInfo> ProbeAsync(string filePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the range [<paramref name="start"/>, <paramref name="end"/>) of <paramref name="sourcePath"/>
    /// to <paramref name="outputPath"/>, preserving the source container and codec.
    /// A <see langword="null"/> <paramref name="end"/> (or one past the end of the audio) means "to end of file".
    /// <paramref name="progress"/> receives values from 0 to 1 for this track.
    /// </summary>
    Task SplitAsync(
        string sourcePath,
        string outputPath,
        TimeSpan start,
        TimeSpan? end,
        TrackMetadata metadata,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}
