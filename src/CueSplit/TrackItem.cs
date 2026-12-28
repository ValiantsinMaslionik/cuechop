using System.ComponentModel;
using System.Globalization;
using CueSplit.Core;
using Microsoft.UI.Xaml;

namespace CueSplit;

/// <summary>Display model for one row in the track list.</summary>
public sealed class TrackItem : INotifyPropertyChanged
{
    private string _status = string.Empty;
    private string _fileName = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int TrackNumber { get; init; }

    public bool IsAudio { get; init; } = true;

    public required string Number { get; init; }

    /// <summary>Planned output file name for the current name template.</summary>
    public string FileName
    {
        get => _fileName;
        set
        {
            if (_fileName == value)
            {
                return;
            }

            _fileName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileName)));
        }
    }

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

    public static TrackItem From(CueSheet sheet, CueTrack track, string sourceFile, string fileName)
    {
        string performer = track.Performer ?? sheet.Performer ?? string.Empty;

        // Always show the full cue time ("mm:ss:ff") with leading zeros so rows stay aligned.
        string startText = track.Start.ToString();

        return new TrackItem
        {
            TrackNumber = track.Number,
            IsAudio = track.IsAudio,
            Number = track.Number.ToString("00", CultureInfo.InvariantCulture),
            FileName = fileName,
            Subtitle = performer,
            Start = startText,
            SourceFile = sourceFile,
            Status = track.IsAudio ? string.Empty : "Data track — skipped",
        };
    }
}
