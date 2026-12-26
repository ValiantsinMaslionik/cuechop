using CueSplit.Core.Audio;

namespace CueSplit.Core.Tests;

public sealed class FfmpegLocatorTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Locate_AppDirectoryHasBothTools_PrefersAppDirectoryOverPath()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        Touch(appDir, "ffmpeg.exe");
        Touch(appDir, "ffprobe.exe");
        Touch(pathDir, "ffmpeg.exe");
        Touch(pathDir, "ffprobe.exe");

        FfmpegTools? tools = FfmpegLocator.Locate(appDir, pathDir);

        Assert.NotNull(tools);
        Assert.Equal(Path.Combine(appDir, "ffmpeg.exe"), tools!.FfmpegPath, ignoreCase: true);
        Assert.Equal(Path.Combine(appDir, "ffprobe.exe"), tools.FfprobePath, ignoreCase: true);
    }

    [Fact]
    public void Locate_AppDirectoryMissingTools_FallsBackToPath()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        Touch(pathDir, "ffmpeg.exe");
        Touch(pathDir, "ffprobe.exe");

        FfmpegTools? tools = FfmpegLocator.Locate(appDir, pathDir);

        Assert.NotNull(tools);
        Assert.Equal(Path.Combine(pathDir, "ffmpeg.exe"), tools!.FfmpegPath, ignoreCase: true);
        Assert.Equal(Path.Combine(pathDir, "ffprobe.exe"), tools.FfprobePath, ignoreCase: true);
    }

    [Fact]
    public void Locate_PathHasMissingDirectoryBeforeValidDirectory_SkipsMissingDirectory()
    {
        string appDir = Path.Combine(_temp.Root, "does-not-exist");
        string pathDir = CreateDirectory("path");
        Touch(pathDir, "ffmpeg.exe");
        Touch(pathDir, "ffprobe.exe");
        string missingEntry = Path.Combine(_temp.Root, "missing-on-path");

        FfmpegTools? tools = FfmpegLocator.Locate(appDir, $"{missingEntry};{pathDir}");

        Assert.NotNull(tools);
        Assert.Equal(Path.Combine(pathDir, "ffmpeg.exe"), tools!.FfmpegPath, ignoreCase: true);
        Assert.Equal(Path.Combine(pathDir, "ffprobe.exe"), tools.FfprobePath, ignoreCase: true);
    }

    [Fact]
    public void Locate_AppDirectoryHasOnlyFfmpeg_RequiresBothInSameDirectory()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        Touch(appDir, "ffmpeg.exe");
        Touch(pathDir, "ffmpeg.exe");
        Touch(pathDir, "ffprobe.exe");

        FfmpegTools? tools = FfmpegLocator.Locate(appDir, pathDir);

        Assert.NotNull(tools);
        Assert.Equal(Path.Combine(pathDir, "ffmpeg.exe"), tools!.FfmpegPath, ignoreCase: true);
        Assert.Equal(Path.Combine(pathDir, "ffprobe.exe"), tools.FfprobePath, ignoreCase: true);
    }

    [Fact]
    public void Locate_ToolsSplitAcrossPathDirectories_ReturnsNull()
    {
        string appDir = CreateDirectory("app");
        string ffmpegDir = CreateDirectory("ffmpeg-only");
        string ffprobeDir = CreateDirectory("ffprobe-only");
        Touch(ffmpegDir, "ffmpeg.exe");
        Touch(ffprobeDir, "ffprobe.exe");

        Assert.Null(FfmpegLocator.Locate(appDir, $"{ffmpegDir};{ffprobeDir}"));
    }

    [Fact]
    public void Locate_MissingFfprobe_ReturnsNull()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        Touch(appDir, "ffmpeg.exe");
        Touch(pathDir, "ffmpeg.exe");

        Assert.Null(FfmpegLocator.Locate(appDir, pathDir));
    }

    [Fact]
    public void Locate_NoToolsAnywhere_ReturnsNull()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");

        Assert.Null(FfmpegLocator.Locate(appDir, pathDir));
        Assert.Null(FfmpegLocator.Locate(appDir, null));
        Assert.Null(FfmpegLocator.Locate(appDir, string.Empty));
        Assert.Null(FfmpegLocator.Locate(string.Empty, ";;  ;"));
    }

    [Fact]
    public void Locate_CaseInsensitiveToolNames_AreFound()
    {
        string appDir = CreateDirectory("app");
        Touch(appDir, "FFMPEG.EXE");
        Touch(appDir, "FfProbe.Exe");

        FfmpegTools? tools = FfmpegLocator.Locate(appDir, null);

        Assert.NotNull(tools);
        Assert.Equal("ffmpeg.exe", Path.GetFileName(tools!.FfmpegPath), ignoreCase: true);
        Assert.Equal("ffprobe.exe", Path.GetFileName(tools.FfprobePath), ignoreCase: true);
        Assert.Equal(appDir, Path.GetDirectoryName(tools.FfmpegPath), ignoreCase: true);
        Assert.Equal(appDir, Path.GetDirectoryName(tools.FfprobePath), ignoreCase: true);
    }

    [Fact]
    public void Locate_QuotedAndPaddedPathEntries_AreTrimmed()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        Touch(pathDir, "ffmpeg.exe");
        Touch(pathDir, "ffprobe.exe");
        string pathEnv = $"  \"{pathDir}\" ; ; \"\" ";

        FfmpegTools? tools = FfmpegLocator.Locate(appDir, pathEnv);

        Assert.NotNull(tools);
        Assert.Equal(Path.Combine(pathDir, "ffmpeg.exe"), tools!.FfmpegPath, ignoreCase: true);
        Assert.Equal(Path.Combine(pathDir, "ffprobe.exe"), tools.FfprobePath, ignoreCase: true);
    }

    [Fact]
    public void Locate_InvalidDirectoryEntries_DoesNotThrow()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        Touch(pathDir, "ffmpeg.exe");
        Touch(pathDir, "ffprobe.exe");

        FfmpegTools? tools = FfmpegLocator.Locate("bad\0directory", $"bad\0entry;{pathDir}");

        Assert.NotNull(tools);
        Assert.Equal(Path.Combine(pathDir, "ffmpeg.exe"), tools!.FfmpegPath, ignoreCase: true);
    }

    [Fact]
    public void Locate_NoArguments_UsesRealEnvironmentWithoutThrowing()
    {
        FfmpegTools? tools = FfmpegLocator.Locate();

        if (tools is not null)
        {
            Assert.True(File.Exists(tools.FfmpegPath));
            Assert.True(File.Exists(tools.FfprobePath));
        }
    }

    private string CreateDirectory(string name)
    {
        string path = Path.Combine(_temp.Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Touch(string directory, string fileName) =>
        File.WriteAllBytes(Path.Combine(directory, fileName), []);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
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
