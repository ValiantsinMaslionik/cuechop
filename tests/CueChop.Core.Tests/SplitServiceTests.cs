using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using CueChop.Core.Audio;

namespace CueChop.Core.Tests;

public class SplitServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cuechop-svc-" + Guid.NewGuid().ToString("N"));

    public SplitServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private const string ThreeTrackCue = """
        REM GENRE "Progressive Rock"
        REM DATE 1973
        PERFORMER "Pink Floyd"
        TITLE "The Dark Side of the Moon"
        FILE "album.wav" WAVE
          TRACK 01 AUDIO
            TITLE "Speak to Me"
            INDEX 01 00:00:00
          TRACK 02 AUDIO
            TITLE "Breathe (In the Air)"
            INDEX 00 01:07:50
            INDEX 01 01:09:72
          TRACK 03 AUDIO
            TITLE "On the Run"
            INDEX 01 04:53:00
        """;

    private const string SixTrackCue = """
        FILE "album.wav" WAVE
          TRACK 01 AUDIO
            TITLE "One"
            INDEX 01 00:00:00
          TRACK 02 AUDIO
            TITLE "Two"
            INDEX 01 00:01:00
          TRACK 03 AUDIO
            TITLE "Three"
            INDEX 01 00:02:00
          TRACK 04 AUDIO
            TITLE "Four"
            INDEX 01 00:03:00
          TRACK 05 AUDIO
            TITLE "Five"
            INDEX 01 00:04:00
          TRACK 06 AUDIO
            TITLE "Six"
            INDEX 01 00:05:00
        """;

    [Fact]
    public async Task SplitAsync_WritesEveryTrack_ReportsProgressAndPassesMetadata()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        string outDir = Path.Combine(_root, "out");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(400));
        SplitService service = new([splitter]);
        RecordingProgress<SplitProgress> progress = new();

        SplitResult result = await service.SplitAsync(cuePath, new SplitOptions(outDir), progress);

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.SucceededCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(new[] { "01 - Speak to Me.wav", "02 - Breathe (In the Air).wav", "03 - On the Run.wav" }, result.Tracks.Select(t => Path.GetFileName(t.OutputPath)));
        Assert.All(result.Tracks, t => Assert.True(File.Exists(t.OutputPath)));
        Assert.Equal(Path.GetFullPath(outDir), Path.GetDirectoryName(result.Tracks[0].OutputPath));

        // Tracks are written in parallel, so the call order is not deterministic — compare in cue order.
        List<SplitCall> calls = splitter.CallsInOrder;
        Assert.Equal(3, calls.Count);
        SplitCall first = calls[0];
        Assert.Equal(Path.Combine(_root, "album.wav"), first.SourcePath);
        Assert.Equal(TimeSpan.Zero, first.Start);
        Assert.Equal(CueTime.Parse("01:09:72").ToTimeSpan(), first.End);
        Assert.Equal("Speak to Me", first.Metadata.Title);
        Assert.Equal("Pink Floyd", first.Metadata.Performer);
        Assert.Equal("The Dark Side of the Moon", first.Metadata.Album);
        Assert.Equal("Pink Floyd", first.Metadata.AlbumPerformer);
        Assert.Equal("Progressive Rock", first.Metadata.Genre);
        Assert.Equal("1973", first.Metadata.Date);
        Assert.Equal(1, first.Metadata.TrackNumber);
        Assert.Equal(3, first.Metadata.TrackTotal);

        SplitCall second = calls[1];
        Assert.Equal(CueTime.Parse("01:09:72").ToTimeSpan(), second.Start);
        Assert.Equal(CueTime.Parse("04:53:00").ToTimeSpan(), second.End);
        Assert.Equal(2, second.Metadata.TrackNumber);

        SplitCall third = calls[2];
        Assert.Null(third.End);

        // Every track reports Splitting(0) first and a terminal Done(1) last; the backend's
        // intermediate fractions (0.25/0.5/0.75) pass the throttle gate.
        Assert.NotEmpty(progress.Reports);
        Assert.Equal(3, progress.Reports.Count(p => p.Phase == SplitTrackPhase.Done));
        Assert.All(progress.Reports, p => Assert.Equal(3, p.TotalTracks));
        Assert.All(progress.Reports, p => Assert.Equal(p.Track.TrackNumber, p.TrackIndex + 1));

        foreach (IGrouping<int, SplitProgress> group in progress.Reports.GroupBy(p => p.TrackIndex).OrderBy(g => g.Key))
        {
            List<SplitProgress> reports = [.. group];
            Assert.Equal(SplitTrackPhase.Splitting, reports[0].Phase);
            Assert.Equal(0, reports[0].TrackFraction);
            SplitProgress last = reports[^1];
            Assert.Equal(SplitTrackPhase.Done, last.Phase);
            Assert.Equal(1, last.TrackFraction);
            Assert.True(last.Verified);
            Assert.Null(last.Error);
        }

        Assert.Contains(progress.Reports, p => p.TrackIndex == 0 && p.TrackFraction == 0.25);
        Assert.Contains(progress.Reports, p => p.TrackIndex == 1 && p.TrackFraction == 0.5);
    }

    [Fact]
    public async Task SplitAsync_SkipsNonAudioTracks()
    {
        const string cue = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Song"
                INDEX 01 00:00:00
              TRACK 02 MODE1/2352
                TITLE "Data"
                INDEX 01 01:00:00
              TRACK 03 AUDIO
                TITLE "Bonus"
                INDEX 01 02:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.wav");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(300));
        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.Equal(2, result.Tracks.Count);
        Assert.Equal(new[] { 1, 3 }, result.Tracks.Select(t => t.TrackNumber));
        Assert.Equal(new[] { 1, 3 }, splitter.CallsInOrder.Select(c => c.Metadata.TrackNumber));
        Assert.All(splitter.Calls, c => Assert.Equal(2, c.Metadata.TrackTotal));
        Assert.False(File.Exists(Path.Combine(_root, "out", "02 - Data.wav")));
    }

    [Fact]
    public async Task SplitAsync_TrackFailure_IsRecordedAndRunContinues()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(400))
        {
            FailOnTrack = trackNumber => trackNumber == 2 ? new AudioSplitException("boom on track 2") : null,
        };

        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.False(result.Succeeded);
        Assert.Equal(2, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(3, splitter.Calls.Count);

        SplitTrackResult failed = Assert.Single(result.Failures);
        Assert.Equal(2, failed.TrackNumber);
        Assert.False(failed.Succeeded);
        Assert.Equal("boom on track 2", failed.Error);
        Assert.Null(failed.Verified);
        Assert.False(File.Exists(failed.OutputPath));
    }

    [Fact]
    public async Task SplitAsync_VerifiedSplit_RecordsVerifiedTrue()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(400));

        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.True(result.Succeeded);
        Assert.All(result.Tracks, t => Assert.True(t.Verified));
        Assert.All(splitter.Calls, c => Assert.True(c.VerifyIntegrity));
    }

    [Fact]
    public async Task SplitAsync_VerificationSkipped_RecordsVerifiedNull()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(400)) { VerifyResult = false };

        SplitResult result = await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), VerifyIntegrity: false));

        Assert.True(result.Succeeded);
        Assert.All(result.Tracks, t => Assert.Null(t.Verified));
        Assert.All(splitter.Calls, c => Assert.False(c.VerifyIntegrity));
    }

    [Fact]
    public async Task SplitAsync_VerifyingPhase_IsReportedPerTrack()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(400)) { ReportVerifying = true };
        RecordingProgress<SplitProgress> progress = new();

        await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")), progress);

        List<SplitProgress> verifying = progress.Reports.Where(p => p.Phase == SplitTrackPhase.Verifying).ToList();
        Assert.Equal(3, verifying.Count);
        Assert.All(verifying, p =>
        {
            Assert.Equal(0, p.TrackFraction);
            Assert.Null(p.Error);
            Assert.Null(p.Verified);
        });

        // Per track, the Verifying report sits between the Splitting reports and the terminal Done.
        foreach (IGrouping<int, SplitProgress> group in progress.Reports.GroupBy(p => p.TrackIndex))
        {
            List<SplitTrackPhase> phases = [.. group.Select(p => p.Phase)];
            Assert.Equal(SplitTrackPhase.Splitting, phases[0]);
            Assert.Equal(SplitTrackPhase.Done, phases[^1]);
            Assert.Equal(1, phases.Count(p => p == SplitTrackPhase.Verifying));
            Assert.True(phases.FindIndex(p => p == SplitTrackPhase.Verifying) > phases.FindLastIndex(p => p == SplitTrackPhase.Splitting));
        }
    }

    [Fact]
    public async Task SplitAsync_PreCancelled_ThrowsWithoutWriting()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400));
        using CancellationTokenSource cts = new();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")), cancellationToken: cts.Token));

        Assert.Empty(splitter.Calls);
        Assert.False(Directory.Exists(Path.Combine(_root, "out")));
    }

    [Fact]
    public async Task SplitAsync_CancelledDuringFirstTrack_ThrowsAfterThatTrack()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        using CancellationTokenSource cts = new();
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400))
        {
            OnSplit = _ => cts.Cancel(),
        };

        // Degree 1 keeps the run deterministic: the cancel lands during the only running track.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SplitService([splitter]).SplitAsync(
                cuePath,
                new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: 1),
                cancellationToken: cts.Token));

        Assert.Single(splitter.Calls);
    }

    [Fact]
    public async Task SplitAsync_MissingCue_ThrowsFileNotFound()
    {
        FakeSplitter splitter = new(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => new SplitService([splitter]).SplitAsync(Path.Combine(_root, "nope.cue"), new SplitOptions(Path.Combine(_root, "out"))));
    }

    [Fact]
    public async Task SplitAsync_MalformedCue_ThrowsCueParseException()
    {
        string cuePath = CreateCue("bad.cue", "TRACK 01 AUDIO\n  TITLE \"No index\"\n");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<CueParseException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out"))));
    }

    [Fact]
    public async Task SplitAsync_MissingSourceAudio_ThrowsFileNotFound()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400));

        FileNotFoundException ex = await Assert.ThrowsAsync<FileNotFoundException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out"))));

        Assert.Contains("album.wav", ex.Message);
    }

    [Fact]
    public async Task SplitAsync_NoSplitterCanHandle_ThrowsAudioSplitExceptionMentioningFfmpeg()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400)) { CanHandleFunc = _ => false };

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out"))));

        Assert.Contains("ffmpeg", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(splitter.Calls);
    }

    [Fact]
    public async Task SplitAsync_ProbeFailure_Propagates()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400))
        {
            ProbeFunc = _ => throw new AudioSplitException("corrupt stream"),
        };

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out"))));

        Assert.Equal("corrupt stream", ex.Message);
        Assert.Empty(splitter.Calls);
    }

    [Fact]
    public async Task SplitAsync_UsesFirstSplitterThatCanHandle()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        FakeSplitter first = new(TimeSpan.FromSeconds(400)) { CanHandleFunc = _ => false };
        FakeSplitter second = new(TimeSpan.FromSeconds(400));

        SplitResult result = await new SplitService([first, second]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.True(result.Succeeded);
        Assert.Empty(first.Calls);
        Assert.Equal(3, second.Calls.Count);
    }

    [Fact]
    public async Task SplitAsync_TrackStartingPastEndOfAudio_ThrowsBeforeWriting()
    {
        const string cue = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Too late"
                INDEX 01 01:10:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(60));

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out"))));

        Assert.Contains("Track 01", ex.Message);
        Assert.Contains("starts at", ex.Message);
        Assert.Contains("past the end", ex.Message);
        Assert.Empty(splitter.Calls);
        Assert.False(Directory.Exists(Path.Combine(_root, "out")));
    }

    [Fact]
    public async Task SplitAsync_TrackEndingPastEndOfAudio_ThrowsBeforeWriting()
    {
        const string cue = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Long"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Too late"
                INDEX 01 00:50:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(30));

        AudioSplitException ex = await Assert.ThrowsAsync<AudioSplitException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out"))));

        Assert.Contains("Track 01", ex.Message);
        Assert.Contains("past the end", ex.Message);
        Assert.Empty(splitter.Calls);
    }

    [Fact]
    public async Task SplitAsync_ExistingOutputWithoutOverwrite_ThrowsBeforeWritingAnything()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        string outDir = Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        string existing = Path.Combine(outDir, "02 - Breathe (In the Air).wav");
        await File.WriteAllTextAsync(existing, "keep me");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(400));
        IOException ex = await Assert.ThrowsAsync<IOException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(outDir)));

        Assert.Contains("02 - Breathe (In the Air).wav", ex.Message);
        Assert.Empty(splitter.Calls);
        Assert.Equal("keep me", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task SplitAsync_ExistingOutputWithOverwrite_ReplacesIt()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        string outDir = Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        string existing = Path.Combine(outDir, "02 - Breathe (In the Air).wav");
        await File.WriteAllTextAsync(existing, "old");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(400));
        SplitResult result = await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(outDir, OverwriteExisting: true));

        Assert.True(result.Succeeded);
        Assert.Equal("track", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task SplitAsync_OutputPathEqualsSource_ThrowsInvalidOperation()
    {
        const string cue = """
            FILE "01 - Song.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Song"
                INDEX 01 00:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("01 - Song.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(60));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(_root, OverwriteExisting: true)));

        Assert.Empty(splitter.Calls);
    }

    [Fact]
    public async Task SplitAsync_MultipleFiles_ProbesEachOnceAndSplitsFromRightSource()
    {
        const string cue = """
            PERFORMER "Band"
            TITLE "Double Album"
            FILE "disc1.wav" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 01 00:01:00
            FILE "disc2.wav" WAVE
              TRACK 03 AUDIO
                TITLE "Three"
                INDEX 01 00:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("disc1.wav");
        CreateSource("disc2.wav");

        FakeSplitter splitter = new(TimeSpan.FromSeconds(100));
        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.True(result.Succeeded);
        List<SplitCall> calls = splitter.CallsInOrder;
        Assert.Equal(new[] { Path.Combine(_root, "disc1.wav"), Path.Combine(_root, "disc1.wav"), Path.Combine(_root, "disc2.wav") }, calls.Select(c => c.SourcePath));
        Assert.Equal(new[] { Path.Combine(_root, "disc1.wav"), Path.Combine(_root, "disc2.wav") }, splitter.ProbedPaths);
        Assert.Equal(TimeSpan.Zero, calls[2].Start);
        Assert.Equal(TimeSpan.FromSeconds(1), calls[0].End);
        Assert.Null(calls[1].End);
        Assert.Null(calls[2].End);
    }

    [Fact]
    public async Task SplitAsync_PregapModeAndTemplate_ArePassedThrough()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400));

        SplitResult result = await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), PregapHandling.PrependToNextTrack, "{track} {title}"));

        Assert.True(result.Succeeded);
        Assert.Equal(new[] { "1 Speak to Me.wav", "2 Breathe (In the Air).wav", "3 On the Run.wav" }, result.Tracks.Select(t => Path.GetFileName(t.OutputPath)));
        List<SplitCall> calls = splitter.CallsInOrder;
        Assert.Equal(CueTime.Parse("01:07:50").ToTimeSpan(), calls[1].Start);
        Assert.Equal(CueTime.Parse("01:07:50").ToTimeSpan(), calls[0].End);
    }

    [Fact]
    public async Task SplitAsync_NoAudioTracks_ReturnsEmptyResultWithoutProbing()
    {
        const string cue = """
            FILE "album.bin" BINARY
              TRACK 01 MODE1/2352
                INDEX 01 00:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.bin");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(100));

        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.Empty(result.Tracks);
        Assert.True(result.Succeeded);
        Assert.Empty(splitter.ProbedPaths);
        Assert.Empty(splitter.Calls);
    }

    [Fact]
    public async Task SplitAsync_TrackWithoutTitleOrPerformer_UsesFallbacks()
    {
        const string cue = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(10));

        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.Equal("Track 01", result.Tracks[0].Title);
        Assert.Equal("", splitter.Calls[0].Metadata.Performer);
        Assert.Null(splitter.Calls[0].Metadata.Album);
        Assert.Equal(Path.Combine(_root, "out", "01 - Track 01.wav"), result.Tracks[0].OutputPath);
    }

    [Fact]
    public async Task SplitAsync_MissingCueFields_FallsBackToSourceTags()
    {
        const string cue = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Cue Title"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 01 00:01:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.wav");

        Dictionary<string, string> sourceTags = new(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = "Source Title",
            ["artist"] = "Source Artist",
            ["album"] = "Source Album",
            ["album_artist"] = "Source Album Artist",
            ["genre"] = "Source Genre",
            ["date"] = "1999",
        };
        FakeSplitter splitter = new(TimeSpan.FromSeconds(100))
        {
            ProbeFunc = path => new AudioSourceInfo(Path.GetFullPath(path), 100 * 44100, 44100, 2, 16, "pcm_s16le")
            {
                Tags = sourceTags,
            },
        };

        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        Assert.True(result.Succeeded);
        Assert.Equal(2, splitter.Calls.Count);

        List<SplitCall> calls = splitter.CallsInOrder;
        TrackMetadata first = calls[0].Metadata;
        Assert.Equal("Cue Title", first.Title);
        Assert.Equal("Source Artist", first.Performer);
        Assert.Equal("Source Album", first.Album);
        Assert.Equal("Source Album Artist", first.AlbumPerformer);
        Assert.Equal("Source Genre", first.Genre);
        Assert.Equal("1999", first.Date);

        // The source has multiple tracks, so its TITLE tag cannot name individual tracks.
        TrackMetadata second = calls[1].Metadata;
        Assert.Equal("Track 02", second.Title);
        Assert.Equal("Source Album", second.Album);
    }

    [Fact]
    public async Task SplitAsync_CueMetadata_OverridesSourceTags()
    {
        const string cue = """
            REM GENRE "Cue Genre"
            REM DATE 2001
            PERFORMER "Cue Performer"
            TITLE "Cue Album"
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Cue Title"
                INDEX 01 00:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.wav");

        Dictionary<string, string> sourceTags = new(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = "Source Title",
            ["artist"] = "Source Artist",
            ["album"] = "Source Album",
            ["album_artist"] = "Source Album Artist",
            ["genre"] = "Source Genre",
            ["date"] = "1999",
        };
        FakeSplitter splitter = new(TimeSpan.FromSeconds(100))
        {
            ProbeFunc = path => new AudioSourceInfo(Path.GetFullPath(path), 100 * 44100, 44100, 2, 16, "pcm_s16le")
            {
                Tags = sourceTags,
            },
        };

        await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        TrackMetadata metadata = Assert.Single(splitter.Calls).Metadata;
        Assert.Equal("Cue Title", metadata.Title);
        Assert.Equal("Cue Performer", metadata.Performer);
        Assert.Equal("Cue Album", metadata.Album);
        Assert.Equal("Cue Performer", metadata.AlbumPerformer);
        Assert.Equal("Cue Genre", metadata.Genre);
        Assert.Equal("2001", metadata.Date);
    }

    [Fact]
    public async Task SplitAsync_SingleTrackSourceWithoutCueTitle_UsesSourceTitle()
    {
        const string cue = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        CreateSource("album.wav");

        Dictionary<string, string> sourceTags = new(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = "Original Title",
            ["artist"] = "Original Artist",
        };
        FakeSplitter splitter = new(TimeSpan.FromSeconds(10))
        {
            ProbeFunc = path => new AudioSourceInfo(Path.GetFullPath(path), 10 * 44100, 44100, 2, 16, "pcm_s16le")
            {
                Tags = sourceTags,
            },
        };

        SplitResult result = await new SplitService([splitter]).SplitAsync(cuePath, new SplitOptions(Path.Combine(_root, "out")));

        TrackMetadata metadata = Assert.Single(splitter.Calls).Metadata;
        Assert.Equal("Original Title", metadata.Title);
        Assert.Equal("Original Artist", metadata.Performer);
        Assert.Equal("Original Title", result.Tracks[0].Title);
    }

    [Fact]
    public async Task SplitAsync_MaxParallelTracks_RunsTracksConcurrentlyUpToTheDegree()
    {
        string cuePath = CreateCue("album.cue", SixTrackCue);
        CreateSource("album.wav");
        const int degree = 3;
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrencyProbeSplitter splitter = new(TimeSpan.FromMilliseconds(10), gate);

        Task<SplitResult> run = new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: degree));

        // All degree workers must be inside SplitAsync at the same time, gated on the shared task.
        await WaitUntilAsync(() => splitter.Entered >= degree);
        Assert.Equal(degree, splitter.MaxInFlight);

        gate.SetResult();
        SplitResult result = await run;

        Assert.True(result.Succeeded);
        Assert.Equal(6, result.Tracks.Count);
        Assert.Equal(degree, splitter.MaxInFlight);
    }

    [Fact]
    public async Task SplitAsync_MaxParallelTracksOne_RunsStrictlySequentially()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        ConcurrencyProbeSplitter splitter = new(TimeSpan.FromMilliseconds(20));

        SplitResult result = await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: 1));

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.Tracks.Count);
        Assert.Equal(1, splitter.MaxInFlight);
    }

    [Fact]
    public async Task SplitAsync_InvertedFinishOrder_ResultsStayInCueOrder()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        InvertedDelaySplitter splitter = new(TimeSpan.FromMilliseconds(50));

        SplitResult result = await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: 3));

        // The last track finished first; the results must still be in cue order.
        Assert.Equal(new[] { 3, 2, 1 }, splitter.CompletionOrder);
        Assert.Equal(new[] { 1, 2, 3 }, result.Tracks.Select(t => t.TrackNumber));
        Assert.Equal(
            new[] { "01 - Speak to Me.wav", "02 - Breathe (In the Air).wav", "03 - On the Run.wav" },
            result.Tracks.Select(t => Path.GetFileName(t.OutputPath)));
    }

    [Fact]
    public async Task SplitAsync_ProgressContract_EmitsPerTrackSequenceWithOneTerminalReport()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400)) { ReportVerifying = true };
        RecordingProgress<SplitProgress> progress = new();

        SplitResult result = await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: 3),
            progress);

        Assert.True(result.Succeeded);

        // TrackIndex is the stable 0-based row key and matches the plan position.
        Assert.All(progress.Reports, p => Assert.Equal(p.Track.TrackNumber, p.TrackIndex + 1));

        // Every track emits Splitting first and exactly one terminal Done last; no events after the run.
        foreach (IGrouping<int, SplitProgress> group in progress.Reports.GroupBy(p => p.TrackIndex).OrderBy(g => g.Key))
        {
            List<SplitProgress> reports = [.. group];
            List<SplitTrackPhase> phases = [.. reports.Select(p => p.Phase)];
            Assert.Equal(SplitTrackPhase.Splitting, phases[0]);
            Assert.Equal(0, reports[0].TrackFraction);
            Assert.Equal(SplitTrackPhase.Done, phases[^1]);
            Assert.Equal(1, phases.Count(p => p is SplitTrackPhase.Done or SplitTrackPhase.Failed));
            Assert.Equal(1, reports[^1].TrackFraction);
            Assert.True(reports[^1].Verified);

            // Phase order is monotone: all Splitting, then all Verifying, then the terminal Done.
            int lastSplitting = phases.FindLastIndex(p => p == SplitTrackPhase.Splitting);
            int firstVerifying = phases.FindIndex(p => p == SplitTrackPhase.Verifying);
            Assert.True(firstVerifying > lastSplitting);
            Assert.All(reports.Where(p => p.Phase == SplitTrackPhase.Verifying), p => Assert.Equal(0, p.TrackFraction));
        }
    }

    [Fact]
    public async Task SplitAsync_TrackFailsUnderParallelism_OthersCompleteAndOrderPreserved()
    {
        string cuePath = CreateCue("album.cue", SixTrackCue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400))
        {
            FailOnTrack = trackNumber => trackNumber == 3 ? new AudioSplitException("boom on track 3") : null,
        };
        RecordingProgress<SplitProgress> progress = new();

        SplitResult result = await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: 3),
            progress);

        Assert.False(result.Succeeded);
        Assert.Equal(5, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, result.Tracks.Select(t => t.TrackNumber));

        SplitTrackResult failed = Assert.Single(result.Failures);
        Assert.Equal(3, failed.TrackNumber);
        Assert.Equal("boom on track 3", failed.Error);
        Assert.Null(failed.Verified);

        SplitProgress failedReport = Assert.Single(progress.Reports, p => p.Phase == SplitTrackPhase.Failed);
        Assert.Equal(2, failedReport.TrackIndex);
        Assert.Equal("boom on track 3", failedReport.Error);
        Assert.Equal(1, failedReport.TrackFraction);
        Assert.Equal(5, progress.Reports.Count(p => p.Phase == SplitTrackPhase.Done));
    }

    [Fact]
    public async Task SplitAsync_CancelledMidRun_ThrowsAndQueuedTracksNeverStart()
    {
        string cuePath = CreateCue("album.cue", SixTrackCue);
        CreateSource("album.wav");
        const int degree = 2;
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrencyProbeSplitter splitter = new(TimeSpan.FromMilliseconds(10), gate);
        using CancellationTokenSource cts = new();

        Task<SplitResult> run = new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: degree),
            cancellationToken: cts.Token);

        await WaitUntilAsync(() => splitter.Entered >= degree);
        cts.Cancel();
        gate.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        // Only the in-flight workers ran; the queued tracks never reached the splitter.
        Assert.Equal(degree, splitter.Entered);
    }

    [Fact]
    public async Task SplitAsync_ThrottleGate_SwallowsSubGateFractionSteps()
    {
        string cuePath = CreateCue("album.cue", ThreeTrackCue);
        CreateSource("album.wav");
        FakeSplitter splitter = new(TimeSpan.FromSeconds(400)) { TinySteps = true };
        RecordingProgress<SplitProgress> progress = new();

        await new SplitService([splitter]).SplitAsync(
            cuePath,
            new SplitOptions(Path.Combine(_root, "out"), MaxParallelTracks: 1),
            progress);

        // Each track emits 19 sub-gate steps (0.001..0.019) that must all be swallowed; only the
        // service's Splitting(0), the backend's final Splitting(1) (a ≥0.02 step) and the terminal
        // Done(1) reach the consumer. Phase changes always pass — covered by the Verifying tests.
        Assert.Equal(9, progress.Reports.Count);
        foreach (IGrouping<int, SplitProgress> group in progress.Reports.GroupBy(p => p.TrackIndex))
        {
            List<SplitProgress> reports = [.. group];
            Assert.Equal(3, reports.Count);
            Assert.Equal(SplitTrackPhase.Splitting, reports[0].Phase);
            Assert.Equal(0, reports[0].TrackFraction);
            Assert.Equal(SplitTrackPhase.Splitting, reports[1].Phase);
            Assert.Equal(1, reports[1].TrackFraction);
            Assert.Equal(SplitTrackPhase.Done, reports[2].Phase);
            Assert.Equal(1, reports[2].TrackFraction);
        }
    }

    [Fact]
    public async Task SplitAsync_RealWav_WithInfoTags_FallsBackToSourceTags()
    {
        const int sampleRate = 8000;
        short[] samples = Enumerable.Range(0, sampleRate).Select(i => (short)(i - 4000)).ToArray();
        string sourcePath = Path.Combine(_root, "album.wav");
        WritePcm16Wav(
            sourcePath,
            sampleRate,
            samples,
            [
                ("INAM", "Source Title"),
                ("IART", "Source Artist"),
                ("IPRD", "Source Album"),
                ("ICRD", "1998"),
                ("IGNR", "Ambient"),
                ("IPRT", "05/10"),
            ]);

        const string cue = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Track One"
                INDEX 01 00:00:00
            """;
        string cuePath = CreateCue("album.cue", cue);
        string outDir = Path.Combine(_root, "out-info");
        byte[] sourceBefore = File.ReadAllBytes(sourcePath);
        PcmAudioSplitter pcm = new();

        SplitResult result = await new SplitService([pcm]).SplitAsync(cuePath, new SplitOptions(outDir));

        Assert.True(result.Succeeded);
        string output = Path.Combine(outDir, "01 - Track One.wav");
        Assert.Equal(output, result.Tracks[0].OutputPath);
        AudioSourceInfo info = await pcm.ProbeAsync(output);
        Assert.Equal("Track One", info.Tags["title"]);
        Assert.Equal("Source Artist", info.Tags["artist"]);
        Assert.Equal("Source Album", info.Tags["album"]);
        Assert.Equal("1998", info.Tags["date"]);
        Assert.Equal("Ambient", info.Tags["genre"]);
        Assert.Equal("01/01", info.Tags["track"]);
        Assert.Equal(sourceBefore, File.ReadAllBytes(sourcePath));
    }

    [Fact]
    public async Task SplitAsync_RealWav_WithPcmSplitter_WritesSampleExactTracks()
    {
        const int sampleRate = 8000;
        const int totalFrames = 8000;
        short[] samples = Enumerable.Range(0, totalFrames).Select(i => (short)(i - 4000)).ToArray();
        string sourcePath = Path.Combine(_root, "album.wav");
        WritePcm16Wav(sourcePath, sampleRate, samples);

        // 00:00:24 = frame 24 of 75 per second = 0.32 s = 2560 samples at 8000 Hz.
        const string cue = """
            PERFORMER "Test Artist"
            TITLE "Integration"
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "First"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Second"
                INDEX 01 00:00:24
            """;
        string cuePath = CreateCue("album.cue", cue);
        string outDir = Path.Combine(_root, "out");
        byte[] sourceBefore = File.ReadAllBytes(sourcePath);
        PcmAudioSplitter pcm = new();

        SplitResult result = await new SplitService([pcm]).SplitAsync(cuePath, new SplitOptions(outDir));

        Assert.True(result.Succeeded);
        string first = Path.Combine(outDir, "01 - First.wav");
        string second = Path.Combine(outDir, "02 - Second.wav");
        Assert.Equal(new[] { first, second }, result.Tracks.Select(t => t.OutputPath));
        Assert.All(result.Tracks, t => Assert.True(t.Verified));

        AudioSourceInfo firstInfo = await pcm.ProbeAsync(first);
        AudioSourceInfo secondInfo = await pcm.ProbeAsync(second);
        Assert.Equal(2560, firstInfo.TotalSamples);
        Assert.Equal(totalFrames - 2560, secondInfo.TotalSamples);
        Assert.Equal(sampleRate, firstInfo.SampleRate);
        Assert.Equal(1, firstInfo.Channels);

        short[] firstSamples = ReadPcm16Samples(first);
        short[] secondSamples = ReadPcm16Samples(second);
        Assert.Equal(samples[..2560], firstSamples);
        Assert.Equal(samples[2560..], secondSamples);
        Assert.Equal(sourceBefore, File.ReadAllBytes(sourcePath));
    }

    private static void WritePcm16Wav(
        string path,
        int sampleRate,
        short[] samples,
        (string Id, string Value)[]? infoEntries = null)
    {
        int dataBytes = samples.Length * 2;
        byte[] infoPayload = infoEntries is null ? [] : BuildInfoPayload(infoEntries);
        int infoChunkBytes = infoPayload.Length == 0 ? 0 : 8 + infoPayload.Length;
        using FileStream stream = File.Create(path);
        using BinaryWriter writer = new(stream);

        writer.Write("RIFF"u8);
        writer.Write(4 + (8 + 16) + infoChunkBytes + (8 + dataBytes));
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        if (infoPayload.Length > 0)
        {
            writer.Write("LIST"u8);
            writer.Write(infoPayload.Length);
            writer.Write(infoPayload);
        }

        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (short sample in samples)
        {
            writer.Write(sample);
        }
    }

    private static byte[] BuildInfoPayload((string Id, string Value)[] entries)
    {
        using MemoryStream payload = new();
        payload.Write("INFO"u8);
        Span<byte> size = stackalloc byte[4];
        foreach ((string id, string value) in entries)
        {
            byte[] text = Encoding.UTF8.GetBytes(value);
            payload.Write(Encoding.ASCII.GetBytes(id));
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(text.Length + 1));
            payload.Write(size);
            payload.Write(text);
            payload.WriteByte(0);
            if (((text.Length + 1) & 1) != 0)
            {
                payload.WriteByte(0);
            }
        }

        return payload.ToArray();
    }

    private static short[] ReadPcm16Samples(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            string id = Encoding.ASCII.GetString(bytes, pos, 4);
            int size = BitConverter.ToInt32(bytes, pos + 4);
            int dataStart = pos + 8;
            if (id == "data")
            {
                short[] samples = new short[size / 2];
                Buffer.BlockCopy(bytes, dataStart, samples, 0, size);
                return samples;
            }

            pos = dataStart + size + (size & 1);
        }

        throw new InvalidOperationException($"No data chunk in '{path}'.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(10);
        }
    }

    private string CreateCue(string fileName, string content)
    {
        string path = Path.Combine(_root, fileName);
        File.WriteAllText(path, content.Replace("\r\n", "\n"));
        return path;
    }

    private void CreateSource(string fileName) => File.WriteAllText(Path.Combine(_root, fileName), "source-audio");

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        private readonly object _sync = new();
        private readonly List<T> _reports = [];

        /// <summary>Snapshot of the reports received so far.</summary>
        public List<T> Reports
        {
            get
            {
                lock (_sync)
                {
                    return [.. _reports];
                }
            }
        }

        public void Report(T value)
        {
            lock (_sync)
            {
                _reports.Add(value);
            }
        }
    }

    private sealed record SplitCall(
        string SourcePath,
        string OutputPath,
        TimeSpan Start,
        TimeSpan? End,
        TrackMetadata Metadata,
        bool VerifyIntegrity,
        IReadOnlyList<double> ProgressValues);

    private sealed class FakeSplitter(TimeSpan duration) : IAudioSplitter
    {
        private readonly object _sync = new();
        private readonly List<SplitCall> _calls = [];

        public Func<string, bool> CanHandleFunc { get; init; } = _ => true;

        public Func<string, AudioSourceInfo>? ProbeFunc { get; init; }

        public Func<int, Exception?>? FailOnTrack { get; init; }

        public Action<SplitCall>? OnSplit { get; init; }

        /// <summary>Value returned by <see cref="SplitAsync"/>; <see langword="null"/> mirrors <c>verifyIntegrity</c>.</summary>
        public bool? VerifyResult { get; init; }

        /// <summary>When set, reports the verifying stage after the split fraction reaches 0.75.</summary>
        public bool ReportVerifying { get; init; }

        /// <summary>When set, reports 19 sub-gate fraction steps (0.001..0.019) instead of 0.25/0.5/0.75.</summary>
        public bool TinySteps { get; init; }

        public List<string> ProbedPaths { get; } = [];

        /// <summary>Calls in arrival order; only safe to read after the run finished.</summary>
        public List<SplitCall> Calls
        {
            get
            {
                lock (_sync)
                {
                    return [.. _calls];
                }
            }
        }

        /// <summary>Calls ordered by cue track number — the deterministic view under parallelism.</summary>
        public List<SplitCall> CallsInOrder
        {
            get
            {
                lock (_sync)
                {
                    return [.. _calls.OrderBy(c => c.Metadata.TrackNumber)];
                }
            }
        }

        public bool CanHandle(string filePath) => CanHandleFunc(filePath);

        public Task<AudioSourceInfo> ProbeAsync(string filePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProbedPaths.Add(filePath);

            if (ProbeFunc is not null)
            {
                return Task.FromResult(ProbeFunc(filePath));
            }

            return Task.FromResult(new AudioSourceInfo(
                Path.GetFullPath(filePath),
                (long)(duration.TotalSeconds * 44100),
                44100,
                2,
                16,
                "pcm_s16le"));
        }

        public Task<bool> SplitAsync(
            string sourcePath,
            string outputPath,
            TimeSpan start,
            TimeSpan? end,
            TrackMetadata metadata,
            bool verifyIntegrity = true,
            IProgress<TrackProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            List<double> values = [];
            void Report(double value)
            {
                values.Add(value);
                progress?.Report(new TrackProgress(TrackProgressStage.Splitting, value));
            }

            SplitCall call = new(sourcePath, outputPath, start, end, metadata, verifyIntegrity, values);
            lock (_sync)
            {
                _calls.Add(call);
            }

            if (TinySteps)
            {
                // 19 sub-gate steps (all within 0.02 of the initial 0): the throttle must swallow them.
                for (double step = 0.001; step < 0.02; step += 0.001)
                {
                    Report(step);
                }
            }
            else
            {
                Report(0.25);
                Report(0.5);
                Report(0.75);
            }

            Report(1);
            if (ReportVerifying)
            {
                progress?.Report(new TrackProgress(TrackProgressStage.Verifying, 0));
            }

            OnSplit?.Invoke(call);

            Exception? failure = FailOnTrack?.Invoke(metadata.TrackNumber);
            if (failure is not null)
            {
                File.WriteAllText(outputPath, "partial");
                File.Delete(outputPath);
                throw failure;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllText(outputPath, "track");
            return Task.FromResult(VerifyResult ?? verifyIntegrity);
        }
    }

    /// <summary>Fake that records the maximum number of concurrent <see cref="SplitAsync"/> calls, optionally gating each call on a shared task.</summary>
    private sealed class ConcurrencyProbeSplitter(TimeSpan delay, TaskCompletionSource? gate = null) : IAudioSplitter
    {
        private readonly object _sync = new();
        private int _inFlight;
        private int _maxInFlight;
        private int _entered;

        public int Entered => Volatile.Read(ref _entered);

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public bool CanHandle(string filePath) => true;

        public Task<AudioSourceInfo> ProbeAsync(string filePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AudioSourceInfo(
                Path.GetFullPath(filePath),
                400 * 44100,
                44100,
                2,
                16,
                "pcm_s16le"));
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
            lock (_sync)
            {
                _entered++;
                _inFlight++;
                _maxInFlight = Math.Max(_maxInFlight, _inFlight);
            }

            try
            {
                if (gate is not null)
                {
                    await gate.Task.WaitAsync(cancellationToken);
                }
                else
                {
                    await Task.Delay(delay, cancellationToken);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                await File.WriteAllTextAsync(outputPath, "track", cancellationToken);
                return true;
            }
            finally
            {
                lock (_sync)
                {
                    _inFlight--;
                }
            }
        }
    }

    /// <summary>Fake whose later tracks finish first, to prove results stay in cue order.</summary>
    private sealed class InvertedDelaySplitter(TimeSpan step) : IAudioSplitter
    {
        private readonly object _sync = new();
        private readonly List<int> _completionOrder = [];

        /// <summary>Track numbers in the order their <see cref="SplitAsync"/> calls finished.</summary>
        public List<int> CompletionOrder
        {
            get
            {
                lock (_sync)
                {
                    return [.. _completionOrder];
                }
            }
        }

        public bool CanHandle(string filePath) => true;

        public Task<AudioSourceInfo> ProbeAsync(string filePath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AudioSourceInfo(
                Path.GetFullPath(filePath),
                400 * 44100,
                44100,
                2,
                16,
                "pcm_s16le"));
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
            // Track 1 waits the longest, the last track finishes first.
            await Task.Delay(TimeSpan.FromTicks(step.Ticks * (metadata.TrackTotal - metadata.TrackNumber + 1)), cancellationToken);

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            await File.WriteAllTextAsync(outputPath, "track", cancellationToken);

            lock (_sync)
            {
                _completionOrder.Add(metadata.TrackNumber);
            }

            return true;
        }
    }
}
