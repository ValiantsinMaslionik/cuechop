using Microsoft.Win32;

namespace CueSplit.Core.Audio;

/// <summary>
/// Locates a user-installed Monkey's Audio command-line encoder (<c>MAC.exe</c>, free and open source),
/// which is needed to write APE files because ffmpeg can only decode them.
/// </summary>
public static class MacLocator
{
    private const string MacFileName = "MAC.exe";

    /// <summary>
    /// Searches the application directory, <c>PATH</c> (current process environment merged with the
    /// user and machine registry <c>PATH</c>), and the default Monkey's Audio install directories for
    /// <c>MAC.exe</c>.
    /// </summary>
    /// <returns>The full path to <c>MAC.exe</c>, or <see langword="null"/> when it is not installed.</returns>
    public static string? Locate()
    {
        string? userPath = null;
        string? machinePath = null;
        if (OperatingSystem.IsWindows())
        {
            userPath = ExecutableLocator.ReadRegistryPath(Registry.CurrentUser, "Environment");
            machinePath = ExecutableLocator.ReadRegistryPath(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
        }

        string combinedPath = ExecutableLocator.CombinePathEntries(Environment.GetEnvironmentVariable("PATH"), userPath, machinePath);
        return Locate(AppContext.BaseDirectory, combinedPath, GetInstallDirectories());
    }

    /// <summary>
    /// Testable overload of <see cref="Locate()"/>: searches <paramref name="appDirectory"/>, the
    /// <c>;</c>-separated directories in <paramref name="pathEnvironment"/>, then
    /// <paramref name="installDirectories"/>.
    /// </summary>
    /// <returns>The full path to <c>MAC.exe</c>, or <see langword="null"/>.</returns>
    public static string? Locate(string appDirectory, string? pathEnvironment, IEnumerable<string>? installDirectories = null)
    {
        var directories = new List<string>();
        if (!string.IsNullOrWhiteSpace(appDirectory))
        {
            directories.Add(appDirectory);
        }

        directories.AddRange(ExecutableLocator.SplitPathEntries(pathEnvironment));
        if (installDirectories is not null)
        {
            directories.AddRange(installDirectories);
        }

        foreach (string directory in directories)
        {
            string? fullDirectory = ExecutableLocator.NormalizeDirectory(directory);
            if (fullDirectory is null)
            {
                continue;
            }

            string? macPath = ExecutableLocator.FindFile(fullDirectory, MacFileName);
            if (macPath is not null)
            {
                return macPath;
            }
        }

        return null;
    }

    private static IEnumerable<string> GetInstallDirectories()
    {
        if (!OperatingSystem.IsWindows())
        {
            yield break;
        }

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            yield return Path.Combine(programFiles, "Monkey's Audio x64");
            yield return Path.Combine(programFiles, "Monkey's Audio");
        }

        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrWhiteSpace(programFilesX86))
        {
            yield return Path.Combine(programFilesX86, "Monkey's Audio");
        }
    }
}
