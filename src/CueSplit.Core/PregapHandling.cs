namespace CueSplit.Core;

/// <summary>How the audio between a track's <c>INDEX 00</c> (pregap) and <c>INDEX 01</c> is assigned.</summary>
public enum PregapHandling
{
    /// <summary>Include each pregap at the end of the previous track (gapless; the default).</summary>
    AppendToPreviousTrack,

    /// <summary>Include each track's own pregap at the start of that track.</summary>
    PrependToNextTrack,

    /// <summary>Drop pregap audio; every track starts at its <c>INDEX 01</c>.</summary>
    RemoveGaps,
}
