using System.ComponentModel;
using System.Globalization;
using CueChop.Core;
using Microsoft.UI.Xaml;

namespace CueChop;

/// <summary>Display model for one row in the track list.</summary>
public sealed class TrackItem : INotifyPropertyChanged
{
    private string _status = string.Empty;
    private string _fileName = string.Empty;
    private SplitTrackPhase? _phase;
    private double _fraction;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int TrackNumber { get; init; }

    public bool IsAudio { get; init; } = true;

    public required string Number { get; init; }

    /// <summary>Shared column widths so every row follows the header's column sizes.</summary>
    public required TrackListColumns Columns { get; init; }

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

    /// <summary>Live phase of this row during a split run; null when idle, queued, or finished.</summary>
    public SplitTrackPhase? Phase
    {
        get => _phase;
        set
        {
            if (_phase == value)
            {
                return;
            }

            _phase = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Phase)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProgressVisibility)));
        }
    }

    /// <summary>0..1 progress within the current phase; drives the row's progress bar.</summary>
    public double Fraction
    {
        get => _fraction;
        set
        {
            if (_fraction == value)
            {
                return;
            }

            _fraction = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Fraction)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowProgressPercent)));
        }
    }

    /// <summary>The row's progress bar shows only while the track is actively being written or verified.</summary>
    public Visibility ProgressVisibility =>
        Phase is SplitTrackPhase.Splitting or SplitTrackPhase.Verifying
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>The row's progress bar value (0..100).</summary>
    public double RowProgressPercent => Fraction * 100;

    public static TrackItem From(CueTrack track, string sourceFile, string fileName, TrackListColumns columns)
    {
        // Always show the full cue time ("mm:ss:ff") with leading zeros so rows stay aligned.
        string startText = track.Start.ToString();

        return new TrackItem
        {
            TrackNumber = track.Number,
            IsAudio = track.IsAudio,
            Number = track.Number.ToString("00", CultureInfo.InvariantCulture),
            Columns = columns,
            FileName = fileName,
            Start = startText,
            SourceFile = sourceFile,
            Status = track.IsAudio ? string.Empty : "Data track — skipped",
        };
    }
}
