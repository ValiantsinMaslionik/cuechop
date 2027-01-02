namespace CueChop.Core;

/// <summary>Lifecycle phase of one track within a split run.</summary>
public enum SplitTrackPhase
{
    /// <summary>The backend is writing the output track.</summary>
    Splitting,

    /// <summary>The backend is verifying the written track against the source range.</summary>
    Verifying,

    /// <summary>The track finished successfully (terminal).</summary>
    Done,

    /// <summary>The track failed (terminal).</summary>
    Failed,
}