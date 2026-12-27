using System.Text;
using CueSplit.Core;

namespace CueSplit.Core.Tests;

public sealed class RecentFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CueSplitTests", Guid.NewGuid().ToString("N"));

    public RecentFilesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string CreateCue(string relativePath)
    {
        string path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "FILE \"album.wav\" WAVE\n  TRACK 01 AUDIO\n    INDEX 01 00:00:00\n");
        return Path.GetFullPath(path);
    }

    private string StorePath => Path.Combine(_root, "store", "recent.txt");

    [Fact]
    public void Add_PutsMostRecentFirst()
    {
        string a = CreateCue("a.cue");
        string b = CreateCue("b.cue");
        string c = CreateCue("c.cue");
        RecentFiles recent = new();

        Assert.True(recent.Add(a));
        Assert.True(recent.Add(b));
        Assert.True(recent.Add(c));

        Assert.Equal([c, b, a], recent.Items);
    }

    [Fact]
    public void Add_ExistingPathMovesToFront_KeepingOriginalCasing()
    {
        string a = CreateCue("Album.cue");
        string b = CreateCue("b.cue");
        RecentFiles recent = new();
        recent.Add(a);
        recent.Add(b);

        // Same file spelled with different casing; the stored entry and its casing stay intact.
        Assert.True(recent.Add(Path.Combine(_root, "album.CUE")));

        Assert.Equal([a, b], recent.Items);
    }

    [Fact]
    public void Add_TrimsToMaxCount()
    {
        RecentFiles recent = new(maxCount: 3);
        string[] cues = Enumerable.Range(1, 5).Select(i => CreateCue($"track-{i}.cue")).ToArray();

        foreach (string cue in cues)
        {
            recent.Add(cue);
        }

        Assert.Equal([cues[4], cues[3], cues[2]], recent.Items);
    }

    [Fact]
    public void Add_IgnoresBlankMissingAndInvalidPaths()
    {
        RecentFiles recent = new();

        Assert.False(recent.Add(null));
        Assert.False(recent.Add(""));
        Assert.False(recent.Add("   "));
        Assert.False(recent.Add(Path.Combine(_root, "missing.cue")));
        Assert.False(recent.Add("bad\0path.cue"));
        Assert.Empty(recent.Items);
    }

    [Fact]
    public void Add_StoresFullPathForRelativeInput()
    {
        string cue = CreateCue("relative.cue");
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, cue);
        RecentFiles recent = new();

        Assert.True(recent.Add(relative));

        Assert.Equal([cue], recent.Items);
    }

    [Fact]
    public void Remove_IsCaseInsensitive_AndReportsWhetherRemoved()
    {
        string a = CreateCue("a.cue");
        string folder = Path.GetDirectoryName(a)!;
        RecentFiles recent = new();
        recent.Add(a);

        Assert.False(recent.Remove(Path.Combine(_root, "missing.cue")));
        Assert.False(recent.Remove(null));
        Assert.False(recent.Remove("   "));
        Assert.True(recent.Remove(Path.Combine(folder, "A.CUE")));
        Assert.Empty(recent.Items);
        Assert.False(recent.Remove(a));
    }

    [Fact]
    public void Clear_RemovesAllEntries()
    {
        RecentFiles recent = new();
        recent.Add(CreateCue("a.cue"));
        recent.Add(CreateCue("b.cue"));

        recent.Clear();

        Assert.Empty(recent.Items);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsInOrder_AndCreatesMissingDirectory()
    {
        string a = CreateCue("first.cue");
        string b = CreateCue("Ünïcødé — track.cue");
        RecentFiles recent = new();
        recent.Add(a);
        recent.Add(b);

        recent.Save(StorePath);

        Assert.True(File.Exists(StorePath));
        Assert.Equal([b, a], RecentFiles.Load(StorePath).Items);
        byte[] bytes = File.ReadAllBytes(StorePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    [Fact]
    public void Save_OverwritesPreviousStore()
    {
        string a = CreateCue("a.cue");
        string b = CreateCue("b.cue");
        RecentFiles recent = new();
        recent.Add(a);
        recent.Save(StorePath);

        recent.Add(b);
        recent.Save(StorePath);

        Assert.Equal([b, a], RecentFiles.Load(StorePath).Items);
        Assert.False(File.Exists(StorePath + ".tmp"));
    }

    [Fact]
    public void Load_MissingStore_ReturnsEmpty()
    {
        RecentFiles recent = RecentFiles.Load(StorePath);

        Assert.Empty(recent.Items);
    }

    [Fact]
    public void Load_SkipsBlankMissingDuplicateAndTruncatesToMaxCount()
    {
        string a = CreateCue("a.cue");
        string b = CreateCue("b.cue");
        string c = CreateCue("c.cue");
        string d = CreateCue("d.cue");
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllLines(StorePath,
        [
            "",
            "   ",
            Path.Combine(_root, "gone.cue"),
            "bad\0entry",
            a,
            a.ToUpperInvariant(),
            b,
            c,
            d,
        ], new UTF8Encoding(false));

        RecentFiles recent = RecentFiles.Load(StorePath, maxCount: 3);

        Assert.Equal([a, b, c], recent.Items);
    }

    [Fact]
    public void Load_UnreadableStore_ReturnsEmptyInsteadOfThrowing()
    {
        string a = CreateCue("a.cue");
        RecentFiles recent = new();
        recent.Add(a);
        recent.Save(StorePath);

        using (new FileStream(StorePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Empty(RecentFiles.Load(StorePath).Items);
        }
    }

    [Fact]
    public void Constructor_RejectsNonPositiveMaxCount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecentFiles(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecentFiles(-1));
    }
}
