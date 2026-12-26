namespace CueSplit.Core;

/// <summary>One <c>TRACK</c> entry of a cue sheet.</summary>
public sealed class CueTrack
{
    /// <summary>Track number as written in the sheet (1-99).</summary>
    public required int Number { get; init; }

    /// <summary>Track mode: <c>AUDIO</c> for music tracks, otherwise a CD-ROM mode.</summary>
    public string TrackMode { get; init; } = "AUDIO";

    public string? Title { get; init; }

    /// <summary>Track-level performer; <see langword="null"/> when the sheet only has an album performer.</summary>
    public string? Performer { get; init; }

    public string? Songwriter { get; init; }

    public string? Isrc { get; init; }

    public IReadOnlyList<string> Flags { get; init; } = [];

    /// <summary>All <c>INDEX</c> entries of the track in sheet order.</summary>
    public IReadOnlyList<CueIndex> Indexes { get; init; } = [];

    /// <summary>Start of the track's pregap (<c>INDEX 00</c>), if present.</summary>
    public CueTime? Index00 { get; init; }

    /// <summary>Start of the track proper (<c>INDEX 01</c>).</summary>
    public required CueTime Start { get; init; }

    /// <summary><c>PREGAP</c> command: silence not present in the source audio (rare).</summary>
    public CueTime? Pregap { get; init; }

    /// <summary><c>POSTGAP</c> command: silence to append after the track (rare).</summary>
    public CueTime? Postgap { get; init; }

    public bool IsAudio => string.Equals(TrackMode, "AUDIO", StringComparison.OrdinalIgnoreCase);
}
