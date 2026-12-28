namespace CueSplit.Core.Audio;

/// <summary>Stage of the work reported for one track.</summary>
public enum TrackProgressStage
{
    /// <summary>The backend is writing the output track.</summary>
    Splitting,

    /// <summary>The backend is verifying the written track against the source range.</summary>
    Verifying,
}
