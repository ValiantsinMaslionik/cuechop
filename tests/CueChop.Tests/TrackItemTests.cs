using CueChop.Core;
using Microsoft.UI.Xaml;

namespace CueChop.Tests;

/// <summary>
/// Unit tests for the row model's progress derivations (per-track-progress-ui spec §3/§8):
/// the row bar shows only while a track is actively splitting or verifying, and the bar
/// value is the within-phase fraction scaled to 0..100.
/// </summary>
public sealed class TrackItemTests
{
    private static TrackItem CreateItem() => new()
    {
        Number = "01",
        Columns = new TrackListColumns(),
        Start = "00:00:00",
        SourceFile = "album.wav",
    };

    [Fact]
    public void ProgressVisibility_Collapsed_WhenIdleOrTerminal()
    {
        TrackItem item = CreateItem();

        // Idle/queued: no phase yet.
        Assert.Equal(Visibility.Collapsed, item.ProgressVisibility);

        item.Phase = SplitTrackPhase.Done;
        Assert.Equal(Visibility.Collapsed, item.ProgressVisibility);

        item.Phase = SplitTrackPhase.Failed;
        Assert.Equal(Visibility.Collapsed, item.ProgressVisibility);

        item.Phase = null;
        Assert.Equal(Visibility.Collapsed, item.ProgressVisibility);
    }

    [Fact]
    public void ProgressVisibility_Visible_WhenSplittingOrVerifying()
    {
        TrackItem item = CreateItem();

        item.Phase = SplitTrackPhase.Splitting;
        Assert.Equal(Visibility.Visible, item.ProgressVisibility);

        item.Phase = SplitTrackPhase.Verifying;
        Assert.Equal(Visibility.Visible, item.ProgressVisibility);
    }

    [Fact]
    public void RowProgressPercent_ScalesFractionToHundred()
    {
        TrackItem item = CreateItem();

        item.Fraction = 0.5;
        Assert.Equal(50, item.RowProgressPercent);

        item.Fraction = 1;
        Assert.Equal(100, item.RowProgressPercent);
    }

    [Fact]
    public void PhaseAndFraction_RaisePropertyChangedForDerivedValues()
    {
        TrackItem item = CreateItem();
        List<string> changed = [];
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);

        item.Phase = SplitTrackPhase.Splitting;
        item.Fraction = 0.5;

        Assert.Contains(nameof(TrackItem.Phase), changed);
        Assert.Contains(nameof(TrackItem.ProgressVisibility), changed);
        Assert.Contains(nameof(TrackItem.Fraction), changed);
        Assert.Contains(nameof(TrackItem.RowProgressPercent), changed);
    }
}
