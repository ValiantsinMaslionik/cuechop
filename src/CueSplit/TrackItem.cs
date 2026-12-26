using System.Globalization;
using CueSplit.Core;
using Microsoft.UI.Xaml;

namespace CueSplit;

/// <summary>Display model for one row in the track list.</summary>
public sealed class TrackItem
{
    public required string Number { get; init; }

    public required string Title { get; init; }

    public string Subtitle { get; init; } = string.Empty;

    public Visibility SubtitleVisibility => Subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public required string Start { get; init; }

    public static TrackItem From(CueSheet sheet, CueTrack track)
    {
        string title = string.IsNullOrWhiteSpace(track.Title)
            ? $"Track {track.Number:00}"
            : track.Title;

        string performer = track.Performer ?? sheet.Performer ?? string.Empty;
        TimeSpan start = track.Start.ToTimeSpan();
        string startText = (start.TotalHours >= 1 ? start.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : start.ToString(@"m\:ss", CultureInfo.InvariantCulture));

        return new TrackItem
        {
            Number = track.Number.ToString("00", CultureInfo.InvariantCulture),
            Title = title,
            Subtitle = performer,
            Start = startText,
        };
    }
}
