using CueSplit.Core.Audio;

namespace CueSplit.Core;

/// <summary>Progress of a running split, reported per track.</summary>
/// <param name="CompletedTracks">Number of tracks finished (successfully or not) before <paramref name="CurrentTrack"/>.</param>
/// <param name="TotalTracks">Total number of audio tracks to write.</param>
/// <param name="CurrentTrack">Track currently being written.</param>
/// <param name="TrackFraction">Progress of <paramref name="CurrentTrack"/> from 0 to 1 (1 while verifying).</param>
/// <param name="Stage">Current stage of <paramref name="CurrentTrack"/>: splitting or verifying.</param>
public sealed record SplitProgress(
    int CompletedTracks,
    int TotalTracks,
    PlannedTrack CurrentTrack,
    double TrackFraction,
    TrackProgressStage Stage = TrackProgressStage.Splitting)
{
    /// <summary>Overall progress from 0 to 1.</summary>
    public double OverallFraction =>
        TotalTracks <= 0
            ? 1
            : Math.Clamp((CompletedTracks + Math.Clamp(TrackFraction, 0, 1)) / TotalTracks, 0, 1);
}
