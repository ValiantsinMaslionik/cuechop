namespace CueSplit.Core;

/// <summary>Options for <see cref="SplitService.SplitAsync"/>.</summary>
/// <param name="OutputDirectory">Directory that receives the track files. Created if missing; never the source files.</param>
/// <param name="Pregap">How <c>INDEX 00</c> pregaps are assigned to tracks.</param>
/// <param name="NameTemplate">Output name template; <see langword="null"/> uses <see cref="TrackFileNameBuilder.DefaultTemplate"/>.</param>
/// <param name="OverwriteExisting">When <see langword="false"/>, an existing output file aborts the run before anything is written.</param>
public sealed record SplitOptions(
    string OutputDirectory,
    PregapHandling Pregap = PregapHandling.AppendToPreviousTrack,
    string? NameTemplate = null,
    bool OverwriteExisting = false);
