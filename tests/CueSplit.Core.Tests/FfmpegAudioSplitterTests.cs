using System.Text;
using System.Text.Json;
using CueSplit.Core.Audio;
using CueSplit.Core.Audio.Ffmpeg;

namespace CueSplit.Core.Tests;

public sealed class FfmpegAudioSplitterTests : IDisposable
{
    private const string FfmpegPath = @"C:\tools\ffmpeg.exe";
    private const string FfprobePath = @"C:\tools\ffprobe.exe";
    private const string MacPath = @"C:\tools\MAC.exe";

    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void CanHandle_ExistingFile_ReturnsTrue()
    {
        FfmpegAudioSplitter splitter = CreateSplitter(new FakeProcessRunner());
        string source = CreateSource();

        Assert.True(splitter.CanHandle(source));
    }

    [Fact]
    public void CanHandle_MissingFileOrInvalidPath_ReturnsFalse()
    {
        FfmpegAudioSplitter splitter = CreateSplitter(new FakeProcessRunner());

        Assert.False(splitter.CanHandle(Path.Combine(_workspace.Root, "missing.flac")));
        Assert.False(splitter.CanHandle(string.Empty));
        Assert.False(splitter.CanHandle("   "));
        Assert.False(splitter.CanHandle(null!));
        Assert.False(splitter.CanHandle(_workspace.Root));
    }

    [Fact]
    public async Task ProbeAsync_Flac_ParsesFieldsAndPrefersRawBitsAndStreamDuration()
    {
        string source = CreateSource();
        const string json = """
            {
              "streams": [
                {
                  "codec_name": "flac",
                  "sample_rate": "44100",
                  "channels": 2,
                  "bits_per_sample": 16,
                  "bits_per_raw_sample": "24",
                  "duration_ts": 1000,
                  "duration": "272.906667",
                  "time_base": "1/44100"
                }
              ],
              "format": { "duration": "300.000000" }
            }
            """;
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, json, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSourceInfo info = await splitter.ProbeAsync(source);

        Assert.Equal(Path.GetFullPath(source), info.FilePath);
        Assert.Equal("flac", info.Codec);
        Assert.Equal(44100, info.SampleRate);
        Assert.Equal(2, info.Channels);
        Assert.Equal(24, info.BitsPerSample);
        Assert.Equal((long)Math.Round(272.906667 * 44100), info.TotalSamples);
        Assert.Equal(12035184L, info.TotalSamples);

        ProcessRunRequest request = Assert.Single(runner.Requests);
        Assert.Equal(FfprobePath, request.FileName);
        string[] expectedArgs =
        [
            "-v", "error",
            "-select_streams", "a:0",
            "-show_entries",
            "stream=codec_name,sample_rate,channels,bits_per_sample,bits_per_raw_sample,duration_ts,duration,time_base,extradata:format=duration:format_tags:stream_tags",
            "-show_data",
            "-of", "json",
            Path.GetFullPath(source),
        ];
        Assert.Equal<string>(expectedArgs, request.Arguments);
    }

    [Fact]
    public async Task ProbeAsync_Tags_NormalizesNamesAndPrefersFormatTags()
    {
        string source = CreateSource();
        const string json = """
            {
              "streams": [
                {
                  "codec_name": "flac",
                  "sample_rate": "44100",
                  "channels": 2,
                  "duration": "10.0",
                  "tags": {
                    "title": "Stream Title",
                    "artist": "Stream Artist",
                    "track": "02/09",
                    "genre": "Stream Genre"
                  }
                }
              ],
              "format": {
                "duration": "10.0",
                "tags": {
                  "TITLE": "Format Title",
                  "Artist": "Format Artist",
                  "album": "Format Album",
                  "ALBUM ARTIST": "Format Album Artist",
                  "date": "2020",
                  "GENRE": "Format Genre",
                  "comment": "Format Comment"
                }
              }
            }
            """;
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, json, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSourceInfo info = await splitter.ProbeAsync(source);

        Assert.Equal("Format Title", info.Tags["title"]);
        Assert.Equal("Format Artist", info.Tags["artist"]);
        Assert.Equal("Format Album", info.Tags["album"]);
        Assert.Equal("Format Album Artist", info.Tags["album_artist"]);
        Assert.Equal("2020", info.Tags["date"]);
        Assert.Equal("Format Genre", info.Tags["genre"]);
        Assert.Equal("02/09", info.Tags["track"]);
        Assert.Equal("Format Comment", info.Tags["comment"]);
    }

    [Fact]
    public async Task ProbeAsync_Mp3_UsesFormatDurationWhenStreamDurationMissing()
    {
        string source = CreateSource("album.mp3");
        // Stream duration is absent and duration_ts would give 5.0 s; format duration (5.1 s) must win.
        const string json = """
            {
              "streams": [
                {
                  "codec_name": "mp3",
                  "sample_rate": "48000",
                  "channels": 2,
                  "duration_ts": 240000,
                  "time_base": "1/48000"
                }
              ],
              "format": { "duration": "5.100000" }
            }
            """;
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, json, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSourceInfo info = await splitter.ProbeAsync(source);

        Assert.Equal("mp3", info.Codec);
        Assert.Equal(48000, info.SampleRate);
        Assert.Equal(2, info.Channels);
        Assert.Equal(0, info.BitsPerSample);
        Assert.Equal(244800, info.TotalSamples);
    }

    [Fact]
    public async Task ProbeAsync_BitsPerRawSampleZero_FallsBackToBitsPerSample()
    {
        string source = CreateSource();
        const string json = """
            {
              "streams": [
                {
                  "codec_name": "flac",
                  "sample_rate": "44100",
                  "channels": 2,
                  "bits_per_sample": 24,
                  "bits_per_raw_sample": "0",
                  "duration_ts": 44100,
                  "time_base": "1/44100"
                }
              ]
            }
            """;
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, json, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSourceInfo info = await splitter.ProbeAsync(source);

        Assert.Equal(24, info.BitsPerSample);
        Assert.Equal(44100, info.TotalSamples);
    }

    [Fact]
    public async Task ProbeAsync_NoDurationFields_UsesDurationTsTimesTimeBase()
    {
        string source = CreateSource();
        const string json = """
            {
              "streams": [
                {
                  "codec_name": "alac",
                  "sample_rate": "48000",
                  "channels": 2,
                  "duration_ts": 96000,
                  "time_base": "1/48000"
                }
              ]
            }
            """;
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, json, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSourceInfo info = await splitter.ProbeAsync(source);

        Assert.Equal(96000, info.TotalSamples);
    }

    [Fact]
    public async Task ProbeAsync_NoDurationAtAll_TotalSamplesIsZero()
    {
        string source = CreateSource();
        const string json = """
            {
              "streams": [
                {
                  "codec_name": "flac",
                  "sample_rate": "44100",
                  "channels": 2,
                  "duration": "N/A",
                  "time_base": "1/44100"
                }
              ],
              "format": { "duration": "N/A" }
            }
            """;
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, json, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSourceInfo info = await splitter.ProbeAsync(source);

        Assert.Equal(0, info.TotalSamples);
        Assert.Equal(44100, info.SampleRate);
        Assert.Equal(TimeSpan.Zero, info.Duration);
    }

    [Fact]
    public async Task ProbeAsync_NonZeroExit_ThrowsWithTrimmedStderr()
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(1, string.Empty, "  Invalid data found when processing input  \n"));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("exit code 1", ex.Message);
        Assert.Contains(": Invalid data found when processing input", ex.Message);
        Assert.EndsWith("Invalid data found when processing input", ex.Message);
        Assert.DoesNotContain("\n", ex.Message);
    }

    [Theory]
    [InlineData("Unrecognized option 'show_data'.")]
    [InlineData("Failed to set value '-of' for option 'show_data': Option not found")]
    [InlineData("Option 'show_data' not found")]
    public async Task ProbeAsync_LegacyFfprobeRejectingShowData_ThrowsUpdateFfmpegMessage(string stderr)
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner().Respond(new ProcessResult(1, string.Empty, stderr));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("legacy ffmpeg/ffprobe versions are not supported", ex.Message);
        Assert.Contains("Update ffmpeg to a supported version", ex.Message);
        Assert.Contains(source, ex.Message);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task ProbeAsync_InvalidJson_ThrowsAudioSplitException()
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, "{ not valid json", string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("invalid JSON", ex.Message);
        Assert.IsAssignableFrom<JsonException>(ex.InnerException);
    }

    [Theory]
    [InlineData("""{"streams": [], "format": {"duration": "1.0"}}""")]
    [InlineData("""{"format": {"duration": "1.0"}}""")]
    [InlineData("""{"streams": [{"sample_rate": "44100"}]}""")]
    [InlineData("""{"streams": ["not-an-object"]}""")]
    [InlineData("""[]""")]
    [InlineData("""{}""")]
    public async Task ProbeAsync_MissingAudioStream_ThrowsAudioSplitException(string json)
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, json, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("No audio stream found", ex.Message);
    }

    [Fact]
    public async Task ProbeAsync_MissingFile_ThrowsWithoutRunningProcess()
    {
        string missing = Path.Combine(_workspace.Root, "missing.flac");
        var runner = new FakeProcessRunner();
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(missing));

        Assert.Contains("not found", ex.Message);
        Assert.Empty(runner.Requests);
    }

    [Theory]
    [InlineData("tak")]
    [InlineData("shorten")]
    [InlineData("mp4als")]
    [InlineData("musepack7")]
    [InlineData("musepack8")]
    public async Task ProbeAsync_CodecFfmpegCannotWrite_ThrowsClearErrorBeforeSplitting(string codec)
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, ProbeJson(codec), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains($"cannot write it back", ex.Message);
        Assert.Contains("Convert the file to FLAC or WAV first", ex.Message);
        Assert.Contains(source, ex.Message);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task ProbeAsync_ApeWithoutMac_ThrowsClearInstallError()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("Monkey's Audio (MAC.exe)", ex.Message);
        Assert.Contains("https://www.monkeysaudio.com/", ex.Message);
        Assert.Contains(source, ex.Message);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task SplitAsync_ApeWithoutMac_FailsAtProbeWithoutLaunchingFfmpeg()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Contains("Monkey's Audio (MAC.exe)", ex.Message);
        Assert.Equal(FfprobePath, Assert.Single(runner.Requests).FileName);
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(32)]
    public async Task ProbeAsync_ApeWithUnknownOrUnsupportedBitDepth_ThrowsAndStops(int bitsPerRawSample)
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("APE bit depth is unknown or unsupported", ex.Message);
        Assert.Contains("will not guess", ex.Message);
        Assert.Contains(source, ex.Message);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task SplitAsync_ApeWithoutBitDepth_FailsAtProbeWithoutRunningSplit()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, ProbeJson("ape"), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Contains("APE bit depth is unknown or unsupported", ex.Message);
        Assert.Equal(FfprobePath, Assert.Single(runner.Requests).FileName);
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-hex")]
    [InlineData("\\n00000000: 960f\\n")]
    public async Task ProbeAsync_ApeWithoutReadableExtradata_ThrowsClearError(string? extradataField)
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, ProbeJsonApeExtradata(extradataField), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("could not determine the APE compression level", ex.Message);
        Assert.Contains("will not guess the compression level", ex.Message);
        Assert.Contains(source, ex.Message);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task ProbeAsync_ApeWithUnknownCompressionLevel_ThrowsClearError()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        var runner = new FakeProcessRunner().Respond(
            new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16, compressionLevel: 900), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("could not determine the APE compression level", ex.Message);
        Assert.Contains("will not guess the compression level", ex.Message);
        Assert.Single(runner.Requests);
    }

    [Fact]
    public async Task ProbeAsync_UnknownCodec_ThrowsUnsupportedCodecError()
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner().Respond(new ProcessResult(0, ProbeJson("g723_1"), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.ProbeAsync(source));

        Assert.Contains("Unsupported audio codec 'g723_1'", ex.Message);
        Assert.Contains(source, ex.Message);
    }

    [Fact]
    public async Task ProbeAsync_Cancellation_PropagatesWithoutWrapping()
    {
        string source = CreateSource();
        using var cts = new CancellationTokenSource();
        var runner = new FakeProcessRunner().RespondThrowing(new OperationCanceledException(cts.Token));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => splitter.ProbeAsync(source, cts.Token));
    }

    [Fact]
    public async Task SplitAsync_Flac_ReencodesWithFullExpectedArguments()
    {
        string source = CreateSource();
        string output = OutputPath();
        var metadata = new TrackMetadata(
            TrackNumber: 3,
            TrackTotal: 12,
            Title: "Blue in Green",
            Performer: "Miles Davis",
            Album: "Kind of Blue",
            AlbumPerformer: "Miles Davis",
            Genre: "Jazz",
            Date: "1959");
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .RespondWithOutput(new ProcessResult(0, string.Empty, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(
            source,
            output,
            TimeSpan.FromSeconds(12.5),
            TimeSpan.FromSeconds(30),
            metadata,
            verifyIntegrity: false);

        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(FfprobePath, runner.Requests[0].FileName);
        ProcessRunRequest ffmpeg = runner.Requests[1];
        Assert.Equal(FfmpegPath, ffmpeg.FileName);
        string stagedOutput = ffmpeg.Arguments[^1];
        AssertStagedOutput(stagedOutput, output);
        string[] expected =
        [
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-ss", "12.500000",
            "-i", source,
            "-t", "17.500000",
            "-map", "0:a:0",
            "-c:a", "flac",
            "-metadata", "title=Blue in Green",
            "-metadata", "artist=Miles Davis",
            "-metadata", "album=Kind of Blue",
            "-metadata", "album_artist=Miles Davis",
            "-metadata", "track=03/12",
            "-metadata", "date=1959",
            "-metadata", "genre=Jazz",
            "-progress", "pipe:1",
            "-nostats",
            stagedOutput,
        ];
        Assert.Equal<string>(expected, ffmpeg.Arguments);
        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Theory]
    [InlineData("flac", "flac")]
    [InlineData("alac", "alac")]
    [InlineData("wavpack", "wavpack")]
    [InlineData("tta", "tta")]
    [InlineData("mp3", "copy")]
    [InlineData("mp2", "copy")]
    [InlineData("aac", "copy")]
    [InlineData("opus", "copy")]
    [InlineData("vorbis", "copy")]
    [InlineData("ac3", "copy")]
    [InlineData("eac3", "copy")]
    [InlineData("wmav1", "copy")]
    [InlineData("wmav2", "copy")]
    public async Task SplitAsync_CodecStrategy_SelectsExpectedEncoderOrCopy(string codec, string expectedMode)
    {
        (IReadOnlyList<string> args, _) = await SplitAndCaptureAsync(codec, TimeSpan.Zero, null, CreateMetadata());

        int modeIndex = IndexOf(args, "-c:a");
        Assert.True(modeIndex >= 0, "-c:a flag missing");
        Assert.Equal(expectedMode, args[modeIndex + 1]);

        int mapIndex = IndexOf(args, "-map");
        Assert.True(mapIndex >= 0, "-map flag missing");
        Assert.Equal("0:a:0", args[mapIndex + 1]);
    }

    [Fact]
    public async Task SplitAsync_Ape_DecodesSegmentEncodesWithMacAndWritesApeTag()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        string? tempWavPath = null;
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(request =>
            {
                tempWavPath = request.Arguments[^1];
                File.WriteAllBytes(tempWavPath, [0x00]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[1], FakeApeFileBytes());
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        bool verified = await splitter.SplitAsync(
            source,
            output,
            TimeSpan.FromSeconds(12.5),
            TimeSpan.FromSeconds(30),
            CreateMetadata(),
            verifyIntegrity: false);

        Assert.False(verified);
        Assert.Equal(3, runner.Requests.Count);
        Assert.Equal(FfprobePath, runner.Requests[0].FileName);

        ProcessRunRequest decode = runner.Requests[1];
        Assert.Equal(FfmpegPath, decode.FileName);
        string[] expectedDecode =
        [
            "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
            "-ss", "12.500000",
            "-t", "17.500000",
            "-i", source,
            "-map", "0:a:0",
            "-c:a", "pcm_s16le",
            "-f", "wav",
            tempWavPath!,
        ];
        Assert.Equal<string>(expectedDecode, decode.Arguments);

        ProcessRunRequest mac = runner.Requests[2];
        Assert.Equal(MacPath, mac.FileName);
        string stagedOutputPath = mac.Arguments[1];
        AssertStagedOutput(stagedOutputPath, output);
        string[] expectedMac = [tempWavPath!, stagedOutputPath, "-c2000"];
        Assert.Equal<string>(expectedMac, mac.Arguments);
        Assert.Equal(Encoding.Unicode, mac.OutputEncoding);

        Assert.True(File.Exists(output));
        Assert.False(File.Exists(stagedOutputPath));
        AssertNoStagedFiles();
        Assert.False(File.Exists(tempWavPath));
        byte[] written = File.ReadAllBytes(output);
        Assert.Equal("MAC "u8.ToArray(), written[..4]);
        string writtenText = Encoding.UTF8.GetString(written);
        Assert.Contains("APETAGEX", writtenText);
        Assert.Contains("Blue in Green", writtenText);
    }

    [Fact]
    public async Task IProcessRunner_FiveArgumentOverload_FallsBackToFourArgumentImplementation()
    {
        var runner = new FourArgumentProcessRunner();
        IProcessRunner processRunner = runner;

        ProcessResult result = await processRunner.RunAsync(
            "tool.exe",
            ["arg"],
            onStandardOutputLine: null,
            Encoding.Unicode,
            CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["arg"], runner.Arguments);
    }

    [Fact]
    public async Task SplitAsync_Ape_PreservesSourceCompressionLevel()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 4000);
        string output = OutputPath("track.ape");
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16, compressionLevel: 4000), string.Empty))
            .Respond(new ProcessResult(0, string.Empty, string.Empty))
            .Respond(request =>
            {
                int level = int.Parse(request.Arguments[^1][2..], System.Globalization.CultureInfo.InvariantCulture);
                File.WriteAllBytes(request.Arguments[1], FakeApeFileBytes(level));
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        await splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata(), verifyIntegrity: false);

        ProcessRunRequest mac = runner.Requests[2];
        string stagedOutputPath = mac.Arguments[1];
        AssertStagedOutput(stagedOutputPath, output);
        string[] expectedMac = [runner.Requests[1].Arguments[^1], stagedOutputPath, "-c4000"];
        Assert.Equal<string>(expectedMac, mac.Arguments);
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Ape24Bit_DecodesAndVerifiesWithPcmS24Le()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        byte[] payload = BuildPattern(44100 * 6, seed: 5);
        List<string> tempPaths = [];
        string? decodeTempPath = null;
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 24), string.Empty))
            .Respond(request =>
            {
                decodeTempPath = request.Arguments[^1];
                File.WriteAllBytes(decodeTempPath, [0x00]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[1], FakeApeFileBytes());
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request => DecodeResponse(request, tempPaths, payload))
            .Respond(request => DecodeResponse(request, tempPaths, payload));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        bool verified = await splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(2), CreateMetadata());

        Assert.True(verified);
        Assert.Equal(5, runner.Requests.Count);
        foreach (ProcessRunRequest decode in new[] { runner.Requests[1], runner.Requests[3], runner.Requests[4] })
        {
            Assert.Equal("pcm_s24le", decode.Arguments[IndexOf(decode.Arguments, "-c:a") + 1]);
        }

        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
        Assert.False(File.Exists(decodeTempPath));
        Assert.Equal(2, tempPaths.Count);
        Assert.All(tempPaths, path => Assert.False(File.Exists(path)));
    }

    [Fact]
    public async Task SplitAsync_Ape_DecodeFailure_ThrowsAndCleansUp()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(new ProcessResult(1, string.Empty, "bad ape data"));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Contains("Failed to decode the APE source", ex.Message);
        Assert.Contains("bad ape data", ex.Message);
        Assert.Equal(2, runner.Requests.Count);
        Assert.False(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Ape_MacFailure_DeletesStagedOutputAndThrowsWithStderr()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        string? tempWavPath = null;
        string? stagedOutputPath = null;
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(request =>
            {
                tempWavPath = request.Arguments[^1];
                File.WriteAllBytes(tempWavPath, [0x00]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request =>
            {
                stagedOutputPath = request.Arguments[1];
                File.WriteAllBytes(stagedOutputPath, [0x01]);
                return Task.FromResult(new ProcessResult(127, string.Empty, $"Cannot open '{stagedOutputPath}'"));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Contains("Monkey's Audio failed to encode", ex.Message);
        Assert.Contains("exit code 127", ex.Message);
        Assert.Contains($"Cannot open '{output}'", ex.Message);
        Assert.DoesNotContain(".cuesplit-", ex.Message);
        Assert.False(File.Exists(output));
        Assert.False(File.Exists(stagedOutputPath!));
        Assert.False(File.Exists(tempWavPath!));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Ape_MacStartFailure_WrapsInAudioSplitExceptionAndCleansUp()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(new ProcessResult(0, string.Empty, string.Empty))
            .RespondThrowing(new InvalidOperationException("no such file"));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Contains("Failed to run Monkey's Audio", ex.Message);
        Assert.Contains("no such file", ex.Message);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.False(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Ape_Cancellation_DeletesPartialOutputAndPropagates()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        string? tempWavPath = null;
        string? stagedOutputPath = null;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(request =>
            {
                tempWavPath = request.Arguments[^1];
                File.WriteAllBytes(tempWavPath, [0x00]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request =>
            {
                stagedOutputPath = request.Arguments[1];
                File.WriteAllBytes(stagedOutputPath, [0x01]);
                return Task.FromCanceled<ProcessResult>(cts.Token);
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => splitter.SplitAsync(
            source,
            output,
            TimeSpan.Zero,
            null,
            CreateMetadata(),
            cancellationToken: cts.Token));

        Assert.False(File.Exists(output));
        Assert.False(File.Exists(stagedOutputPath!));
        Assert.False(File.Exists(tempWavPath!));
        AssertNoStagedFiles();
        Assert.Equal(cts.Token, runner.Requests[2].CancellationToken);
    }

    [Fact]
    public async Task SplitAsync_Ape_PreexistingOutput_IsKeptWhenDecodeFails()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        byte[] previous = [0xDE, 0xAD, 0xBE, 0xEF];
        File.WriteAllBytes(output, previous);
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(new ProcessResult(1, string.Empty, "bad ape data"));
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Equal(previous, File.ReadAllBytes(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Ape_PreexistingOutput_IsKeptWhenMacFails()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        byte[] previous = [0xDE, 0xAD, 0xBE, 0xEF];
        File.WriteAllBytes(output, previous);
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(new ProcessResult(0, string.Empty, string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[1], [0x01]);
                return Task.FromResult(new ProcessResult(127, string.Empty, "encode failed"));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Equal(previous, File.ReadAllBytes(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Ape_OverwriteExisting_ReplacesOutput()
    {
        string source = CreateApeSource("album.ape", compressionLevel: 2000);
        string output = OutputPath("track.ape");
        File.WriteAllBytes(output, [0xDE, 0xAD]);
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("ape", bitsPerRawSample: 16), string.Empty))
            .Respond(new ProcessResult(0, string.Empty, string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[1], FakeApeFileBytes());
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner, MacPath);

        await splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata(), verifyIntegrity: false);

        byte[] written = File.ReadAllBytes(output);
        Assert.Equal("MAC "u8.ToArray(), written[..4]);
        Assert.Contains("APETAGEX", Encoding.UTF8.GetString(written));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_NonApe_PreexistingOutput_IsKeptWhenFfmpegFails()
    {
        string source = CreateSource();
        string output = OutputPath();
        byte[] previous = [0xDE, 0xAD, 0xBE, 0xEF];
        File.WriteAllBytes(output, previous);
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0xAA, 0xBB]);
                return Task.FromResult(new ProcessResult(1, string.Empty, "Conversion failed!"));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(5), CreateMetadata()));

        Assert.Equal(previous, File.ReadAllBytes(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Mp3Copy_OmitsDurationAndEmptyMetadata()
    {
        string source = CreateSource("album.mp3");
        string output = OutputPath("track01.mp3");
        var metadata = new TrackMetadata(0, 0, string.Empty, string.Empty, null, null, null, null);
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("mp3"), string.Empty))
            .RespondWithOutput(new ProcessResult(0, string.Empty, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, TimeSpan.Zero, null, metadata);

        string stagedOutput = runner.Requests[1].Arguments[^1];
        AssertStagedOutput(stagedOutput, output);
        string[] expected =
        [
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-ss", "0.000000",
            "-i", source,
            "-map", "0:a:0",
            "-c:a", "copy",
            "-progress", "pipe:1",
            "-nostats",
            stagedOutput,
        ];
        Assert.Equal<string>(expected, runner.Requests[1].Arguments);
        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Metadata_IncludesOnlyNonEmptyValues()
    {
        var metadata = new TrackMetadata(5, 9, "Song", "Artist", null, "   ", null, "2024");

        (IReadOnlyList<string> args, _) = await SplitAndCaptureAsync("flac", TimeSpan.Zero, null, metadata);

        Assert.Equal(4, args.Count(argument => argument == "-metadata"));
        Assert.Contains("title=Song", args);
        Assert.Contains("artist=Artist", args);
        Assert.Contains("track=05/09", args);
        Assert.Contains("date=2024", args);
        Assert.DoesNotContain(args, argument => argument.StartsWith("album=", StringComparison.Ordinal));
        Assert.DoesNotContain(args, argument => argument.StartsWith("album_artist=", StringComparison.Ordinal));
        Assert.DoesNotContain(args, argument => argument.StartsWith("genre=", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1, 12, "track=01/12")]
    [InlineData(3, 9, "track=03/09")]
    [InlineData(5, 0, "track=05")]
    [InlineData(100, 100, "track=100/100")]
    public async Task SplitAsync_TrackNumber_FormattedWithOptionalTotal(int trackNumber, int trackTotal, string expected)
    {
        var metadata = new TrackMetadata(trackNumber, trackTotal, string.Empty, string.Empty, null, null, null, null);

        (IReadOnlyList<string> args, _) = await SplitAndCaptureAsync("mp3", TimeSpan.Zero, null, metadata);

        int metadataIndex = IndexOf(args, "-metadata");
        Assert.True(metadataIndex >= 0, "-metadata flag missing");
        Assert.Equal(expected, args[metadataIndex + 1]);
        Assert.Equal(1, args.Count(argument => argument == "-metadata"));
    }

    [Fact]
    public async Task SplitAsync_StartAndEnd_FormattedWithDotDecimalAndClampedDuration()
    {
        (IReadOnlyList<string> args, _) = await SplitAndCaptureAsync(
            "flac",
            TimeSpan.FromSeconds(62.5),
            TimeSpan.FromSeconds(90.25),
            CreateMetadata());

        Assert.Equal("62.500000", args[IndexOf(args, "-ss") + 1]);
        Assert.Equal("27.750000", args[IndexOf(args, "-t") + 1]);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(10, 5)]
    public async Task SplitAsync_EndNotAfterStart_ThrowsWithoutRunningProcess(int startSeconds, int endSeconds)
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner();
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.SplitAsync(
            source,
            OutputPath(),
            TimeSpan.FromSeconds(startSeconds),
            TimeSpan.FromSeconds(endSeconds),
            CreateMetadata()));

        Assert.Contains("after track start", ex.Message);
        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task SplitAsync_NegativeStart_ThrowsArgumentOutOfRangeWithoutRunningProcess()
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner();
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => splitter.SplitAsync(
            source,
            OutputPath(),
            TimeSpan.FromSeconds(-1),
            null,
            CreateMetadata()));

        Assert.Empty(runner.Requests);
    }

    [Fact]
    public async Task SplitAsync_OutputEqualsSource_ThrowsWithoutRunningProcess()
    {
        string source = CreateSource();
        var runner = new FakeProcessRunner();
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() => splitter.SplitAsync(
            source,
            source,
            TimeSpan.Zero,
            null,
            CreateMetadata()));

        Assert.Contains("must differ from the source path", ex.Message);
        Assert.Empty(runner.Requests);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task SplitAsync_UnknownCodec_ThrowsAudioSplitException()
    {
        string source = CreateSource();
        string output = OutputPath();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("g723_1"), string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata()));

        Assert.Contains("Unsupported audio codec 'g723_1'", ex.Message);
        Assert.Contains(source, ex.Message);
        Assert.Single(runner.Requests);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task SplitAsync_Progress_ParsesOutTimeUsMsAndTimeString()
    {
        string source = CreateSource();
        string output = OutputPath();
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .RespondWithOutput(
                new ProcessResult(0, string.Empty, string.Empty),
                "out_time_us=1000000",
                "out_time_ms=2000000",
                "out_time=00:00:03.000000",
                "progress=continue",
                "progress=end");
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(4), CreateMetadata(), verifyIntegrity: false, progress: progress);

        double[] expected = [0.25, 0.5, 0.75, 1.0];
        Assert.Equal(expected, progress.Values);
    }

    [Fact]
    public async Task SplitAsync_Progress_ReportsCompletionOnSuccessfulExit()
    {
        string source = CreateSource();
        string output = OutputPath();
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .RespondWithOutput(new ProcessResult(0, string.Empty, string.Empty), "out_time_us=2500000");
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(10), CreateMetadata(), verifyIntegrity: false, progress: progress);

        double[] expected = [0.25, 1.0];
        Assert.Equal(expected, progress.Values);
    }

    [Fact]
    public async Task SplitAsync_Progress_ClampsToZeroAndOne()
    {
        string source = CreateSource();
        string output = OutputPath();
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .RespondWithOutput(
                new ProcessResult(0, string.Empty, string.Empty),
                "out_time_us=-500000",
                "out_time_us=12000000",
                "progress=end");
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(10), CreateMetadata(), verifyIntegrity: false, progress: progress);

        double[] expected = [0.0, 1.0];
        Assert.Equal(expected, progress.Values);
    }

    [Fact]
    public async Task SplitAsync_Progress_ToEndOfFile_ReportsOnlyOne()
    {
        string source = CreateSource();
        string output = OutputPath();
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .RespondWithOutput(
                new ProcessResult(0, string.Empty, string.Empty),
                "out_time_us=1000000",
                "out_time=00:00:01.000000",
                "progress=continue",
                "progress=end");
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, TimeSpan.FromSeconds(5), null, CreateMetadata(), verifyIntegrity: false, progress: progress);

        double[] expected = [1.0];
        Assert.Equal(expected, progress.Values);
    }

    [Fact]
    public async Task SplitAsync_Progress_ToEndOfFileWithoutProgressEnd_ReportsOneAtExit()
    {
        string source = CreateSource();
        string output = OutputPath();
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .RespondWithOutput(
                new ProcessResult(0, string.Empty, string.Empty),
                "out_time_us=1000000",
                "out_time=00:00:01.000000",
                "progress=continue");
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, TimeSpan.FromSeconds(5), null, CreateMetadata(), verifyIntegrity: false, progress: progress);

        double[] expected = [1.0];
        Assert.Equal(expected, progress.Values);
    }

    [Fact]
    public async Task SplitAsync_NonZeroExit_ThrowsWithStderrAndDeletesPartialOutput()
    {
        string source = CreateSource();
        byte[] originalSource = File.ReadAllBytes(source);
        string output = OutputPath();
        string? stagedOutput = null;
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                stagedOutput = request.Arguments[^1];
                File.WriteAllBytes(stagedOutput, [0xAA, 0xBB]);
                return Task.FromResult(new ProcessResult(1, string.Empty, "  Conversion failed!  \n"));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(5), CreateMetadata()));

        Assert.Contains("exit code 1", ex.Message);
        Assert.Contains("Conversion failed!", ex.Message);
        Assert.EndsWith("Conversion failed!", ex.Message);
        Assert.False(File.Exists(output));
        Assert.False(File.Exists(stagedOutput!));
        AssertNoStagedFiles();
        Assert.True(File.Exists(source));
        Assert.Equal(originalSource, File.ReadAllBytes(source));
        AssertStagedOutput(runner.Requests[1].Arguments[^1], output);
    }

    [Fact]
    public async Task SplitAsync_Success_WritesOutputAndLeavesSourceUntouched()
    {
        string source = CreateSource();
        byte[] originalSource = File.ReadAllBytes(source);
        string output = OutputPath();
        string? stagedOutput = null;
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                stagedOutput = request.Arguments[^1];
                AssertStagedOutput(stagedOutput, output);
                File.WriteAllBytes(stagedOutput, [0x10, 0x20, 0x30]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(5), CreateMetadata(), verifyIntegrity: false);

        byte[] expectedOutput = [0x10, 0x20, 0x30];
        Assert.Equal(expectedOutput, File.ReadAllBytes(output));
        Assert.False(File.Exists(stagedOutput!));
        Assert.Equal(originalSource, File.ReadAllBytes(source));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_VerifyDisabled_ReturnsFalseAndRunsNoVerification()
    {
        string source = CreateSource();
        string output = OutputPath();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0x01]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        bool verified = await splitter.SplitAsync(
            source,
            output,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(5),
            CreateMetadata(),
            verifyIntegrity: false);

        Assert.False(verified);
        Assert.Equal(2, runner.Requests.Count);
        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_StreamCopyCodec_ReturnsFalseWithoutVerification()
    {
        string source = CreateSource("album.mp3");
        string output = OutputPath("track.mp3");
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("mp3"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0x01]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        bool verified = await splitter.SplitAsync(source, output, TimeSpan.Zero, null, CreateMetadata());

        Assert.False(verified);
        Assert.Equal(2, runner.Requests.Count);
        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_FlacVerification_MatchingDecodes_ReturnsTrueAndDeletesTempFiles()
    {
        string source = CreateSource();
        string output = OutputPath();
        byte[] payload = BuildPattern(44100 * 4, seed: 7);
        List<string> tempPaths = [];
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0x01]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request => DecodeResponse(request, tempPaths, payload))
            .Respond(request => DecodeResponse(request, tempPaths, payload));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        bool verified = await splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(1), CreateMetadata());

        Assert.True(verified);
        Assert.True(File.Exists(output));
        Assert.Equal(4, runner.Requests.Count);

        // First decode reads the staged written track, second decodes the source segment with -ss/-t.
        IReadOnlyList<string> outputDecodeArgs = runner.Requests[2].Arguments;
        Assert.Equal(runner.Requests[1].Arguments[^1], outputDecodeArgs[IndexOf(outputDecodeArgs, "-i") + 1]);
        Assert.DoesNotContain("-ss", outputDecodeArgs);
        IReadOnlyList<string> sourceDecodeArgs = runner.Requests[3].Arguments;
        Assert.Equal(source, sourceDecodeArgs[IndexOf(sourceDecodeArgs, "-i") + 1]);
        Assert.Equal("0.000000", sourceDecodeArgs[IndexOf(sourceDecodeArgs, "-ss") + 1]);
        Assert.Equal("1.000000", sourceDecodeArgs[IndexOf(sourceDecodeArgs, "-t") + 1]);

        Assert.Equal(2, tempPaths.Count);
        Assert.All(tempPaths, path => Assert.False(File.Exists(path)));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Verification_ReportsVerifyingStage()
    {
        string source = CreateSource();
        string output = OutputPath();
        byte[] payload = BuildPattern(44100 * 4, seed: 9);
        List<string> tempPaths = [];
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0x01]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request => DecodeResponse(request, tempPaths, payload))
            .Respond(request => DecodeResponse(request, tempPaths, payload));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        bool verified = await splitter.SplitAsync(
            source,
            output,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1),
            CreateMetadata(),
            progress: progress);

        Assert.True(verified);
        Assert.Equal(TrackProgressStage.Splitting, progress.Reports[0].Stage);
        Assert.Contains(progress.Reports, r => r.Stage == TrackProgressStage.Splitting && r.Fraction == 1d);
        TrackProgress verifying = Assert.Single(progress.Reports, r => r.Stage == TrackProgressStage.Verifying);
        Assert.Equal(0d, verifying.Fraction);
        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_StreamCopy_DoesNotReportVerifyingStage()
    {
        string source = CreateSource("album.mp3");
        string output = OutputPath("track.mp3");
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("mp3"), string.Empty))
            .RespondWithOutput(new ProcessResult(0, string.Empty, string.Empty), "progress=end");
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        bool verified = await splitter.SplitAsync(
            source,
            output,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(1),
            CreateMetadata(),
            verifyIntegrity: true,
            progress: progress);

        Assert.False(verified);
        Assert.DoesNotContain(progress.Reports, r => r.Stage == TrackProgressStage.Verifying);
        Assert.Equal(TrackProgressStage.Splitting, progress.Reports[^1].Stage);
        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_FlacVerification_MismatchedDecodes_ThrowsAndDeletesOutput()
    {
        string source = CreateSource();
        string output = OutputPath();
        byte[] outputPayload = BuildPattern(44100 * 4, seed: 8);
        byte[] sourcePayload = (byte[])outputPayload.Clone();
        sourcePayload[^1] ^= 0xFF;
        List<string> tempPaths = [];
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0x01]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(request => DecodeResponse(request, tempPaths, outputPayload))
            .Respond(request => DecodeResponse(request, tempPaths, sourcePayload));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(1), CreateMetadata()));

        Assert.Contains("Integrity check failed", ex.Message);
        Assert.False(File.Exists(output));
        Assert.Equal(2, tempPaths.Count);
        Assert.All(tempPaths, path => Assert.False(File.Exists(path)));
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_FlacVerification_DecodeFailure_ThrowsIntegrityExceptionAndDeletesOutput()
    {
        string source = CreateSource();
        string output = OutputPath();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0x01]);
                return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
            })
            .Respond(new ProcessResult(1, string.Empty, "  decode boom  \n"));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(1), CreateMetadata()));

        Assert.Contains("Integrity check failed", ex.Message);
        Assert.Contains("decode boom", ex.Message);
        Assert.False(File.Exists(output));
        Assert.Equal(3, runner.Requests.Count);
        AssertNoStagedFiles();
    }

    [Fact]
    public async Task SplitAsync_Cancellation_DeletesPartialOutputAndPropagates()
    {
        string source = CreateSource();
        string output = OutputPath();
        using var cts = new CancellationTokenSource();
        var progress = new RecordingProgress();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .Respond(request =>
            {
                File.WriteAllBytes(request.Arguments[^1], [0x01]);
                request.OnStandardOutputLine?.Invoke("out_time_us=1000000");
                return Task.FromCanceled<ProcessResult>(new CancellationToken(canceled: true));
            });
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => splitter.SplitAsync(
            source,
            output,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(10),
            CreateMetadata(),
            progress: progress,
            cancellationToken: cts.Token));

        Assert.False(File.Exists(output));
        AssertNoStagedFiles();
        Assert.True(File.Exists(source));
        Assert.Equal(cts.Token, runner.Requests[1].CancellationToken);
        double[] expectedProgress = [0.1];
        Assert.Equal(expectedProgress, progress.Values);
    }

    [Fact]
    public async Task SplitAsync_FfmpegStartFailure_WrapsInAudioSplitExceptionAndCleansUp()
    {
        string source = CreateSource();
        string output = OutputPath();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson("flac"), string.Empty))
            .RespondThrowing(new InvalidOperationException("no such file"));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(() =>
            splitter.SplitAsync(source, output, TimeSpan.Zero, TimeSpan.FromSeconds(5), CreateMetadata()));

        Assert.Contains("Failed to run ffmpeg", ex.Message);
        Assert.Contains("no such file", ex.Message);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.False(File.Exists(output));
        Assert.True(File.Exists(source));
    }

    private static FfmpegAudioSplitter CreateSplitter(FakeProcessRunner runner) =>
        new(new FfmpegTools(FfmpegPath, FfprobePath), runner);

    private static FfmpegAudioSplitter CreateSplitter(FakeProcessRunner runner, string? macPath) =>
        new(new FfmpegTools(FfmpegPath, FfprobePath), runner, macPath);

    private static TrackMetadata CreateMetadata() =>
        new(
            TrackNumber: 3,
            TrackTotal: 12,
            Title: "Blue in Green",
            Performer: "Miles Davis",
            Album: "Kind of Blue",
            AlbumPerformer: "Miles Davis",
            Genre: "Jazz",
            Date: "1959");

    private static string ProbeJsonApeExtradata(string? extradata)
    {
        string extradataField = extradata is null ? string.Empty : $",\n      \"extradata\": \"{extradata}\"";
        return $$"""
        {
          "streams": [
            {
              "codec_name": "ape",
              "sample_rate": "44100",
              "channels": 2,
              "bits_per_raw_sample": "16"{{extradataField}},
              "duration": "100.000000"
            }
          ],
          "format": { "duration": "100.000000" }
        }
        """;
    }

    private static string ProbeJson(string codec, int bitsPerRawSample = 0, int compressionLevel = 2000)
    {
        string bitsLine = bitsPerRawSample > 0
            ? $",\n      \"bits_per_raw_sample\": \"{bitsPerRawSample}\""
            : string.Empty;
        string extradataLine = string.Empty;
        if (string.Equals(codec, "ape", StringComparison.OrdinalIgnoreCase))
        {
            byte low = (byte)(compressionLevel & 0xFF);
            byte high = (byte)((compressionLevel >> 8) & 0xFF);
            extradataLine = $",\n      \"extradata\": \"\\n00000000: 960f {low:x2}{high:x2} 0000                           ......\\n\"";
        }

        return $$"""
        {
          "streams": [
            {
              "codec_name": "{{codec}}",
              "sample_rate": "44100",
              "channels": 2{{bitsLine}}{{extradataLine}},
              "duration": "100.000000"
            }
          ],
          "format": { "duration": "100.000000" }
        }
        """;
    }

    private static int IndexOf(IReadOnlyList<string> arguments, string value)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            if (string.Equals(arguments[i], value, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private string CreateSource(string name = "album.flac")
    {
        string path = Path.Combine(_workspace.Root, name);
        File.WriteAllBytes(path, [0x01, 0x02, 0x03, 0x04]);
        return path;
    }

    private static void AssertStagedOutput(string stagedPath, string outputPath)
    {
        Assert.NotEqual(outputPath, stagedPath);
        Assert.Equal(Path.GetDirectoryName(outputPath), Path.GetDirectoryName(stagedPath));
        Assert.StartsWith(".cuesplit-", Path.GetFileName(stagedPath));
        Assert.EndsWith(Path.GetExtension(outputPath), stagedPath);
    }

    private void AssertNoStagedFiles() =>
        Assert.Empty(Directory.EnumerateFiles(_workspace.Root, ".cuesplit-*.tmp*"));

    private string CreateApeSource(string name, int compressionLevel)
    {
        string path = Path.Combine(_workspace.Root, name);
        File.WriteAllBytes(path, FakeApeFileBytes(compressionLevel));
        return path;
    }

    private static byte[] FakeApeFileBytes(int compressionLevel = 2000)
    {
        byte[] header = new byte[56];
        "MAC "u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(4), (ushort)3990);
        BitConverter.TryWriteBytes(header.AsSpan(52), (ushort)compressionLevel);
        return header;
    }

    private string OutputPath(string name = "track.flac") => Path.Combine(_workspace.Root, name);

    private static Task<ProcessResult> DecodeResponse(ProcessRunRequest request, ICollection<string> tempPaths, byte[] payload)
    {
        string wavPath = request.Arguments[^1];
        tempPaths.Add(wavPath);
        File.WriteAllBytes(wavPath, BuildPcm16Wav(payload));
        return Task.FromResult(new ProcessResult(0, string.Empty, string.Empty));
    }

    private static byte[] BuildPattern(int length, int seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++)
        {
            data[i] = (byte)((i * 31) + (seed * 13) + 3);
        }

        return data;
    }

    private static byte[] BuildPcm16Wav(byte[] pcm, int sampleRate = 44100, int channels = 2)
    {
        int blockAlign = channels * 2;
        using MemoryStream stream = new();
        using (BinaryWriter writer = new(stream))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + pcm.Length);
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(sampleRate);
            writer.Write(sampleRate * blockAlign);
            writer.Write((short)blockAlign);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(pcm.Length);
            writer.Write(pcm);
        }

        return stream.ToArray();
    }

    private async Task<(IReadOnlyList<string> FfmpegArguments, IReadOnlyList<ProcessRunRequest> Requests)> SplitAndCaptureAsync(
        string codec,
        TimeSpan start,
        TimeSpan? end,
        TrackMetadata metadata)
    {
        string source = CreateSource();
        string output = OutputPath();
        var runner = new FakeProcessRunner()
            .Respond(new ProcessResult(0, ProbeJson(codec), string.Empty))
            .RespondWithOutput(new ProcessResult(0, string.Empty, string.Empty));
        FfmpegAudioSplitter splitter = CreateSplitter(runner);

        await splitter.SplitAsync(source, output, start, end, metadata, verifyIntegrity: false);

        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(FfprobePath, runner.Requests[0].FileName);
        Assert.Equal(FfmpegPath, runner.Requests[1].FileName);
        AssertStagedOutput(runner.Requests[1].Arguments[^1], output);
        Assert.True(File.Exists(output));
        AssertNoStagedFiles();
        return (runner.Requests[1].Arguments, runner.Requests);
    }

    private sealed record ProcessRunRequest(
        string FileName,
        IReadOnlyList<string> Arguments,
        Action<string>? OnStandardOutputLine,
        Encoding? OutputEncoding,
        CancellationToken CancellationToken);

    private sealed class FakeProcessRunner : IProcessRunner
    {
        private readonly Queue<Func<ProcessRunRequest, Task<ProcessResult>>> _responses = new();

        public List<ProcessRunRequest> Requests { get; } = [];

        public FakeProcessRunner Respond(ProcessResult result, params string[] stdoutLines) =>
            Respond(request =>
            {
                foreach (string line in stdoutLines)
                {
                    request.OnStandardOutputLine?.Invoke(line);
                }

                return Task.FromResult(result);
            });

        /// <summary>Responds successfully and creates the output file (last argument) that staging expects.</summary>
        public FakeProcessRunner RespondWithOutput(ProcessResult result, params string[] stdoutLines) =>
            Respond(request =>
            {
                if (result.ExitCode == 0)
                {
                    File.WriteAllBytes(request.Arguments[^1], [0x01]);
                }

                foreach (string line in stdoutLines)
                {
                    request.OnStandardOutputLine?.Invoke(line);
                }

                return Task.FromResult(result);
            });

        public FakeProcessRunner Respond(Func<ProcessRunRequest, Task<ProcessResult>> response)
        {
            _responses.Enqueue(response);
            return this;
        }

        public FakeProcessRunner RespondThrowing(Exception exception) =>
            Respond(_ => Task.FromException<ProcessResult>(exception));

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onStandardOutputLine,
            CancellationToken cancellationToken) =>
            RunAsync(fileName, arguments, onStandardOutputLine, outputEncoding: null, cancellationToken: cancellationToken);

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onStandardOutputLine,
            Encoding? outputEncoding,
            CancellationToken cancellationToken)
        {
            var request = new ProcessRunRequest(fileName, arguments.ToArray(), onStandardOutputLine, outputEncoding, cancellationToken);
            Requests.Add(request);
            if (_responses.Count == 0)
            {
                throw new InvalidOperationException($"Unexpected process invocation: {fileName}");
            }

            return _responses.Dequeue()(request);
        }
    }

    private sealed class RecordingProgress : IProgress<TrackProgress>
    {
        public List<TrackProgress> Reports { get; } = [];

        public List<double> Values { get; } = [];

        public void Report(TrackProgress value)
        {
            Reports.Add(value);
            Values.Add(value.Fraction);
        }
    }

    private sealed class FourArgumentProcessRunner : IProcessRunner
    {
        public IReadOnlyList<string>? Arguments { get; private set; }

        public Task<ProcessResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            Action<string>? onStandardOutputLine,
            CancellationToken cancellationToken)
        {
            Arguments = arguments;
            return Task.FromResult(new ProcessResult(0, "ok", string.Empty));
        }
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "cuesplit-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
