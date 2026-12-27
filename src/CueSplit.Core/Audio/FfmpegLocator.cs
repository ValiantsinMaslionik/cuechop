using System.Runtime.Versioning;
using Microsoft.Win32;

namespace CueSplit.Core.Audio;

/// <summary>Locates a user-installed <c>ffmpeg.exe</c> + <c>ffprobe.exe</c> pair (never bundled with the app).</summary>
public static class FfmpegLocator
{
    private const string FfmpegFileName = "ffmpeg.exe";
    private const string FfprobeFileName = "ffprobe.exe";

    /// <summary>
    /// Searches the application directory and then <c>PATH</c> for the first directory that contains
    /// both <c>ffmpeg.exe</c> and <c>ffprobe.exe</c>. The <c>PATH</c> search combines the current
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
            userPath = ReadRegistryPath(Registry.CurrentUser, "Environment");
            machinePath = ReadRegistryPath(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        }

        string combinedPath = CombinePathEntries(Environment.GetEnvironmentVariable("PATH"), userPath, machinePath);
        return Locate(AppContext.BaseDirectory, combinedPath);
    }

    private static string CombinePathEntries(params string?[] paths) =>
        string.Join(';', paths.Where(p => !string.IsNullOrWhiteSpace(p)));

    [SupportedOSPlatform("windows")]
    private static string? ReadRegistryPath(RegistryKey root, string subKey)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey(subKey);
            return key?.GetValue("Path") as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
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

        if (!string.IsNullOrWhiteSpace(pathEnvironment))
        {
            foreach (string rawEntry in pathEnvironment.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string entry = rawEntry.Trim().Trim('"').Trim();
                if (entry.Length > 0)
                {
                    directories.Add(entry);
                }
            }
        }

        foreach (string directory in directories)
        {
            string? fullDirectory = NormalizeDirectory(directory);
            if (fullDirectory is null)
            {
                continue;
            }

            string? ffmpeg = FindTool(fullDirectory, FfmpegFileName);
            if (ffmpeg is null)
            {
                continue;
            }

            string? ffprobe = FindTool(fullDirectory, FfprobeFileName);
            if (ffprobe is null)
            {
                continue;
            }

            return new FfmpegTools(ffmpeg, ffprobe);
        }

        return null;
    }

    private static string? NormalizeDirectory(string directory)
    {
        try
        {
            string fullPath = Path.GetFullPath(directory);
            return Directory.Exists(fullPath) ? fullPath : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static string? FindTool(string directory, string fileName)
    {
        try
        {
            string direct = Path.Combine(directory, fileName);
            if (File.Exists(direct))
            {
                return direct;
            }

            // File.Exists is case-insensitive on Windows, but enumerate explicitly so casing
            // differences are also handled on case-sensitive file systems.
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                if (string.Equals(Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // Unreadable directory: behave as if the tools were not there.
        }

        return null;
    }
}
