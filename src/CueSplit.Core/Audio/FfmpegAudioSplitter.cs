using System.Globalization;
using System.Text.Json;
using CueSplit.Core.Audio.Ffmpeg;
using CueSplit.Core.Audio.Pcm;

namespace CueSplit.Core.Audio;

/// <summary>
/// Splits audio with a user-installed ffmpeg/ffprobe pair while keeping the source codec.
/// Lossless codecs are re-encoded to the same codec so cuts are sample-accurate; frame-oriented
/// compressed codecs are stream-copied. The source file is never modified.
/// </summary>
public sealed class FfmpegAudioSplitter : IAudioSplitter
{
    // Lossless codecs re-encoded to themselves (they have no fixed frame size for stream copy).
    private static readonly HashSet<string> ReencodeCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "flac",
        "alac",
        "wavpack",
        "tta",
    };

    // Compressed/frame formats split by stream copy (-c:a copy).
    private static readonly HashSet<string> CopyCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp3",
        "mp2",
        "mp1",
        "aac",
        "ac3",
        "eac3",
        "opus",
        "vorbis",
        "wmav1",
        "wmav2",
        "wmav3",
        "wmalossless",
        "wmapro",
        "wmavoice",
        "ape",
        "mpc",
        "dts",
        "truehd",
        "mlp",
        "tak",
        "als",
        "shorten",
    };

    private static readonly string[] ProbeArguments =
    [
        "-v", "error",
        "-select_streams", "a:0",
        "-show_entries",
        "stream=codec_name,sample_rate,channels,bits_per_sample,bits_per_raw_sample,duration_ts,duration,time_base:format=duration:format_tags:stream_tags",
        "-of", "json",
    ];

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly FfmpegTools _tools;
    private readonly IProcessRunner _runner;

    /// <summary>Creates a splitter that launches the real ffmpeg/ffprobe processes.</summary>
    public FfmpegAudioSplitter(FfmpegTools tools)
        : this(tools, new SystemProcessRunner())
    {
    }

    /// <summary>Creates a splitter with a custom process runner (used by tests).</summary>
    public FfmpegAudioSplitter(FfmpegTools tools, IProcessRunner processRunner)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(processRunner);
        _tools = tools;
        _runner = processRunner;
    }

    /// <summary>This backend is the catch-all: it handles any file that exists.</summary>
    public bool CanHandle(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        try
        {
            return File.Exists(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async Task<AudioSourceInfo> ProbeAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new AudioSplitException($"Audio file not found: '{fullPath}'.");
        }

        var arguments = new List<string>(ProbeArguments.Length + 1);
        arguments.AddRange(ProbeArguments);
        arguments.Add(fullPath);

        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(_tools.FfprobePath, arguments, onStandardOutputLine: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AudioSplitException($"Failed to run ffprobe '{_tools.FfprobePath}': {ex.Message}", ex);
        }

        if (result.ExitCode != 0)
        {
            throw new AudioSplitException(
                $"ffprobe failed to read '{fullPath}' (exit code {result.ExitCode}){FormatStderrSuffix(result.StandardError)}");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(result.StandardOutput ?? string.Empty);
        }
        catch (JsonException ex)
        {
            throw new AudioSplitException($"ffprobe returned invalid JSON for '{fullPath}'.", ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("streams", out JsonElement streams)
                || streams.ValueKind != JsonValueKind.Array
                || streams.GetArrayLength() == 0
                || streams[0].ValueKind != JsonValueKind.Object)
            {
                throw new AudioSplitException($"No audio stream found in '{fullPath}'.");
            }

            JsonElement stream = streams[0];
            string? codec = GetString(stream, "codec_name");
            if (string.IsNullOrWhiteSpace(codec))
            {
                throw new AudioSplitException($"No audio stream found in '{fullPath}'.");
            }

            int sampleRate = GetInt(stream, "sample_rate") ?? 0;
            int channels = GetInt(stream, "channels") ?? 0;
            int bitsPerSample = GetPositiveInt(stream, "bits_per_raw_sample")
                ?? GetPositiveInt(stream, "bits_per_sample")
                ?? 0;
            double durationSeconds = GetDurationSeconds(root, stream);

            long totalSamples = 0;
            double sampleCount = durationSeconds * sampleRate;
            if (sampleRate > 0 && durationSeconds > 0 && double.IsFinite(sampleCount) && sampleCount > 0)
            {
                totalSamples = sampleCount >= (double)long.MaxValue
                    ? long.MaxValue
                    : (long)Math.Round(sampleCount);
            }

            return new AudioSourceInfo(
                fullPath,
                totalSamples,
                sampleRate,
                channels,
                bitsPerSample,
                codec.Trim())
            {
                Tags = ReadTags(root, stream),
            };
        }
    }

    private static Dictionary<string, string> ReadTags(JsonElement root, JsonElement stream)
    {
        Dictionary<string, string> formatTags = AudioTags.CreateDictionary();
        if (root.TryGetProperty("format", out JsonElement format)
            && format.ValueKind == JsonValueKind.Object
            && format.TryGetProperty("tags", out JsonElement formatTagElement)
            && formatTagElement.ValueKind == JsonValueKind.Object)
        {
            CollectTags(formatTagElement, formatTags);
        }

        if (stream.TryGetProperty("tags", out JsonElement streamTagElement)
            && streamTagElement.ValueKind == JsonValueKind.Object)
        {
            CollectTags(streamTagElement, formatTags);
        }

        return formatTags;
    }

    private static void CollectTags(JsonElement tagElement, Dictionary<string, string> tags)
    {
        foreach (JsonProperty property in tagElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String)
            {
                AudioTags.AddIfMissing(tags, property.Name, property.Value.GetString());
            }
        }
    }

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
        ArgumentNullException.ThrowIfNull(metadata);

        if (start < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(start), start, "Track start time cannot be negative.");
        }

        if (end.HasValue && end.Value <= start)
        {
            throw new AudioSplitException(
                $"Track end ({end.Value}) must be after track start ({start}) for '{sourcePath}'; zero-length tracks cannot be split.");
        }

        string sourceFullPath = Path.GetFullPath(sourcePath);
        string outputFullPath = Path.GetFullPath(outputPath);
        if (string.Equals(sourceFullPath, outputFullPath, PathComparison))
        {
            throw new AudioSplitException($"Output path '{outputFullPath}' must differ from the source path.");
        }

        // Probing first both validates the source and tells us which codec strategy to use.
        AudioSourceInfo source = await ProbeAsync(sourceFullPath, cancellationToken).ConfigureAwait(false);
        string encoder = ResolveEncoder(source.Codec, sourceFullPath);

        List<string> arguments = BuildArguments(sourceFullPath, outputFullPath, start, end, metadata, encoder);

        double? totalSeconds = end.HasValue ? (end.Value - start).TotalSeconds : null;
        double lastReported = double.NaN;

        void Report(double value)
        {
            if (double.IsNaN(value))
            {
                return;
            }

            double clamped = Math.Clamp(value, 0.0, 1.0);
            if (!double.IsNaN(lastReported) && Math.Abs(clamped - lastReported) < 1e-9)
            {
                return;
            }

            lastReported = clamped;
            progress?.Report(new TrackProgress(TrackProgressStage.Splitting, clamped));
        }

        void OnOutputLine(string line)
        {
            string trimmed = line.Trim();
            int separator = trimmed.IndexOf('=');
            if (separator <= 0)
            {
                return;
            }

            string key = trimmed[..separator];
            string value = trimmed[(separator + 1)..].Trim();

            if (key.Equals("progress", StringComparison.Ordinal))
            {
                if (value.Equals("end", StringComparison.OrdinalIgnoreCase))
                {
                    Report(1.0);
                }

                return;
            }

            if (totalSeconds is null || totalSeconds.Value <= 0)
            {
                // Splitting to EOF: the total length is unknown, so progress is only reported on completion.
                return;
            }

            double? elapsedSeconds = key switch
            {
                "out_time_us" => TryParseMicroseconds(value),
                "out_time_ms" => TryParseMicroseconds(value),
                "out_time" => TryParseOutTime(value),
                _ => null,
            };

            if (elapsedSeconds.HasValue)
            {
                Report(elapsedSeconds.Value / totalSeconds.Value);
            }
        }

        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(_tools.FfmpegPath, arguments, OnOutputLine, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryDeletePartialOutput(outputFullPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeletePartialOutput(outputFullPath);
            throw new AudioSplitException($"Failed to run ffmpeg '{_tools.FfmpegPath}': {ex.Message}", ex);
        }

        if (result.ExitCode != 0)
        {
            TryDeletePartialOutput(outputFullPath);
            throw new AudioSplitException(
                $"ffmpeg failed to split '{sourceFullPath}' (exit code {result.ExitCode}){FormatStderrSuffix(result.StandardError)}");
        }

        Report(1.0);

        // Stream-copied frame formats cannot be verified sample-exactly; lossless re-encodes can.
        if (!verifyIntegrity || string.Equals(encoder, "copy", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            progress?.Report(new TrackProgress(TrackProgressStage.Verifying, 0d));
            await VerifyIntegrityAsync(sourceFullPath, start, end, outputFullPath, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            TryDeletePartialOutput(outputFullPath);
            throw;
        }
    }

    /// <summary>
    /// Verifies that <paramref name="outputPath"/> decodes to exactly the same samples as the segment
    /// [<paramref name="start"/>, <paramref name="end"/>) of <paramref name="sourcePath"/>. Both sides are
    /// decoded to canonical PCM WAV temp files with ffmpeg and compared payload byte for payload byte.
    /// Throws <see cref="AudioSplitException"/> when the decoded audio differs or a decode step fails.
    /// </summary>
    internal async Task VerifyIntegrityAsync(
        string sourcePath,
        TimeSpan start,
        TimeSpan? end,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        string outputDecodedPath = CreateTempWavPath();
        string sourceDecodedPath = CreateTempWavPath();
        try
        {
            await DecodeForVerificationAsync(outputPath, startSeconds: null, durationSeconds: null, outputDecodedPath, cancellationToken)
                .ConfigureAwait(false);
            await DecodeForVerificationAsync(
                    sourcePath,
                    FormatSeconds(start),
                    end.HasValue ? FormatSeconds(end.Value - start) : null,
                    sourceDecodedPath,
                    cancellationToken)
                .ConfigureAwait(false);

            PcmFormat outputFormat = ReadDecodedPcm(outputDecodedPath);
            PcmFormat sourceFormat = ReadDecodedPcm(sourceDecodedPath);

            if (outputFormat.SampleRate != sourceFormat.SampleRate || outputFormat.Channels != sourceFormat.Channels)
            {
                throw new AudioSplitException("Integrity check failed: decoded track does not match the source segment.");
            }

            PcmPayloadComparer.VerifyMatch(
                outputDecodedPath,
                outputFormat.DataOffset,
                outputFormat.TotalSamples * outputFormat.BlockAlign,
                sourceDecodedPath,
                sourceFormat.DataOffset,
                sourceFormat.TotalSamples * sourceFormat.BlockAlign,
                "Integrity check failed: decoded track does not match the source segment.",
                cancellationToken);
        }
        finally
        {
            TryDeleteTempFile(outputDecodedPath);
            TryDeleteTempFile(sourceDecodedPath);
        }
    }

    private async Task DecodeForVerificationAsync(
        string inputPath,
        string? startSeconds,
        string? durationSeconds,
        string wavPath,
        CancellationToken cancellationToken)
    {
        var arguments = new List<string>
        {
            "-nostdin",
            "-hide_banner",
            "-loglevel", "error",
            "-y",
        };

        if (startSeconds is not null)
        {
            arguments.Add("-ss");
            arguments.Add(startSeconds);
        }

        if (durationSeconds is not null)
        {
            arguments.Add("-t");
            arguments.Add(durationSeconds);
        }

        arguments.Add("-i");
        arguments.Add(inputPath);
        arguments.Add("-map");
        arguments.Add("0:a:0");
        arguments.Add("-c:a");
        arguments.Add("pcm_s16le");
        arguments.Add("-f");
        arguments.Add("wav");
        arguments.Add(wavPath);

        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(_tools.FfmpegPath, arguments, onStandardOutputLine: null, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AudioSplitException($"Integrity check failed: {ex.Message}", ex);
        }

        if (result.ExitCode != 0)
        {
            throw new AudioSplitException(
                $"Integrity check failed: ffmpeg could not decode '{inputPath}' (exit code {result.ExitCode}){FormatStderrSuffix(result.StandardError)}");
        }
    }

    private static PcmFormat ReadDecodedPcm(string path)
    {
        try
        {
            return PcmHeaderReader.Read(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AudioSplitException($"Integrity check failed: {ex.Message}", ex);
        }
    }

    private static string CreateTempWavPath() =>
        Path.Combine(Path.GetTempPath(), $"cuesplit-verify-{Guid.NewGuid():N}.wav");

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Best-effort cleanup of a verification temp file.
        }
    }

    private static string ResolveEncoder(string codec, string sourcePath)
    {
        if (ReencodeCodecs.Contains(codec))
        {
            return codec.Trim().ToLowerInvariant();
        }

        if (CopyCodecs.Contains(codec))
        {
            return "copy";
        }

        throw new AudioSplitException($"Unsupported audio codec '{codec}' in '{sourcePath}'.");
    }

    private static List<string> BuildArguments(
        string sourcePath,
        string outputPath,
        TimeSpan start,
        TimeSpan? end,
        TrackMetadata metadata,
        string encoder)
    {
        var arguments = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-nostdin",
            "-y",
            "-ss", FormatSeconds(start),
            "-i", sourcePath,
        };

        if (end.HasValue)
        {
            arguments.Add("-t");
            arguments.Add(FormatSeconds(end.Value - start));
        }

        arguments.Add("-map");
        arguments.Add("0:a:0");
        arguments.Add("-c:a");
        arguments.Add(encoder);

        AddMetadata(arguments, "title", metadata.Title);
        AddMetadata(arguments, "artist", metadata.Performer);
        AddMetadata(arguments, "album", metadata.Album);
        AddMetadata(arguments, "album_artist", metadata.AlbumPerformer);
        AddMetadata(arguments, "track", AudioTags.FormatTrackNumber(metadata));
        AddMetadata(arguments, "date", metadata.Date);
        AddMetadata(arguments, "genre", metadata.Genre);

        arguments.Add("-progress");
        arguments.Add("pipe:1");
        arguments.Add("-nostats");
        arguments.Add(outputPath);
        return arguments;
    }

    private static void AddMetadata(List<string> arguments, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        arguments.Add("-metadata");
        arguments.Add($"{key}={value}");
    }

    private static string FormatSeconds(TimeSpan value) =>
        value.TotalSeconds.ToString("0.000000", CultureInfo.InvariantCulture);

    private static string FormatStderrSuffix(string? stderr)
    {
        string trimmed = stderr?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? string.Empty : $": {trimmed}";
    }

    private static double? TryParseMicroseconds(string text)
    {
        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long microseconds))
        {
            return null;
        }

        return microseconds / 1_000_000.0;
    }

    private static double? TryParseOutTime(string text)
    {
        bool negative = text.StartsWith('-');
        if (negative)
        {
            text = text[1..];
        }

        string[] parts = text.Split(':');
        if (parts.Length != 3)
        {
            return null;
        }

        if (!double.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out double hours)
            || !double.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out double minutes)
            || !double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds))
        {
            return null;
        }

        double total = hours * 3600 + minutes * 60 + seconds;
        return negative ? -total : total;
    }

    private static void TryDeletePartialOutput(string outputPath)
    {
        try
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Best-effort cleanup; the original ffmpeg error is more useful to the caller.
        }
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static int? GetInt(JsonElement element, string propertyName)
    {
        string? text = GetString(element, propertyName);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
    }

    private static int? GetPositiveInt(JsonElement element, string propertyName)
    {
        int? value = GetInt(element, propertyName);
        return value.HasValue && value.Value > 0 ? value : null;
    }

    private static bool TryGetDouble(JsonElement element, string propertyName, out double value)
    {
        value = 0;
        string? text = GetString(element, propertyName);
        return !string.IsNullOrWhiteSpace(text)
            && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    private static bool TryGetPositiveDouble(JsonElement element, string propertyName, out double value) =>
        TryGetDouble(element, propertyName, out value) && value > 0;

    private static double GetDurationSeconds(JsonElement root, JsonElement stream)
    {
        if (TryGetPositiveDouble(stream, "duration", out double streamDuration))
        {
            return streamDuration;
        }

        if (root.TryGetProperty("format", out JsonElement format)
            && format.ValueKind == JsonValueKind.Object
            && TryGetPositiveDouble(format, "duration", out double formatDuration))
        {
            return formatDuration;
        }

        if (TryGetDouble(stream, "duration_ts", out double durationTicks)
            && durationTicks > 0
            && TryParseTimeBase(GetString(stream, "time_base"), out double timeBase))
        {
            double seconds = durationTicks * timeBase;
            if (double.IsFinite(seconds) && seconds > 0)
            {
                return seconds;
            }
        }

        return 0;
    }

    private static bool TryParseTimeBase(string? text, out double timeBase)
    {
        timeBase = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string[] parts = text.Trim().Split('/');
        if (parts.Length != 2)
        {
            return false;
        }

        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double numerator)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double denominator)
            || numerator <= 0
            || denominator <= 0)
        {
            return false;
        }

        timeBase = numerator / denominator;
        return double.IsFinite(timeBase) && timeBase > 0;
    }
}
