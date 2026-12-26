namespace CueSplit.Core.Audio;

/// <summary>Tags to embed in each output track.</summary>
public sealed record TrackMetadata(
    int TrackNumber,
    int TrackTotal,
    string Title,
    string Performer,
    string? Album,
    string? AlbumPerformer,
    string? Genre,
    string? Date);
