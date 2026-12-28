using System.Buffers;
using CueSplit.Core.Audio.Pcm;

namespace CueSplit.Core.Audio;

/// <summary>
/// Sample-exact splitter for uncompressed PCM WAV and AIFF/AIFC files.
/// Slices sample bytes directly and writes a fresh canonical file in the same container and codec.
/// </summary>
public sealed class PcmAudioSplitter : IAudioSplitter
{
    private const int BufferSize = 64 * 1024;

    /// <inheritdoc />
    public bool CanHandle(string filePath) => PcmHeaderReader.TryRead(filePath, out _);

    /// <inheritdoc />
    public Task<AudioSourceInfo> ProbeAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string fullPath = Path.GetFullPath(filePath);
        PcmFormat format = PcmHeaderReader.Read(fullPath);

        AudioSourceInfo info = new(
            FilePath: fullPath,
            TotalSamples: format.TotalSamples,
            SampleRate: format.SampleRate,
            Channels: format.Channels,
            BitsPerSample: format.BitsPerSample,
            Codec: format.Codec)
        {
            Tags = format.Tags,
        };

        return Task.FromResult(info);
    }

    /// <inheritdoc />
    public async Task<bool> SplitAsync(
        string sourcePath,
        string outputPath,
        TimeSpan start,
        TimeSpan? end,
        TrackMetadata metadata,
        bool verifyIntegrity = true,
        IProgress<TrackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        if (start < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(start), start, "Start time must not be negative.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        string fullSourcePath = Path.GetFullPath(sourcePath);
        string fullOutputPath = Path.GetFullPath(outputPath);

        if (string.Equals(fullSourcePath, fullOutputPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new AudioSplitException("The output path must be different from the source path; the source file is never modified.");
        }

        PcmFormat format = PcmHeaderReader.Read(fullSourcePath);
        long totalSamples = format.TotalSamples;
        long startSample = ToSampleIndex(start, format.SampleRate);
        long endSample = end is null ? totalSamples : Math.Min(ToSampleIndex(end.Value, format.SampleRate), totalSamples);

        if (startSample >= totalSamples)
        {
            throw new AudioSplitException(
                $"Start time {start} ({startSample} samples) is at or past the end of the audio ({totalSamples} samples).");
        }

        if (endSample < startSample)
        {
            throw new AudioSplitException(
                $"End time {end} ({endSample} samples) is before the start time {start} ({startSample} samples).");
        }

        long byteOffset = format.DataOffset + (startSample * format.BlockAlign);
        long byteCount = (endSample - startSample) * format.BlockAlign;
        byte[] header = PcmFileWriter.BuildHeader(format, byteCount, endSample - startSample, metadata);

        string? outputDirectory = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        string stagedOutputPath = StagedOutput.CreatePath(fullOutputPath);
        try
        {
            using (FileStream source = new(
                fullSourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (FileStream destination = new(
                stagedOutputPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous))
            {
                await destination.WriteAsync(header, cancellationToken).ConfigureAwait(false);

                source.Position = byteOffset;
                progress?.Report(new TrackProgress(TrackProgressStage.Splitting, 0d));

                if (byteCount == 0)
                {
                    progress?.Report(new TrackProgress(TrackProgressStage.Splitting, 1d));
                }
                else
                {
                    byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                    try
                    {
                        long remaining = byteCount;
                        long copied = 0;

                        while (remaining > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            int toRead = (int)Math.Min(buffer.Length, remaining);
                            int read = await source.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                            if (read <= 0)
                            {
                                throw new AudioSplitException("The source file ended before the expected end of audio data.");
                            }

                            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            copied += read;
                            remaining -= read;

                            progress?.Report(new TrackProgress(
                                TrackProgressStage.Splitting,
                                remaining == 0 ? 1d : (double)copied / byteCount));
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }

                if ((byteCount & 1) != 0)
                {
                    // IFF chunks are word-aligned: pad odd-length audio data with a single zero byte.
                    cancellationToken.ThrowIfCancellationRequested();
                    byte[] pad = [0];
                    await destination.WriteAsync(pad, cancellationToken).ConfigureAwait(false);
                }

                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!verifyIntegrity)
            {
                StagedOutput.Commit(stagedOutputPath, fullOutputPath);
                return false;
            }

            progress?.Report(new TrackProgress(TrackProgressStage.Verifying, 0d));
            VerifyIntegrity(fullSourcePath, byteOffset, byteCount, stagedOutputPath, cancellationToken);
            StagedOutput.Commit(stagedOutputPath, fullOutputPath);
            return true;
        }
        catch
        {
            TryDelete(stagedOutputPath);
            throw;
        }
    }

    private static void VerifyIntegrity(
        string sourcePath,
        long sourceOffset,
        long sourceLength,
        string outputPath,
        CancellationToken cancellationToken)
    {
        // The output header is freshly built, so only the payload bytes are compared.
        PcmFormat outputFormat;
        try
        {
            outputFormat = PcmHeaderReader.Read(outputPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AudioSplitException($"Integrity check failed: {ex.Message}", ex);
        }

        try
        {
            PcmPayloadComparer.VerifyMatch(
                sourcePath,
                sourceOffset,
                sourceLength,
                outputPath,
                outputFormat.DataOffset,
                outputFormat.TotalSamples * outputFormat.BlockAlign,
                "Integrity check failed: the written track does not match the source segment.",
                cancellationToken);
        }
        catch (AudioSplitException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AudioSplitException($"Integrity check failed: {ex.Message}", ex);
        }
    }

    private static long ToSampleIndex(TimeSpan time, int sampleRate)
    {
        double value = Math.Round(time.TotalSeconds * sampleRate, MidpointRounding.AwayFromZero);
        if (value >= long.MaxValue)
        {
            return long.MaxValue;
        }

        if (value <= long.MinValue)
        {
            return long.MinValue;
        }

        return (long)value;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of a partial output file.
        }
    }
}
