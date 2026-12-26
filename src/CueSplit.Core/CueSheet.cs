namespace CueSplit.Core;

/// <summary>A parsed cue sheet: album metadata, source files, and tracks.</summary>
public sealed class CueSheet
{
    public string? Title { get; init; }

    public string? Performer { get; init; }

    public string? Songwriter { get; init; }

    public string? Catalog { get; init; }

    /// <summary>From <c>REM GENRE</c>.</summary>
    public string? Genre { get; init; }

    /// <summary>From <c>REM DATE</c>.</summary>
    public string? Date { get; init; }

    /// <summary>From <c>REM COMMENT</c>.</summary>
    public string? Comment { get; init; }

    /// <summary>From <c>REM DISCID</c>.</summary>
    public string? DiscId { get; init; }

    /// <summary>All sheet-level <c>REM</c> entries keyed by their keyword (case-insensitive).</summary>
    public IReadOnlyDictionary<string, string> Remarks { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CueFile> Files { get; init; } = [];

    public IEnumerable<CueTrack> Tracks => Files.SelectMany(f => f.Tracks);

    public int TrackCount => Files.Sum(f => f.Tracks.Count);
}
