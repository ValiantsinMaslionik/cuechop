namespace CueSplit.Core;

/// <summary>Outcome of writing one track.</summary>
/// <param name="TrackNumber">Track number from the cue sheet.</param>
/// <param name="Title">Resolved track title.</param>
/// <param name="OutputPath">Full path the track was (or was to be) written to.</param>
/// <param name="Succeeded">Whether the track file was written.</param>
/// <param name="Error">Error message when <paramref name="Succeeded"/> is <see langword="false"/>.</param>
/// <param name="Verified">
/// Whether the written track was verified sample-exact against its source range;
/// <see langword="null"/> when verification was skipped or the track failed.
/// </param>
public sealed record SplitTrackResult(
    int TrackNumber,
    string Title,
    string OutputPath,
    bool Succeeded,
    string? Error = null,
    bool? Verified = null);

/// <summary>Outcome of a split run: one entry per audio track.</summary>
public sealed record SplitResult(IReadOnlyList<SplitTrackResult> Tracks)
{
    public int SucceededCount => Tracks.Count(t => t.Succeeded);

    public int FailedCount => Tracks.Count(t => !t.Succeeded);

    public bool Succeeded => FailedCount == 0;

    public IEnumerable<SplitTrackResult> Failures => Tracks.Where(t => !t.Succeeded);
}
