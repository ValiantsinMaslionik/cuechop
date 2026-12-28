using CueSplit.Core.Audio;

namespace CueSplit.Core.Tests;

public sealed class MacLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cuesplit-tests", Guid.NewGuid().ToString("N"));

    public MacLocatorTests() => Directory.CreateDirectory(_root);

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
    public void Locate_AppDirectoryHasMac_PrefersAppDirectoryOverPath()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        string installDir = CreateDirectory("install");
        Touch(appDir, "MAC.exe");
        Touch(pathDir, "MAC.exe");
        Touch(installDir, "MAC.exe");

        string? macPath = MacLocator.Locate(appDir, pathDir, [installDir]);

        Assert.Equal(Path.Combine(appDir, "MAC.exe"), macPath, ignoreCase: true);
    }

    [Fact]
    public void Locate_AppDirectoryMissingMac_FallsBackToPathBeforeInstallDirectory()
    {
        string appDir = CreateDirectory("app");
        string pathDir = CreateDirectory("path");
        string installDir = CreateDirectory("install");
        Touch(pathDir, "MAC.exe");
        Touch(installDir, "MAC.exe");

        string? macPath = MacLocator.Locate(appDir, pathDir, [installDir]);

        Assert.Equal(Path.Combine(pathDir, "MAC.exe"), macPath, ignoreCase: true);
    }

    [Fact]
    public void Locate_NotOnPath_UsesDefaultInstallDirectory()
    {
        string installDir = CreateDirectory("Monkey's Audio x64");
        Touch(installDir, "MAC.exe");

        string? macPath = MacLocator.Locate(CreateDirectory("app"), null, [installDir]);

        Assert.Equal(Path.Combine(installDir, "MAC.exe"), macPath, ignoreCase: true);
    }

    [Fact]
    public void Locate_CaseInsensitiveToolName_IsFound()
    {
        string appDir = CreateDirectory("app");
        Touch(appDir, "mac.EXE");

        string? macPath = MacLocator.Locate(appDir, null);

        Assert.NotNull(macPath);
        Assert.Equal("mac.EXE", Path.GetFileName(macPath), ignoreCase: true);
        Assert.Equal(appDir, Path.GetDirectoryName(macPath!), ignoreCase: true);
    }

    [Fact]
    public void Locate_NoMacAnywhere_ReturnsNull()
    {
        Assert.Null(MacLocator.Locate(CreateDirectory("app"), CreateDirectory("path"), [CreateDirectory("install")]));
        Assert.Null(MacLocator.Locate(CreateDirectory("app"), null));
        Assert.Null(MacLocator.Locate(string.Empty, ";;  ;"));
        Assert.Null(MacLocator.Locate("bad\0directory", "bad\0entry"));
    }

    [Fact]
    public void Locate_NoArguments_UsesRealEnvironmentWithoutThrowing()
    {
        string? macPath = MacLocator.Locate();

        if (macPath is not null)
        {
            Assert.True(File.Exists(macPath));
        }
    }

    private string CreateDirectory(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Touch(string directory, string fileName) =>
        File.WriteAllBytes(Path.Combine(directory, fileName), []);
}
