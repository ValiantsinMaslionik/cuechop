namespace CueChop.Core;

/// <summary>Progress of one track within a split run, reported per track.</summary>
/// <param name="TrackIndex">0-based position in the plan — the stable row key for consumers.</param>
/// <param name="TotalTracks">Total number of audio tracks to write.</param>
/// <param name="Track">The track this report is about.</param>
/// <param name="Phase">Lifecycle phase of the track.</param>
/// <param name="TrackFraction">
/// Progress within the current phase from 0 to 1; the final value on <see cref="SplitTrackPhase.Done"/>
/// and <see cref="SplitTrackPhase.Failed"/>.
/// </param>
/// <param name="Error">Error message when <paramref name="Phase"/> is <see cref="SplitTrackPhase.Failed"/>.</param>
/// <param name="Verified">
/// Set on the terminal <see cref="SplitTrackPhase.Done"/> report: <see langword="true"/> when the track was
/// verified sample-exact, <see langword="false"/> or <see langword="null"/> when verification was skipped.
/// </param>
public sealed record SplitProgress(
    int TrackIndex,
    int TotalTracks,
    PlannedTrack Track,
    SplitTrackPhase Phase,
    double TrackFraction,
    string? Error = null,
    bool? Verified = null);
