using System.Globalization;

namespace CueChop.Cli.Tests;

/// <summary>
/// Argument mapping, defaults, <c>--list</c>, <c>--pregap</c>, usage errors and exit codes.
/// Driven through <c>--list</c> and parse-level runs, so no ffmpeg is needed.
/// </summary>
public sealed class CliRunnerTests : IDisposable
{
    private readonly TestFixtures.TempDirectory _temp = new();

    [Fact]
    public async Task List_PrintsTrackTable_AndWritesNothing()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");
        string cue = Path.Combine(dir, "album.cue");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["--list", cue]);

        Assert.Equal(0, exit);
        Assert.Contains($"== {cue} ==", stdOut);

        // Default pregap is remove: track 1 starts at its INDEX 01 (2 s) and ends at track 2's
        // INDEX 00 (5 s); the last track runs to the end (—). Default template: {track:00} - {title}.
        Assert.Contains("01  00:00:02.000  00:00:05.000  01 - First.wav", stdOut);
        Assert.Contains("02  00:00:07.000  —  02 - Second.wav", stdOut);

        // A dry run leaves the folder untouched.
        Assert.Equal(
            new[] { "album.cue", "album.wav" },
            Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task List_Batch_PrintsHeaderPerSheet()
    {
        string dirA = TestFixtures.CreateAlbum(_temp.Root, "albumA");
        string dirB = TestFixtures.CreateAlbum(_temp.Root, "albumB");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(
            ["--list", Path.Combine(dirA, "albumA.cue"), Path.Combine(dirB, "albumB.cue")]);

        Assert.Equal(0, exit);
        Assert.Contains($"== {Path.Combine(dirA, "albumA.cue")} ==", stdOut);
        Assert.Contains($"== {Path.Combine(dirB, "albumB.cue")} ==", stdOut);
    }

    [Fact]
    public async Task Template_Option_ChangesOutputNames()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["--list", "-t", "{title} ({track:00})", Path.Combine(dir, "album.cue")]);

        Assert.Equal(0, exit);
        Assert.Contains("First (01).wav", stdOut);
        Assert.Contains("Second (02).wav", stdOut);
    }

    [Fact]
    public async Task Pregap_Append_JoinsPregapToPreviousTrack()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["--list", "--pregap", "append", Path.Combine(dir, "album.cue")]);

        Assert.Equal(0, exit);

        // Track 1 ends at the next INDEX 01 (7 s); the pregap audio belongs to it.
        Assert.Contains("01  00:00:02.000  00:00:07.000  01 - First.wav", stdOut);
        Assert.Contains("02  00:00:07.000  —  02 - Second.wav", stdOut);
    }

    [Fact]
    public async Task Pregap_Prepend_JoinsPregapToNextTrack()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");

        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["--list", "--pregap", "prepend", Path.Combine(dir, "album.cue")]);

        Assert.Equal(0, exit);

        // Track 1 starts at its own INDEX 00 (0 s); track 2 starts at its INDEX 00 (5 s).
        Assert.Contains("01  00:00:00.000  00:00:05.000  01 - First.wav", stdOut);
        Assert.Contains("02  00:00:05.000  —  02 - Second.wav", stdOut);
    }

    [Fact]
    public async Task Pregap_InvalidValue_UsageError()
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");

        (int exit, _, string stdErr) = await TestFixtures.RunCliAsync(["--list", "--pregap", "sideways", Path.Combine(dir, "album.cue")]);

        Assert.Equal(2, exit);
        Assert.Contains("append, prepend, remove", stdErr);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Parallel_BelowOne_UsageError(int value)
    {
        string dir = TestFixtures.CreateAlbum(_temp.Root, "album");

        (int exit, _, string stdErr) = await TestFixtures.RunCliAsync(
            ["--list", "--parallel", value.ToString(CultureInfo.InvariantCulture), Path.Combine(dir, "album.cue")]);

        Assert.Equal(2, exit);
        Assert.Contains("--parallel", stdErr);
        Assert.Contains("1 or greater", stdErr);
    }

    [Fact]
    public async Task OutputDir_WithTwoCues_UsageError()
    {
        string dirA = TestFixtures.CreateAlbum(_temp.Root, "albumA");
        string dirB = TestFixtures.CreateAlbum(_temp.Root, "albumB");

        (int exit, _, string stdErr) = await TestFixtures.RunCliAsync(
            ["-o", Path.Combine(_temp.Root, "out"), Path.Combine(dirA, "albumA.cue"), Path.Combine(dirB, "albumB.cue")]);

        Assert.Equal(2, exit);
        Assert.Contains("-o", stdErr);
        Assert.False(Directory.Exists(Path.Combine(_temp.Root, "out")));
    }

    [Fact]
    public async Task MalformedCue_Exit2_StderrCarriesLineNumber()
    {
        string dir = Path.Combine(_temp.Root, "bad");
        Directory.CreateDirectory(dir);
        string cue = Path.Combine(dir, "bad.cue");
        File.WriteAllText(cue, """
            FILE "bad.wav" WAVE
              TRACK 01 AUDIO
                TITLE "No index"
            """);

        (int exit, _, string stdErr) = await TestFixtures.RunCliAsync([cue]);

        Assert.Equal(2, exit);
        Assert.Contains("Line", stdErr);
    }

    [Fact]
    public async Task MissingCue_Exit1()
    {
        (int exit, _, string stdErr) = await TestFixtures.RunCliAsync([Path.Combine(_temp.Root, "nope.cue")]);

        Assert.Equal(1, exit);
        Assert.Contains("not found", stdErr);
    }

    [Fact]
    public async Task NoArguments_UsageError()
    {
        (int exit, _, string stdErr) = await TestFixtures.RunCliAsync([]);

        Assert.Equal(2, exit);
        Assert.Contains("Run 'cuechop --help' for usage.", stdErr);
    }

    [Fact]
    public async Task Help_Exit0_ListsOptions()
    {
        (int exit, string stdOut, _) = await TestFixtures.RunCliAsync(["--help"]);

        Assert.Equal(0, exit);
        Assert.Contains("cuechop", stdOut);
        Assert.Contains("--pregap", stdOut);
    }

    public void Dispose() => _temp.Dispose();
}
