using System.ComponentModel;
using System.Globalization;
using CueSplit.Core;
using Microsoft.UI.Xaml;

namespace CueSplit;

/// <summary>Display model for one row in the track list.</summary>
public sealed class TrackItem : INotifyPropertyChanged
{
    private string _status = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int TrackNumber { get; init; }

    public bool IsAudio { get; init; } = true;

    public required string Number { get; init; }

    public required string Title { get; init; }

    public string Subtitle { get; init; } = string.Empty;

    public Visibility SubtitleVisibility => Subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public required string Start { get; init; }

    /// <summary>Name of the source file (from the cue sheet's <c>FILE</c> directive) this track is extracted from.</summary>
    public required string SourceFile { get; init; }

    /// <summary>Short per-track state shown while and after splitting (e.g. "Queued", "Done", "Failed").</summary>
    public string Status
    {
        get => _status;
        set
        {
            if (_status == value)
            {
                return;
            }

            _status = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusVisibility)));
        }
    }

    public Visibility StatusVisibility => Status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public static TrackItem From(CueSheet sheet, CueTrack track, string sourceFile)
    {
        string title = string.IsNullOrWhiteSpace(track.Title)
            ? $"Track {track.Number:00}"
            : track.Title;

        string performer = track.Performer ?? sheet.Performer ?? string.Empty;

        // Show whole seconds as "m:ss" and keep the sub-second CD frame when present ("mm:ss:ff").
        string startText = track.Start.Frames == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{track.Start.Minutes}:{track.Start.Seconds:00}")
            : track.Start.ToString();

        return new TrackItem
        {
            TrackNumber = track.Number,
            IsAudio = track.IsAudio,
            Number = track.Number.ToString("00", CultureInfo.InvariantCulture),
            Title = title,
            Subtitle = performer,
            Start = startText,
            SourceFile = sourceFile,
            Status = track.IsAudio ? string.Empty : "Data track — skipped",
        };
    }
}
