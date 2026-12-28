using System.Runtime.Versioning;
using Microsoft.Win32;

namespace CueSplit.Core.Audio;

/// <summary>Path and filesystem helpers shared by the external-tool locators.</summary>
internal static class ExecutableLocator
{
    public static string CombinePathEntries(params string?[] paths) =>
        string.Join(';', paths.Where(p => !string.IsNullOrWhiteSpace(p)));

    [SupportedOSPlatform("windows")]
    public static string? ReadRegistryPath(RegistryKey root, string subKey)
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

    public static IEnumerable<string> SplitPathEntries(string? pathEnvironment)
    {
        if (string.IsNullOrWhiteSpace(pathEnvironment))
        {
            yield break;
        }

        foreach (string rawEntry in pathEnvironment.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string entry = rawEntry.Trim().Trim('"').Trim();
            if (entry.Length > 0)
            {
                yield return entry;
            }
        }
    }

    public static string? NormalizeDirectory(string directory)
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

    public static string? FindFile(string directory, string fileName)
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
            // Unreadable directory: behave as if the file was not there.
        }

        return null;
    }
}
