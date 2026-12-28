using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CueSplit.Core.Audio;
using CueSplit.Core.Audio.Ffmpeg;

namespace CueSplit.Core.Tests;

/// <summary>
/// End-to-end checks against a real ffmpeg/ffprobe install. These tests return immediately when
/// ffmpeg is not available on the machine (see <see cref="FfmpegLocator.Locate()"/>).
/// </summary>
[Trait("Category", "Integration")]
public sealed class FfmpegIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cuesplit-ffmpeg-it-" + Guid.NewGuid().ToString("N"));

    public FfmpegIntegrationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Flac_RealFfmpegSplit_IsLosslessSampleExactAndTagged()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone.wav");
        string sourceFlac = Path.Combine(_root, "album.flac");
        GenerateToneWav(tools, sourceWav);
        RunFfmpeg(tools, "-hide_banner", "-loglevel", "error", "-y", "-i", sourceWav, "-c:a", "flac", sourceFlac);
        byte[] sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(sourceWav));
        byte[] decodedSource = DecodeToPcm(tools, sourceFlac);

        string cuePath = WriteCue(
            "album.cue",
            """
            PERFORMER "Tone Artist"
            TITLE "Tone Album"
            REM GENRE "Test"
            REM DATE 2026
            FILE "album.flac" FLAC
              TRACK 01 AUDIO
                TITLE "Low Tone"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "High Tone"
                INDEX 00 00:00:50
                INDEX 01 00:01:00
            """);
        string outDir = Path.Combine(_root, "out-flac");

        SplitResult result = await new SplitService([new FfmpegAudioSplitter(tools)])
            .SplitAsync(cuePath, new SplitOptions(outDir));

        Assert.True(result.Succeeded, string.Join("; ", result.Failures.Select(f => f.Error)));
        string first = Path.Combine(outDir, "01 - Low Tone.flac");
        string second = Path.Combine(outDir, "02 - High Tone.flac");
        Assert.Equal(new[] { first, second }, result.Tracks.Select(t => t.OutputPath));
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));

        // Same container/codec and lossless sample-exact cut: concatenated decoded tracks == decoded source.
        Assert.Equal("flac", ProbeFormat(tools, first)["format_name"].GetString());
        byte[] joined = [.. DecodeToPcm(tools, first), .. DecodeToPcm(tools, second)];
        Assert.Equal(decodedSource, joined);
        Assert.Equal(2 * 44100 * 2 * 2, decodedSource.Length); // 2 s, 44.1 kHz, stereo, 16-bit

        Dictionary<string, string> firstTags = ProbeTags(tools, first);
        Assert.Equal("Low Tone", firstTags["title"]);
        Assert.Equal("Tone Artist", firstTags["artist"]);
        Assert.Equal("Tone Album", firstTags["album"]);
        Assert.Equal("Tone Artist", firstTags["album_artist"]);
        Assert.Equal("Test", firstTags["genre"]);
        Assert.Equal("2026", firstTags["date"]);
        Assert.Equal("01/02", firstTags["track"]);

        Dictionary<string, string> secondTags = ProbeTags(tools, second);
        Assert.Equal("High Tone", secondTags["title"]);
        Assert.Equal("02/02", secondTags["track"]);

        // Source audio was not touched.
        Assert.Equal(sourceHash, SHA256.HashData(await File.ReadAllBytesAsync(sourceWav)));
        Assert.Equal("flac", ProbeFormat(tools, sourceFlac)["format_name"].GetString());
    }

    [Fact]
    public async Task Mp3_RealFfmpegSplit_StreamCopiesWithoutChangingFormat()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone.wav");
        string sourceMp3 = Path.Combine(_root, "album.mp3");
        GenerateToneWav(tools, sourceWav);
        RunFfmpeg(tools, "-hide_banner", "-loglevel", "error", "-y", "-i", sourceWav, "-c:a", "libmp3lame", "-b:a", "192k", sourceMp3);
        byte[] sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(sourceMp3));

        string cuePath = WriteCue(
            "album.cue",
            """
            PERFORMER "Tone Artist"
            TITLE "Tone Album"
            FILE "album.mp3" MP3
              TRACK 01 AUDIO
                TITLE "Low Tone"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "High Tone"
                INDEX 01 00:01:00
            """);
        string outDir = Path.Combine(_root, "out-mp3");

        SplitResult result = await new SplitService([new FfmpegAudioSplitter(tools)])
            .SplitAsync(cuePath, new SplitOptions(outDir));

        Assert.True(result.Succeeded, string.Join("; ", result.Failures.Select(f => f.Error)));
        string first = Path.Combine(outDir, "01 - Low Tone.mp3");
        string second = Path.Combine(outDir, "02 - High Tone.mp3");
        Assert.Equal(new[] { first, second }, result.Tracks.Select(t => t.OutputPath));

        // Stream copy: output is still MP3 with the same stream parameters; durations are frame-aligned (measured ~1.032 s and ~0.994 s for 1 s targets, slop < one MPEG frame ≈ 26 ms plus LAME padding).
        Dictionary<string, JsonElement> firstFormat = ProbeFormat(tools, first);
        Dictionary<string, JsonElement> secondFormat = ProbeFormat(tools, second);
        Assert.Equal("mp3", firstFormat["format_name"].GetString());
        Assert.Equal("mp3", secondFormat["format_name"].GetString());
        Assert.InRange(GetNumber(firstFormat["duration"]), 0.95, 1.08);
        Assert.InRange(GetNumber(secondFormat["duration"]), 0.95, 1.08);
        Assert.Equal("Low Tone", ProbeTags(tools, first)["title"]);
        Assert.Equal("02/02", ProbeTags(tools, second)["track"]);

        // Frame-copied 192 kbps output is ~25 KB/s (measured ~25.7 KB), far from decoded WAV size (~176 KB/s).
        Assert.InRange(new FileInfo(first).Length, 18_000, 34_000);
        Assert.Equal(sourceHash, SHA256.HashData(await File.ReadAllBytesAsync(sourceMp3)));
    }

    [Fact]
    public async Task Ape_RealMacEncoding_SplitsLosslesslyWithTagsAndVerification()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        string? macPath = MacLocator.Locate();
        if (tools is null || macPath is null)
        {
            return;
        }

        string cyrillicDir = Path.Combine(_root, "Мираж");
        Directory.CreateDirectory(cyrillicDir);
        string sourceWav = Path.Combine(_root, "tone-ape.wav");
        string sourceApe = Path.Combine(cyrillicDir, "Звёзды нас ждут.ape");
        GenerateToneWav(tools, sourceWav);
        RunMac(macPath, sourceWav, sourceApe, "-c4000");
        int sourceLevel = await ProbeApeCompressionLevelAsync(tools, macPath, sourceApe);
        Assert.Equal(4000, sourceLevel);
        byte[] sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(sourceApe));
        byte[] decodedSource = DecodeToPcm(tools, sourceApe);

        string cuePath = WriteCue(
            "ape.cue",
            """
            PERFORMER "Мираж"
            TITLE "Звёзды нас ждут"
            REM GENRE "Pop"
            REM DATE 1988
            FILE "Мираж/Звёзды нас ждут.ape" APE
              TRACK 01 AUDIO
                TITLE "Солнечное Лето"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Звёзды нас ждут"
                INDEX 01 00:01:00
            """);
        string outDir = Path.Combine(_root, "out-ape");

        SplitResult result = await new SplitService([new FfmpegAudioSplitter(tools, new SystemProcessRunner(), macPath)])
            .SplitAsync(cuePath, new SplitOptions(outDir));

        Assert.True(result.Succeeded, string.Join("; ", result.Failures.Select(f => f.Error)));
        string first = Path.Combine(outDir, "01 - Солнечное Лето.ape");
        string second = Path.Combine(outDir, "02 - Звёзды нас ждут.ape");
        Assert.Equal(new[] { first, second }, result.Tracks.Select(t => t.OutputPath));
        Assert.All(result.Tracks, track => Assert.True(track.Verified));
        foreach (SplitTrackResult track in result.Tracks)
        {
            Assert.Equal(sourceLevel, await ProbeApeCompressionLevelAsync(tools, macPath, track.OutputPath));
        }

        Assert.Equal("ape", ProbeFormat(tools, first)["format_name"].GetString());
        Assert.Equal("ape", ProbeFormat(tools, second)["format_name"].GetString());
        byte[] joined = [.. DecodeToPcm(tools, first), .. DecodeToPcm(tools, second)];
        Assert.Equal(decodedSource, joined);
        VerifyMac(macPath, first);
        VerifyMac(macPath, second);

        Dictionary<string, string> firstTags = ProbeTags(tools, first);
        Assert.Equal("Солнечное Лето", firstTags["title"]);
        Assert.Equal("Мираж", firstTags["artist"]);
        Assert.Equal("Звёзды нас ждут", firstTags["album"]);
        Assert.Equal("Мираж", firstTags["album artist"]);
        Assert.Equal("Pop", firstTags["genre"]);
        Assert.Equal("1988", firstTags["year"]);
        Assert.Equal("01/02", firstTags["track"]);

        Dictionary<string, string> secondTags = ProbeTags(tools, second);
        Assert.Equal("02/02", secondTags["track"]);
        Assert.Equal(sourceHash, SHA256.HashData(await File.ReadAllBytesAsync(sourceApe)));

        // Re-splitting over existing outputs replaces them when overwrite is allowed.
        SplitResult overwriteResult = await new SplitService([new FfmpegAudioSplitter(tools, new SystemProcessRunner(), macPath)])
            .SplitAsync(cuePath, new SplitOptions(outDir, OverwriteExisting: true));
        Assert.True(overwriteResult.Succeeded, string.Join("; ", overwriteResult.Failures.Select(f => f.Error)));
        Assert.All(overwriteResult.Tracks, track => Assert.True(File.Exists(track.OutputPath)));
    }

    [Fact]
    public async Task Ape24Bit_RealMacEncoding_SplitsLosslesslyWith24BitOutput()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        string? macPath = MacLocator.Locate();
        if (tools is null || macPath is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone-ape24.wav");
        string sourceApe = Path.Combine(_root, "album-ape24.ape");
        RunFfmpeg(
            tools,
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=1",
            "-f", "lavfi", "-i", "sine=frequency=880:duration=1",
            "-filter_complex", "[0:a][1:a]concat=n=2:v=0:a=1",
            "-ar", "48000", "-ac", "2", "-c:a", "pcm_s24le",
            sourceWav);
        RunMac(macPath, sourceWav, sourceApe, "-c3000");
        Assert.Equal(3000, await ProbeApeCompressionLevelAsync(tools, macPath, sourceApe));
        byte[] decodedSource = DecodeToPcm24(tools, sourceApe);

        string cuePath = WriteCue(
            "ape24.cue",
            """
            FILE "album-ape24.ape" APE
              TRACK 01 AUDIO
                TITLE "Low Tone"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "High Tone"
                INDEX 01 00:01:00
            """);
        string outDir = Path.Combine(_root, "out-ape24");

        SplitResult result = await new SplitService([new FfmpegAudioSplitter(tools, new SystemProcessRunner(), macPath)])
            .SplitAsync(cuePath, new SplitOptions(outDir));

        Assert.True(result.Succeeded, string.Join("; ", result.Failures.Select(f => f.Error)));
        Assert.All(result.Tracks, track => Assert.True(track.Verified));
        string first = Path.Combine(outDir, "01 - Low Tone.ape");
        string second = Path.Combine(outDir, "02 - High Tone.ape");
        Assert.Equal(new[] { first, second }, result.Tracks.Select(t => t.OutputPath));
        byte[] joined = [.. DecodeToPcm24(tools, first), .. DecodeToPcm24(tools, second)];
        Assert.Equal(decodedSource, joined);
        foreach (string output in new[] { first, second })
        {
            Dictionary<string, JsonElement> format = ProbeFormat(tools, output);
            Assert.Equal("ape", format["format_name"].GetString());
            Assert.Equal(24d, GetNumber(format["stream_bits_per_raw_sample"]));
            Assert.Equal(3000, await ProbeApeCompressionLevelAsync(tools, macPath, output));
            VerifyMac(macPath, output);
        }
    }

    [Fact]
    public async Task Flac_RealFfmpegSplit_FallsBackToSourceFileTagsWhenCueOmitsThem()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone-tagged.wav");
        string sourceFlac = Path.Combine(_root, "album-tagged.flac");
        GenerateToneWav(tools, sourceWav);
        RunFfmpeg(
            tools,
            "-hide_banner", "-loglevel", "error", "-y",
            "-i", sourceWav,
            "-c:a", "flac",
            "-metadata", "title=Source Title",
            "-metadata", "artist=Source Artist",
            "-metadata", "album=Source Album",
            "-metadata", "album_artist=Source Album Artist",
            "-metadata", "date=1997",
            "-metadata", "genre=Electronic",
            sourceFlac);

        string cuePath = WriteCue(
            "album-tagged.cue",
            """
            FILE "album-tagged.flac" FLAC
              TRACK 01 AUDIO
                TITLE "Cue Track Title"
                INDEX 01 00:00:00
            """);
        string outDir = Path.Combine(_root, "out-flac-fallback");

        SplitResult result = await new SplitService([new FfmpegAudioSplitter(tools)])
            .SplitAsync(cuePath, new SplitOptions(outDir));

        Assert.True(result.Succeeded, string.Join("; ", result.Failures.Select(f => f.Error)));
        string output = Path.Combine(outDir, "01 - Cue Track Title.flac");
        Assert.Equal(output, result.Tracks[0].OutputPath);
        Dictionary<string, string> tags = ProbeTags(tools, output);
        Assert.Equal("Cue Track Title", tags["title"]);
        Assert.Equal("Source Artist", tags["artist"]);
        Assert.Equal("Source Album", tags["album"]);
        Assert.Equal("Source Album Artist", tags["album_artist"]);
        Assert.Equal("1997", tags["date"]);
        Assert.Equal("Electronic", tags["genre"]);
        Assert.Equal("01/01", tags["track"]);
    }

    [Fact]
    public async Task WavAndAiff_PcmSplitWithTags_AreReadableByFfprobe()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "pcm-tone.wav");
        GenerateToneWav(tools, sourceWav);
        string sourceAiff = Path.Combine(_root, "pcm-tone.aiff");
        RunFfmpeg(tools, "-hide_banner", "-loglevel", "error", "-y", "-i", sourceWav, "-c:a", "pcm_s16be", sourceAiff);

        foreach ((string sourceFile, string extension) in new[] { ("pcm-tone.wav", ".wav"), ("pcm-tone.aiff", ".aiff") })
        {
            string cuePath = WriteCue(
                "pcm-" + extension.TrimStart('.') + ".cue",
                $"""
                PERFORMER "Tag Artist"
                TITLE "Tag Album"
                REM GENRE "Tag Genre"
                REM DATE 2024
                FILE "{sourceFile}" {(extension == ".wav" ? "WAVE" : "AIFF")}
                  TRACK 01 AUDIO
                    TITLE "Tag Title"
                    INDEX 01 00:00:00
                """);
            string outDir = Path.Combine(_root, "out-pcm" + extension);

            SplitResult result = await new SplitService([new PcmAudioSplitter()])
                .SplitAsync(cuePath, new SplitOptions(outDir));

            Assert.True(result.Succeeded, string.Join("; ", result.Failures.Select(f => f.Error)));
            string output = Path.Combine(outDir, "01 - Tag Title" + extension);
            Assert.Equal(output, result.Tracks[0].OutputPath);
            Dictionary<string, string> tags = ProbeTags(tools, output);
            Assert.Equal("Tag Title", tags["title"]);
            Assert.Equal("Tag Artist", tags["artist"]);
            Assert.Equal("Tag Album", tags["album"]);
            Assert.Equal("Tag Genre", tags["genre"]);
            Assert.Equal("2024", tags["date"]);
            Assert.Equal("01/01", tags["track"]);
            if (extension == ".aiff")
            {
                Assert.Equal("Tag Artist", tags["album_artist"]);
            }
        }
    }

    [Fact]
    public async Task Flac_VerifyIntegrity_ReturnsTrueAndOutputIsSampleExact()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone-verify.wav");
        string sourceFlac = Path.Combine(_root, "album-verify.flac");
        GenerateToneWav(tools, sourceWav);
        RunFfmpeg(tools, "-hide_banner", "-loglevel", "error", "-y", "-i", sourceWav, "-c:a", "flac", sourceFlac);

        string output = Path.Combine(_root, "out-verify.flac");
        var metadata = new TrackMetadata(1, 1, "Verified", "Artist", "Album", "Album Artist", "Test", "2026");
        FfmpegAudioSplitter splitter = new(tools);

        bool verified = await splitter.SplitAsync(sourceFlac, output, TimeSpan.Zero, TimeSpan.FromSeconds(1), metadata);

        Assert.True(verified);
        Assert.True(File.Exists(output));
        Assert.Equal("flac", ProbeFormat(tools, output)["format_name"].GetString());
        Assert.Equal(
            DecodeToPcm(tools, output),
            DecodeSegmentToPcm(tools, sourceFlac, "0.000000", "1.000000"));
    }

    [Fact]
    public async Task Mp3_VerifyIntegrity_StreamCopyIsSkippedAndReturnsFalse()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone-verify-mp3.wav");
        string sourceMp3 = Path.Combine(_root, "album-verify.mp3");
        GenerateToneWav(tools, sourceWav);
        RunFfmpeg(tools, "-hide_banner", "-loglevel", "error", "-y", "-i", sourceWav, "-c:a", "libmp3lame", "-b:a", "192k", sourceMp3);

        string output = Path.Combine(_root, "out-verify.mp3");
        var metadata = new TrackMetadata(1, 1, "Verified", "Artist", "Album", "Album Artist", "Test", "2026");

        bool verified = await new FfmpegAudioSplitter(tools)
            .SplitAsync(sourceMp3, output, TimeSpan.Zero, TimeSpan.FromSeconds(1), metadata);

        Assert.False(verified);
        Assert.True(File.Exists(output));
        Assert.Equal("mp3", ProbeFormat(tools, output)["format_name"].GetString());
    }

    [Fact]
    public async Task Flac_Verification_AgainstWrongSourceSegment_ThrowsIntegrityException()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone-verify-mismatch.wav");
        string sourceFlac = Path.Combine(_root, "album-verify-mismatch.flac");
        GenerateToneWav(tools, sourceWav);
        RunFfmpeg(tools, "-hide_banner", "-loglevel", "error", "-y", "-i", sourceWav, "-c:a", "flac", sourceFlac);

        string output = Path.Combine(_root, "out-verify-mismatch.flac");
        var metadata = new TrackMetadata(1, 1, "Mismatch", "Artist", "Album", "Album Artist", "Test", "2026");
        FfmpegAudioSplitter splitter = new(tools);

        bool verified = await splitter.SplitAsync(
            sourceFlac, output, TimeSpan.Zero, TimeSpan.FromSeconds(1), metadata, verifyIntegrity: false);
        Assert.False(verified);

        // The output holds source[0, 1) (the 440 Hz tone); verifying it against source[0.5, 1.5)
        // (phase-shifted 440 Hz plus the start of the 880 Hz tone) must fail.
        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.VerifyIntegrityAsync(sourceFlac, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5), output));

        Assert.Contains("Integrity", ex.Message);
        Assert.True(File.Exists(output));
    }

    [Fact]
    public async Task NonAsciiPathsAndTags_AreDecodedAsUtf8FromFfprobeAndFfmpeg()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        if (tools is null)
        {
            return;
        }

        string cyrillicDir = Path.Combine(_root, "Мираж");
        Directory.CreateDirectory(cyrillicDir);
        string sourceWav = Path.Combine(_root, "tone-utf8.wav");
        string sourceFlac = Path.Combine(cyrillicDir, "Звёзды нас ждут.flac");
        GenerateToneWav(tools, sourceWav);
        RunFfmpeg(
            tools,
            "-hide_banner", "-loglevel", "error", "-y",
            "-i", sourceWav,
            "-c:a", "flac",
            "-metadata", "title=Звёзды нас ждут",
            sourceFlac);

        FfmpegAudioSplitter splitter = new(tools);
        AudioSourceInfo info = await splitter.ProbeAsync(sourceFlac);
        Assert.Equal("Звёзды нас ждут", info.Tags["title"]);

        // A failing ffmpeg run echoes the non-ASCII output path in stderr; it must stay readable.
        string missingParentOutput = Path.Combine(cyrillicDir, "нет", "01 - Солнечное Лето.flac");
        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.SplitAsync(
            sourceFlac,
            missingParentOutput,
            TimeSpan.Zero,
            null,
            new TrackMetadata(1, 1, "Солнечное Лето", "Мираж", null, null, null, null),
            verifyIntegrity: false));

        Assert.Contains(missingParentOutput, ex.Message);
    }

    private static void GenerateToneWav(FfmpegTools tools, string path) =>
        RunFfmpeg(
            tools,
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=1",
            "-f", "lavfi", "-i", "sine=frequency=880:duration=1",
            "-filter_complex", "[0:a][1:a]concat=n=2:v=0:a=1",
            "-ar", "44100", "-ac", "2", "-c:a", "pcm_s16le", path);

    private string WriteCue(string fileName, string content)
    {
        string path = Path.Combine(_root, fileName);
        File.WriteAllText(path, content.Replace("\r\n", "\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    [Fact]
    public async Task Ape_FfprobeWithoutOrMalformedExtradata_StopsPreFlightWithExplanation()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();
        string? macPath = MacLocator.Locate();
        if (tools is null || macPath is null)
        {
            return;
        }

        string sourceWav = Path.Combine(_root, "tone-ape-extradata.wav");
        string sourceApe = Path.Combine(_root, "album-ape-extradata.ape");
        GenerateToneWav(tools, sourceWav);
        RunMac(macPath, sourceWav, sourceApe);
        string cuePath = WriteCue(
            "ape-extradata.cue",
            """
            FILE "album-ape-extradata.ape" APE
              TRACK 01 AUDIO
                TITLE "Only Track"
                INDEX 01 00:00:00
            """);

        (IProcessRunner Runner, string ExpectedMessage, string AdditionalMessage)[] cases =
        [
            // Older ffprobe without -show_data extradata support.
            (new FfprobeResponseRunner(tools.FfprobePath, stream => stream.Remove("extradata")), "could not determine the APE compression level", "will not guess the compression level"),
            // Future ffprobe with a different extradata format.
            (new FfprobeResponseRunner(tools.FfprobePath, stream => stream["extradata"] = "future-format"), "could not determine the APE compression level", "will not guess the compression level"),
            // Legacy ffprobe that does not recognise -show_data at all.
            (new FfprobeResponseRunner(tools.FfprobePath, rejectShowData: true), "legacy ffmpeg/ffprobe versions are not supported", "Update ffmpeg to a supported version"),
        ];

        for (int i = 0; i < cases.Length; i++)
        {
            string outDir = Path.Combine(_root, "out-ape-extradata-" + i);
            var splitter = new FfmpegAudioSplitter(tools, cases[i].Runner, macPath);

            AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
                new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(outDir)));

            Assert.Contains(cases[i].ExpectedMessage, ex.Message);
            Assert.Contains(cases[i].AdditionalMessage, ex.Message);
            Assert.False(Directory.Exists(outDir));
        }
    }

    private static async Task<int> ProbeApeCompressionLevelAsync(FfmpegTools tools, string macPath, string path)
    {
        AudioSourceInfo info = await new FfmpegAudioSplitter(tools, new SystemProcessRunner(), macPath).ProbeAsync(path);
        return info.ApeCompressionLevel;
    }

    private static void RunMac(string macPath, string inputPath, string outputPath, string mode = "-c2000")
    {
        using Process process = Start(macPath, [inputPath, outputPath, mode], Encoding.Unicode);
        process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"MAC.exe failed ({process.ExitCode}): {stderr}");
    }

    private static void VerifyMac(string macPath, string path)
    {
        using Process process = Start(macPath, [path, "-V"], Encoding.Unicode);
        process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"MAC.exe verify failed for '{path}' ({process.ExitCode}): {stderr}");
    }

    private static void RunFfmpeg(FfmpegTools tools, params string[] arguments)
    {
        // -nostdin: the test host's stdin is closed, and without it ffmpeg treats EOF on stdin as "quit".
        using Process process = Start(tools.FfmpegPath, ["-nostdin", .. arguments]);
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"ffmpeg failed ({process.ExitCode}): {stderr}");
    }

    private static byte[] DecodeToPcm(FfmpegTools tools, string path)
    {
        using Process process = Start(tools.FfmpegPath, ["-nostdin", "-hide_banner", "-loglevel", "error", "-i", path, "-f", "s16le", "-acodec", "pcm_s16le", "-"]);
        using MemoryStream buffer = new();
        process.StandardOutput.BaseStream.CopyTo(buffer);
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"ffmpeg decode failed ({process.ExitCode}): {stderr}");
        return buffer.ToArray();
    }

    private static byte[] DecodeToPcm24(FfmpegTools tools, string path)
    {
        using Process process = Start(tools.FfmpegPath, ["-nostdin", "-hide_banner", "-loglevel", "error", "-i", path, "-f", "s24le", "-acodec", "pcm_s24le", "-"]);
        using MemoryStream buffer = new();
        process.StandardOutput.BaseStream.CopyTo(buffer);
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"ffmpeg 24-bit decode failed ({process.ExitCode}): {stderr}");
        return buffer.ToArray();
    }

    private static byte[] DecodeSegmentToPcm(FfmpegTools tools, string path, string startSeconds, string durationSeconds)
    {
        using Process process = Start(
            tools.FfmpegPath,
            ["-nostdin", "-hide_banner", "-loglevel", "error", "-ss", startSeconds, "-t", durationSeconds, "-i", path, "-f", "s16le", "-acodec", "pcm_s16le", "-"]);
        using MemoryStream buffer = new();
        process.StandardOutput.BaseStream.CopyTo(buffer);
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"ffmpeg segment decode failed ({process.ExitCode}): {stderr}");
        return buffer.ToArray();
    }

    private static Dictionary<string, string> ProbeTags(FfmpegTools tools, string path)
    {
        using JsonDocument json = JsonDocument.Parse(RunFfprobe(tools, "-show_entries", "format_tags:stream_tags", "-of", "json", path));
        Dictionary<string, string> tags = new(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.TryGetProperty("format", out JsonElement format) && format.TryGetProperty("tags", out JsonElement formatTags))
        {
            foreach (JsonProperty property in formatTags.EnumerateObject())
            {
                tags[property.Name] = property.Value.GetString() ?? string.Empty;
            }
        }

        if (json.RootElement.TryGetProperty("streams", out JsonElement streams))
        {
            foreach (JsonElement stream in streams.EnumerateArray())
            {
                if (stream.TryGetProperty("tags", out JsonElement streamTags))
                {
                    foreach (JsonProperty property in streamTags.EnumerateObject())
                    {
                        tags.TryAdd(property.Name, property.Value.GetString() ?? string.Empty);
                    }
                }
            }
        }

        return tags;
    }

    private static Dictionary<string, JsonElement> ProbeFormat(FfmpegTools tools, string path)
    {
        using JsonDocument json = JsonDocument.Parse(RunFfprobe(tools, "-show_entries", "format=format_name,duration,bit_rate:stream=codec_name,sample_rate,channels,bits_per_raw_sample,bits_per_sample", "-of", "json", path));
        JsonElement format = json.RootElement.GetProperty("format");
        Dictionary<string, JsonElement> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in format.EnumerateObject())
        {
            values[property.Name] = property.Value.Clone();
        }

        if (json.RootElement.TryGetProperty("streams", out JsonElement streams) && streams.GetArrayLength() > 0)
        {
            foreach (JsonProperty property in streams[0].EnumerateObject())
            {
                values["stream_" + property.Name] = property.Value.Clone();
            }
        }

        return values;
    }

    private static double GetNumber(JsonElement element) =>
        element.ValueKind == JsonValueKind.Number
            ? element.GetDouble()
            : double.Parse(element.GetString()!, System.Globalization.CultureInfo.InvariantCulture);

    private static string RunFfprobe(FfmpegTools tools, params string[] arguments)
    {
        using Process process = Start(tools.FfprobePath, ["-v", "error", .. arguments]);
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"ffprobe failed ({process.ExitCode}): {stderr}");
        return stdout;
    }

    private sealed class FfprobeResponseRunner(string ffprobePath, Action<JsonObject>? transform = null, bool rejectShowData = false) : IProcessRunner
    {
        private readonly SystemProcessRunner _inner = new();

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onStandardOutputLine,
            CancellationToken cancellationToken) =>
            RunAsync(fileName, arguments, onStandardOutputLine, outputEncoding: null, cancellationToken: cancellationToken);

        public async Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onStandardOutputLine,
            Encoding? outputEncoding,
            CancellationToken cancellationToken)
        {
            bool isFfprobe = string.Equals(fileName, ffprobePath, StringComparison.OrdinalIgnoreCase);
            if (isFfprobe
                && rejectShowData
                && arguments.Any(argument => string.Equals(argument, "-show_data", StringComparison.OrdinalIgnoreCase)))
            {
                return new ProcessResult(1, string.Empty, "Unrecognized option 'show_data'.");
            }

            ProcessResult result = await _inner
                .RunAsync(fileName, arguments, onStandardOutputLine, outputEncoding, cancellationToken)
                .ConfigureAwait(false);
            if (!isFfprobe || transform is null || result.ExitCode != 0)
            {
                return result;
            }

            JsonObject root = JsonNode.Parse(result.StandardOutput)!.AsObject();
            JsonObject stream = root["streams"]![0]!.AsObject();
            transform(stream);
            return result with { StandardOutput = root.ToJsonString() };
        }
    }

    private static Process Start(string fileName, IEnumerable<string> arguments, Encoding? encoding = null)
    {
        Encoding outputEncoding = encoding ?? Encoding.UTF8;
        ProcessStartInfo startInfo = new()
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process = Process.Start(startInfo)!;
        return process;
    }
}
