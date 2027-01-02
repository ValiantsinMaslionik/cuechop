namespace CueChop.Cli.Tests;

/// <summary>
/// In-process end-to-end splits over real PCM WAV fixtures (no ffmpeg needed): files on disk,
/// progress and result lines, exit codes, overwrite, batch and quiet semantics.
/// </summary>
public sealed class CliSplitIntegrationTests : IDisposable
{
    private readonly TestFixtures.TempDirectory _temp = new();

    [Fact]
    public async Task Split_WritesVerifiedTracks()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string cue = Path.Combine(dir, "album.cue");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync([cue]);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(dir, "01 - First.wav")));
        Assert.True(File.Exists(Path.Combine(dir, "02 - Second.wav")));

        // Default pregap remove: track 1 covers 2 s–5 s = 3 s = 132300 samples = 264600 data bytes
        // plus the 44-byte header and the LIST INFO tag chunk.
        long firstLength = new FileInfo(Path.Combine(dir, "01 - First.wav")).Length;
        Assert.InRange(firstLength, 264_600L, 264_600L + 4096);

        Assert.Contains("[01/02] 01. First — splitting…", stdOut);
        Assert.Contains("[01/02] 01. First — verifying…", stdOut);
        Assert.Contains("[02/02] 02. Second — splitting…", stdOut);

        // Live phase lines stay plain; the final results table carries the ✓ for verified tracks.
        Assert.Contains("[01/02] 01. First — done", stdOut);
        Assert.Contains("[02/02] 02. Second — done", stdOut);
        Assert.Contains("— done ✓", stdOut);
        Assert.Contains($"Wrote 2 of 2 tracks to {Path.GetFullPath(dir)}", stdOut);
    }

    [Fact]
    public async Task Split_MultiTrack_PrintsPhaseChangeLinesPerTrack()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string cue = Path.Combine(dir, "album.cue");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync([cue]);

        Assert.Equal(0, exit);

        // Tracks are written in parallel, so the live lines interleave across tracks; each track
        // still prints exactly one splitting…, one verifying… and one plain done line, and the
        // results table adds one ✓ line per verified track.
        string[] lines = stdOut.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        Assert.Equal(2, lines.Count(line => line.Contains("— splitting…", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(line => line.Contains("— verifying…", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(line => line.EndsWith("— done", StringComparison.Ordinal)));
        Assert.Equal(2, lines.Count(line => line.EndsWith("— done ✓", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Parallel_ValidValue_SplitsSuccessfully()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string cue = Path.Combine(dir, "album.cue");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["--parallel", "2", cue]);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(dir, "01 - First.wav")));
        Assert.True(File.Exists(Path.Combine(dir, "02 - Second.wav")));
        Assert.Contains("Wrote 2 of 2 tracks", stdOut);
    }

    [Fact]
    public async Task Rerun_WithoutOverwrite_Exits1_WithOverwrite_Exits0()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string cue = Path.Combine(dir, "album.cue");

        (int firstExit, _, _) = await TestFixtures.RunCliAsync([cue]);
        Assert.Equal(0, firstExit);

        (int secondExit, _, string secondStdErr) = await TestFixtures.RunCliAsync([cue]);
        Assert.Equal(1, secondExit);
        Assert.Contains("already exists", secondStdErr);

        (int thirdExit, _, _) = await TestFixtures.RunCliAsync(["--overwrite", cue]);
        Assert.Equal(0, thirdExit);
    }

    [Fact]
    public async Task NoVerify_SkipsVerification()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string cue = Path.Combine(dir, "album.cue");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["--no-verify", cue]);

        Assert.Equal(0, exit);
        Assert.DoesNotContain("verifying…", stdOut);
        Assert.DoesNotContain("done ✓", stdOut);
        Assert.Contains("— done", stdOut);
        Assert.Contains("Wrote 2 of 2 tracks", stdOut);
    }

    [Fact]
    public async Task Quiet_SuppressesTrackLines_KeepsSummary()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string cue = Path.Combine(dir, "album.cue");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["-q", cue]);

        Assert.Equal(0, exit);
        Assert.DoesNotContain("splitting…", stdOut);
        Assert.DoesNotContain("verifying…", stdOut);
        Assert.DoesNotContain("done", stdOut);
        Assert.Contains("Wrote 2 of 2 tracks", stdOut);
    }

    [Fact]
    public async Task OutputDir_SingleCue_WritesThere()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string outDir = Path.Combine(_temp.Root, "out");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["-o", outDir, Path.Combine(dir, "album.cue")]);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(outDir, "01 - First.wav")));
        Assert.True(File.Exists(Path.Combine(outDir, "02 - Second.wav")));
        Assert.Equal(
            new[] { "album.cue", "album.wav" },
            Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains($"Wrote 2 of 2 tracks to {Path.GetFullPath(outDir)}", stdOut);
    }

    [Fact]
    public async Task Batch_TwoCues_EachSheetToItsOwnDirectory()
    {
        string dirA = TestFixtures.CreateAlbum(_temp.Root, "albumA");
        string dirB = TestFixtures.CreateAlbum(_temp.Root, "albumB");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(
            [Path.Combine(dirA, "albumA.cue"), Path.Combine(dirB, "albumB.cue")]);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(dirA, "01 - First.wav")));
        Assert.True(File.Exists(Path.Combine(dirA, "02 - Second.wav")));
        Assert.True(File.Exists(Path.Combine(dirB, "01 - First.wav")));
        Assert.True(File.Exists(Path.Combine(dirB, "02 - Second.wav")));
        Assert.Contains("Wrote 4 of 4 tracks from 2 cue sheets", stdOut);
    }

    [Fact]
    public async Task Batch_BadSheet_DoesNotStopTheRest()
    {
        string dirA = TestFixtures.CreateAlbum(_temp.Root, "albumA");
        string dirB = Path.Combine(_temp.Root, "albumB");
        Directory.CreateDirectory(dirB);
        string badCue = Path.Combine(dirB, "albumB.cue");
        File.WriteAllText(badCue, """
            FILE "albumB.wav" WAVE
              TRACK 01 AUDIO
                TITLE "No index"
            """);

        (int exit, _, string stdErr) = await TestFixtures.RunCliAsync(
            [Path.Combine(dirA, "albumA.cue"), badCue]);

        Assert.Equal(1, exit);
        Assert.True(File.Exists(Path.Combine(dirA, "01 - First.wav")));
        Assert.True(File.Exists(Path.Combine(dirA, "02 - Second.wav")));
        Assert.Contains("albumB.cue", stdErr);
        Assert.Contains("Line", stdErr);
    }

    public void Dispose() => _temp.Dispose();
}
