namespace CueSplit.Core.Audio;

/// <summary>
/// Stages each track write in a temporary file beside the destination and moves it over the final
/// path only after the write (and optional verification) succeeds, so a failed split never deletes
/// or corrupts a pre-existing output file.
/// </summary>
internal static class StagedOutput
{
    public static string CreatePath(string outputFullPath)
    {
        string? directory = Path.GetDirectoryName(outputFullPath);
        string name = ".cuesplit-" + Guid.NewGuid().ToString("N") + ".tmp" + Path.GetExtension(outputFullPath);
        return string.IsNullOrEmpty(directory) ? name : Path.Combine(directory, name);
    }

    public static void Commit(string stagedPath, string outputPath)
    {
        try
        {
            File.Move(stagedPath, outputPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AudioSplitException($"Failed to write output file '{outputPath}': {ex.Message}", ex);
        }
    }
}
