using System.Globalization;
using System.Text;
using System.Text.Json;
using CueSplit.Core.Audio.Ffmpeg;
using CueSplit.Core.Audio.Pcm;

namespace CueSplit.Core.Audio;

/// <summary>
/// Splits non-PCM audio with user-installed tools while keeping the source codec: ffmpeg/ffprobe for
/// most formats, plus Monkey's Audio (<c>MAC.exe</c>) to encode APE tracks that ffmpeg decodes.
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
        "dts",
        "truehd",
        "mlp",
    };

    // Codecs ffmpeg can decode but has no muxer to write back into their own container;
    // splitting them would mean changing the audio format, which CueSplit never does.
    // APE is handled separately: ffmpeg decodes it and Monkey's Audio (MAC.exe) encodes it back.
    private static readonly HashSet<string> UnwritableCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4als",
        "musepack7",
        "musepack8",
        "tak",
        "shorten",
    };

    private const string ApeCodec = "ape";

    private static readonly string[] ProbeArguments =
    [
        "-v", "error",
        "-select_streams", "a:0",
        "-show_entries",
        "stream=codec_name,sample_rate,channels,bits_per_sample,bits_per_raw_sample,duration_ts,duration,time_base,extradata:format=duration:format_tags:stream_tags",
        "-show_data",
        "-of", "json",
    ];

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly FfmpegTools _tools;
    private readonly IProcessRunner _runner;
    private readonly string? _macPath;

    /// <summary>Creates a splitter that launches the real ffmpeg/ffprobe processes (and MAC.exe when located).</summary>
    public FfmpegAudioSplitter(FfmpegTools tools)
        : this(tools, new SystemProcessRunner(), MacLocator.Locate())
    {
    }

    /// <summary>Creates a splitter with a custom process runner (used by tests).</summary>
    public FfmpegAudioSplitter(FfmpegTools tools, IProcessRunner processRunner)
        : this(tools, processRunner, macPath: null)
    {
    }

    /// <summary>Creates a splitter with a custom process runner and an explicit <c>MAC.exe</c> path for APE encoding.</summary>
    public FfmpegAudioSplitter(FfmpegTools tools, IProcessRunner processRunner, string? macPath)
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(processRunner);
        _tools = tools;
        _runner = processRunner;
        _macPath = string.IsNullOrWhiteSpace(macPath) ? null : macPath;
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
            if (IsUnsupportedFfprobeOptionError(result.StandardError))
            {
                throw new AudioSplitException(
                    $"Cannot read '{fullPath}': legacy ffmpeg/ffprobe versions are not supported (the '-show_data' option is missing). " +
                    "Update ffmpeg to a supported version and try again.");
            }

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

            codec = codec.Trim();
            EnsureCodecSupported(codec, fullPath);

            int sampleRate = GetInt(stream, "sample_rate") ?? 0;
            int channels = GetInt(stream, "channels") ?? 0;
            int bitsPerSample = GetPositiveInt(stream, "bits_per_raw_sample")
                ?? GetPositiveInt(stream, "bits_per_sample")
                ?? 0;
            int apeCompressionLevel = 0;
            if (string.Equals(codec, ApeCodec, StringComparison.OrdinalIgnoreCase))
            {
                EnsureApeBitDepthKnown(fullPath, bitsPerSample);
                if (!ApeExtradata.TryParseCompressionLevel(GetString(stream, "extradata"), out apeCompressionLevel))
                {
                    throw new AudioSplitException(
                        $"Cannot split '{fullPath}': could not determine the APE compression level from ffprobe's stream extradata. " +
                        "CueSplit will not guess the compression level; update ffmpeg/ffprobe or convert the file to FLAC or WAV and try again.");
                }
            }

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
                codec)
            {
                Tags = ReadTags(root, stream),
                ApeCompressionLevel = apeCompressionLevel,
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
        if (string.Equals(source.Codec, ApeCodec, StringComparison.OrdinalIgnoreCase))
        {
            return await SplitApeAsync(
                    sourceFullPath,
                    outputFullPath,
                    start,
                    end,
                    metadata,
                    source.BitsPerSample,
                    source.ApeCompressionLevel,
                    verifyIntegrity,
                    progress,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        string encoder = ResolveEncoder(source.Codec, sourceFullPath);
        string stagedOutputPath = StagedOutput.CreatePath(outputFullPath);

        List<string> arguments = BuildArguments(sourceFullPath, stagedOutputPath, start, end, metadata, encoder);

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
            TryDeletePartialOutput(stagedOutputPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeletePartialOutput(stagedOutputPath);
            throw new AudioSplitException($"Failed to run ffmpeg '{_tools.FfmpegPath}': {ex.Message}", ex);
        }

        if (result.ExitCode != 0)
        {
            TryDeletePartialOutput(stagedOutputPath);
            throw new AudioSplitException(
                $"ffmpeg failed to split '{sourceFullPath}' (exit code {result.ExitCode}){FormatStderrSuffix(result.StandardError, stagedOutputPath, outputFullPath)}");
        }

        Report(1.0);

        try
        {
            bool verified = false;
            // Stream-copied frame formats cannot be verified sample-exactly; lossless re-encodes can.
            if (verifyIntegrity && !string.Equals(encoder, "copy", StringComparison.Ordinal))
            {
                progress?.Report(new TrackProgress(TrackProgressStage.Verifying, 0d));
                await VerifyIntegrityCoreAsync(sourceFullPath, start, end, stagedOutputPath, source.BitsPerSample, cancellationToken)
                    .ConfigureAwait(false);
                verified = true;
            }

            StagedOutput.Commit(stagedOutputPath, outputFullPath);
            return verified;
        }
        catch
        {
            TryDeletePartialOutput(stagedOutputPath);
            throw;
        }
    }

    private async Task<bool> SplitApeAsync(
        string sourceFullPath,
        string outputFullPath,
        TimeSpan start,
        TimeSpan? end,
        TrackMetadata metadata,
        int bitsPerSample,
        int compressionLevel,
        bool verifyIntegrity,
        IProgress<TrackProgress>? progress,
        CancellationToken cancellationToken)
    {
        string tempWavPath = CreateTempWavPath();
        string stagedOutputPath = StagedOutput.CreatePath(outputFullPath);
        try
        {
            string? durationSeconds = end.HasValue ? FormatSeconds(end.Value - start) : null;
            await DecodeToWavAsync(
                    sourceFullPath,
                    FormatSeconds(start),
                    durationSeconds,
                    tempWavPath,
                    PcmCodecForBits(bitsPerSample),
                    "Failed to decode the APE source",
                    cancellationToken)
                .ConfigureAwait(false);

            List<string> macArguments = [tempWavPath, stagedOutputPath, string.Create(CultureInfo.InvariantCulture, $"-c{compressionLevel}")];
            ProcessResult macResult;
            try
            {
                macResult = await _runner
                    .RunAsync(_macPath!, macArguments, onStandardOutputLine: null, outputEncoding: Encoding.Unicode, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new AudioSplitException($"Failed to run Monkey's Audio '{_macPath}': {ex.Message}", ex);
            }

            if (macResult.ExitCode != 0)
            {
                throw new AudioSplitException(
                    $"Monkey's Audio failed to encode '{outputFullPath}' (exit code {macResult.ExitCode}){FormatStderrSuffix(macResult.StandardError, stagedOutputPath, outputFullPath)}");
            }

            try
            {
                ApeTagWriter.Write(stagedOutputPath, metadata);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new AudioSplitException($"Failed to write tags to '{outputFullPath}': {ex.Message}", ex);
            }

            progress?.Report(new TrackProgress(TrackProgressStage.Splitting, 1.0));
            bool verified = false;
            if (verifyIntegrity)
            {
                progress?.Report(new TrackProgress(TrackProgressStage.Verifying, 0d));
                await VerifyIntegrityCoreAsync(sourceFullPath, start, end, stagedOutputPath, bitsPerSample, cancellationToken)
                    .ConfigureAwait(false);
                verified = true;
            }

            StagedOutput.Commit(stagedOutputPath, outputFullPath);
            return verified;
        }
        catch
        {
            TryDeletePartialOutput(stagedOutputPath);
            throw;
        }
        finally
        {
            TryDeleteTempFile(tempWavPath);
        }
    }

    /// <summary>
    /// Verifies that <paramref name="outputPath"/> decodes to exactly the same samples as the segment
    /// [<paramref name="start"/>, <paramref name="end"/>) of <paramref name="sourcePath"/>. Both sides are
    /// decoded to canonical PCM WAV temp files with ffmpeg and compared payload byte for payload byte.
    /// Throws <see cref="AudioSplitException"/> when the decoded audio differs or a decode step fails.
    /// </summary>
    internal Task VerifyIntegrityAsync(
        string sourcePath,
        TimeSpan start,
        TimeSpan? end,
        string outputPath,
        CancellationToken cancellationToken = default) =>
        VerifyIntegrityCoreAsync(sourcePath, start, end, outputPath, bitsPerSample: 0, cancellationToken);

    private async Task VerifyIntegrityCoreAsync(
        string sourcePath,
        TimeSpan start,
        TimeSpan? end,
        string outputPath,
        int bitsPerSample,
        CancellationToken cancellationToken = default)
    {
        string outputDecodedPath = CreateTempWavPath();
        string sourceDecodedPath = CreateTempWavPath();
        try
        {
            string sampleCodec = PcmCodecForBits(bitsPerSample);
            await DecodeToWavAsync(
                    outputPath,
                    startSeconds: null,
                    durationSeconds: null,
                    outputDecodedPath,
                    sampleCodec,
                    "Integrity check failed",
                    cancellationToken)
                .ConfigureAwait(false);
            await DecodeToWavAsync(
                    sourcePath,
                    FormatSeconds(start),
                    end.HasValue ? FormatSeconds(end.Value - start) : null,
                    sourceDecodedPath,
                    sampleCodec,
                    "Integrity check failed",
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

    private async Task DecodeToWavAsync(
        string inputPath,
        string? startSeconds,
        string? durationSeconds,
        string wavPath,
        string sampleCodec,
        string errorPrefix,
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
        arguments.Add(sampleCodec);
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
            throw new AudioSplitException($"{errorPrefix}: {ex.Message}", ex);
        }

        if (result.ExitCode != 0)
        {
            throw new AudioSplitException(
                $"{errorPrefix}: ffmpeg could not decode '{inputPath}' (exit code {result.ExitCode}){FormatStderrSuffix(result.StandardError)}");
        }
    }

    private static string PcmCodecForBits(int bitsPerSample) => bitsPerSample switch
    {
        8 => "pcm_u8",
        > 24 => "pcm_s32le",
        > 16 => "pcm_s24le",
        _ => "pcm_s16le",
    };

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

    private void EnsureCodecSupported(string codec, string sourcePath)
    {
        if (UnwritableCodecs.Contains(codec))
        {
            throw new AudioSplitException(
                $"Cannot split '{sourcePath}': ffmpeg can decode '{codec}' audio but cannot write it back, and CueSplit never changes the audio format. Convert the file to FLAC or WAV first.");
        }

        if (string.Equals(codec, ApeCodec, StringComparison.OrdinalIgnoreCase))
        {
            if (_macPath is null)
            {
                throw new AudioSplitException(
                    $"Cannot split '{sourcePath}': APE files need Monkey's Audio (MAC.exe), which was not found. Install Monkey's Audio from https://www.monkeysaudio.com/ or put MAC.exe on PATH or beside CueSplit, then try again.");
            }

            return;
        }

        if (!ReencodeCodecs.Contains(codec) && !CopyCodecs.Contains(codec))
        {
            throw new AudioSplitException($"Unsupported audio codec '{codec}' in '{sourcePath}'.");
        }
    }

    private static void EnsureApeBitDepthKnown(string sourcePath, int bitsPerSample)
    {
        if (bitsPerSample is 8 or 16 or 24)
        {
            return;
        }

        throw new AudioSplitException(
            $"Cannot split '{sourcePath}': the source APE bit depth is unknown or unsupported (ffprobe reported {bitsPerSample} bits per sample). " +
            "CueSplit will not guess because a wrong bit depth could silently truncate higher-resolution audio; " +
            "convert the file to FLAC or WAV, or update ffmpeg/ffprobe and try again.");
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

    private static bool IsUnsupportedFfprobeOptionError(string? stderr)
    {
        if (string.IsNullOrEmpty(stderr) || !stderr.Contains("show_data", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return stderr.Contains("option", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("unrecognized", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("unknown", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatStderrSuffix(string? stderr)
    {
        string trimmed = stderr?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? string.Empty : $": {trimmed}";
    }

    private static string FormatStderrSuffix(string? stderr, string stagedPath, string outputPath)
    {
        string normalized = string.IsNullOrEmpty(stderr) ? string.Empty : stderr.Replace(stagedPath, outputPath, PathComparison);
        return FormatStderrSuffix(normalized);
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
