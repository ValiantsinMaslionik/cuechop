namespace CueSplit.Core;

/// <summary>One output track in a <see cref="SplitPlan"/>.</summary>
/// <param name="TrackNumber">Track number from the cue sheet.</param>
/// <param name="SourceFileIndex">Index into <see cref="CueSheet.Files"/> of the file the track lives in.</param>
/// <param name="SourceFileName">File name as written in the cue sheet's <c>FILE</c> directive.</param>
/// <param name="Start">Start position inside the source file.</param>
/// <param name="End">End position inside the source file, or <see langword="null"/> to split to the end of the audio.</param>
/// <param name="OutputFileName">File name (with extension) to write into the output directory.</param>
/// <param name="Title">Resolved track title (falls back to <c>Track NN</c>).</param>
/// <param name="Performer">Resolved performer (track performer, else album performer, else empty).</param>
/// <param name="Track">The original cue track.</param>
public sealed record PlannedTrack(
    int TrackNumber,
    int SourceFileIndex,
    string SourceFileName,
    TimeSpan Start,
    TimeSpan? End,
    string OutputFileName,
    string Title,
    string Performer,
    CueTrack Track);
