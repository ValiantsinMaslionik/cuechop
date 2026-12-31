using Microsoft.Win32;

namespace CueChop.Core.Audio;

/// <summary>Locates a user-installed <c>ffmpeg</c> + <c>ffprobe</c> pair (never bundled with the app).</summary>
public static class FfmpegLocator
{
    // Windows tools carry the .exe suffix; Unix package-manager installs (apt/brew) do not.
    private static readonly string FfmpegFileName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
    private static readonly string FfprobeFileName = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";

    /// <summary>
    /// Searches the application directory and then <c>PATH</c> for the first directory that contains
    /// both <c>ffmpeg</c> and <c>ffprobe</c>. The <c>PATH</c> search combines the current
    /// process environment with the user and machine <c>PATH</c> stored in the registry, so an
    /// ffmpeg installed after this process started is still found.
    /// </summary>
    /// <returns>The located tools, or <see langword="null"/> when either tool is missing.</returns>
    public static FfmpegTools? Locate()
    {
        string? userPath = null;
        string? machinePath = null;
        if (OperatingSystem.IsWindows())
        {
            userPath = ExecutableLocator.ReadRegistryPath(Registry.CurrentUser, "Environment");
            machinePath = ExecutableLocator.ReadRegistryPath(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        }

        string combinedPath = ExecutableLocator.CombinePathEntries(Environment.GetEnvironmentVariable("PATH"), userPath, machinePath);
        return Locate(AppContext.BaseDirectory, combinedPath);
    }

    /// <summary>
    /// Testable overload of <see cref="Locate()"/>: searches <paramref name="appDirectory"/> first,
    /// then the <c>;</c>-separated directories in <paramref name="pathEnvironment"/>.
    /// </summary>
    /// <returns>The tools from the first directory containing both executables, or <see langword="null"/>.</returns>
    public static FfmpegTools? Locate(string appDirectory, string? pathEnvironment)
    {
        var directories = new List<string>();
        if (!string.IsNullOrWhiteSpace(appDirectory))
        {
            directories.Add(appDirectory);
        }

        directories.AddRange(ExecutableLocator.SplitPathEntries(pathEnvironment));

        foreach (string directory in directories)
        {
            string? fullDirectory = ExecutableLocator.NormalizeDirectory(directory);
            if (fullDirectory is null)
            {
                continue;
            }

            string? ffmpeg = ExecutableLocator.FindFile(fullDirectory, FfmpegFileName);
            if (ffmpeg is null)
            {
                continue;
            }

            string? ffprobe = ExecutableLocator.FindFile(fullDirectory, FfprobeFileName);
            if (ffprobe is null)
            {
                continue;
            }

            return new FfmpegTools(ffmpeg, ffprobe);
        }

        return null;
    }
}
