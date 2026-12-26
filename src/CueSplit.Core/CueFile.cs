namespace CueSplit.Core;

/// <summary>One <c>FILE</c> section of a cue sheet with the tracks that live in it.</summary>
public sealed class CueFile
{
    /// <summary>File name exactly as written in the sheet (may be relative to the sheet).</summary>
    public required string Name { get; init; }

    /// <summary>File type keyword, e.g. <c>WAVE</c>, <c>MP3</c>, <c>FLAC</c>.</summary>
    public required string Type { get; init; }

    public IReadOnlyList<CueTrack> Tracks { get; init; } = [];
}
