using System.ComponentModel;
using Microsoft.UI.Xaml;

namespace CueSplit;

/// <summary>Shared widths of the track list columns, updated by the header resize grips.</summary>
public sealed class TrackListColumns : INotifyPropertyChanged
{
    private const double MinNumberWidth = 56;
    private const double MinFileWidth = 120;
    private const double MinSourceWidth = 80;
    private const double MinStatusWidth = 80;
    private const double MinTimeWidth = 64;

    private GridLength _numberWidth = new(76);
    private GridLength _fileWidth = new(360);
    private GridLength _sourceWidth = new(220);
    private GridLength _statusWidth = new(160);
    private GridLength _timeWidth = new(80);
    private double _availableWidth = double.PositiveInfinity;

    public event PropertyChangedEventHandler? PropertyChanged;

    public GridLength NumberWidth
    {
        get => _numberWidth;
        private set => SetWidth(ref _numberWidth, value.Value, nameof(NumberWidth));
    }

    public GridLength FileWidth
    {
        get => _fileWidth;
        private set => SetWidth(ref _fileWidth, value.Value, nameof(FileWidth));
    }

    public GridLength SourceWidth
    {
        get => _sourceWidth;
        private set => SetWidth(ref _sourceWidth, value.Value, nameof(SourceWidth));
    }

    public GridLength StatusWidth
    {
        get => _statusWidth;
        private set => SetWidth(ref _statusWidth, value.Value, nameof(StatusWidth));
    }

    public GridLength TimeWidth
    {
        get => _timeWidth;
        private set => SetWidth(ref _timeWidth, value.Value, nameof(TimeWidth));
    }

    /// <summary>Sets the width available to all fixed columns (excluding column spacing).</summary>
    public void SetAvailableWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 0)
        {
            return;
        }

        _availableWidth = width;
        double otherColumns = _numberWidth.Value + _fileWidth.Value + _sourceWidth.Value + _statusWidth.Value;
        double maxTime = Math.Max(MinTimeWidth, width - otherColumns);
        if (_timeWidth.Value > maxTime)
        {
            TimeWidth = new GridLength(maxTime);
        }
    }

    /// <summary>Resizes <paramref name="column"/> by <paramref name="delta"/> pixels, taking space from the next column.</summary>
    public void Resize(string column, double delta)
    {
        if (delta == 0 || !double.IsFinite(delta))
        {
            return;
        }

        switch (column)
        {
            case "Number":
                ResizePair(ref _numberWidth, nameof(NumberWidth), MinNumberWidth, ref _fileWidth, nameof(FileWidth), MinFileWidth, delta);
                break;
            case "File":
                ResizePair(ref _fileWidth, nameof(FileWidth), MinFileWidth, ref _sourceWidth, nameof(SourceWidth), MinSourceWidth, delta);
                break;
            case "Source":
                ResizePair(ref _sourceWidth, nameof(SourceWidth), MinSourceWidth, ref _statusWidth, nameof(StatusWidth), MinStatusWidth, delta);
                break;
            case "Status":
                ResizePair(ref _statusWidth, nameof(StatusWidth), MinStatusWidth, ref _timeWidth, nameof(TimeWidth), MinTimeWidth, delta);
                break;
            case "Time":
                ResizeLastColumn(delta);
                break;
        }
    }

    private void ResizePair(
        ref GridLength first,
        string firstName,
        double firstMin,
        ref GridLength second,
        string secondName,
        double secondMin,
        double delta)
    {
        double change = Math.Clamp(
            delta,
            -Math.Max(0, first.Value - firstMin),
            Math.Max(0, second.Value - secondMin));
        if (Math.Abs(change) < 0.01)
        {
            return;
        }

        SetWidth(ref first, first.Value + change, firstName);
        SetWidth(ref second, second.Value - change, secondName);
    }

    private void ResizeLastColumn(double delta)
    {
        double otherColumns = _numberWidth.Value + _fileWidth.Value + _sourceWidth.Value + _statusWidth.Value;
        double maxTime = double.IsPositiveInfinity(_availableWidth)
            ? double.PositiveInfinity
            : Math.Max(MinTimeWidth, _availableWidth - otherColumns);
        double change = Math.Clamp(
            delta,
            -Math.Max(0, _timeWidth.Value - MinTimeWidth),
            Math.Max(0, maxTime - _timeWidth.Value));
        if (Math.Abs(change) >= 0.01)
        {
            TimeWidth = new GridLength(_timeWidth.Value + change);
        }
    }

    private void SetWidth(ref GridLength field, double width, string propertyName)
    {
        if (Math.Abs(field.Value - width) < 0.01)
        {
            return;
        }

        field = new GridLength(width);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
