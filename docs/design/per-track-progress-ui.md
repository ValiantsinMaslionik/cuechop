# Per-Track Progress in the Track List — UI Spec

> **Status:** proposal (design only — no code changes yet)
> **Scope:** `src/CueChop` WinUI app — `TrackItem`, the track-list row template in `MainWindow.xaml`, and the progress plumbing in `MainWindow.xaml.cs`.
> **Depends on:** the new per-track `SplitProgress` contract from [`parallel-split-architecture.md`](./parallel-split-architecture.md) (`TrackIndex` + `SplitTrackPhase` + `TrackFraction`).

## 1. Goal

While a split runs, **every audio track row shows its own live progress** — phase text plus a thin per-row progress bar — instead of the current single "current track" status. Terminal states keep their existing wording so the UI smoke suite and user expectations stay intact:

`Queued` · `Splitting…` · `Verifying…` · `Done ✓` · `Done` · `Failed` · `Cancelled` · `Not written` · `Data track — skipped`

The global `SplitProgressBar` above the track list stays, but now reflects the **sum of all rows' progress** rather than one track's fraction.

## 2. Why the Current Model Doesn't Scale

- `OnSplitProgress` finds the row with `_tracks.FirstOrDefault(t => t.TrackNumber == progress.CurrentTrack.TrackNumber)`. With parallel tracks several rows are active at once, and worse: **`TrackNumber` is not unique** on multi-`FILE` sheets (two files both have tracks 01, 02, …), so the lookup can light up the wrong row. The new contract keys rows by **plan index** (`TrackIndex`), which is unique and stable — this fixes the latent bug for free.
- `SplitProgress.OverallFraction` assumes one active track; the UI must aggregate per-row state itself.

## 3. Model — `TrackItem` Additions

Drive the row from two observable properties instead of a string state machine:

```csharp
public sealed class TrackItem : INotifyPropertyChanged
{
    // existing: TrackNumber, IsAudio, Number, Columns, FileName, Start, SourceFile, Status, StatusVisibility

    /// <summary>Live phase of this row during a run; null when idle/queued/finished.</summary>
    public SplitTrackPhase? Phase { get; set; }      // raises PropertyChanged

    /// <summary>0..1 progress within the current phase; drives the row bar.</summary>
    public double Fraction { get; set; }             // raises PropertyChanged

    // Derived (recomputed when Phase/Fraction change):
    public Visibility ProgressVisibility =>
        Phase is SplitTrackPhase.Splitting or SplitTrackPhase.Verifying
            ? Visibility.Visible
            : Visibility.Collapsed;

    public double RowProgressPercent => Fraction * 100;   // for the row ProgressBar (0..100)
}
```

- `Status` stays as-is and remains the single visible text; the split-run handler sets it from the phase (mapping in §4). This keeps XAML bindings, smoke-suite expectations, and the "Done ✓" logic untouched.
- **Alternative considered (minimal diff):** keep only the `Status` string and add a single `double? RowProgress` (null = hidden bar). Rejected: two independent sources of truth (string + number) drift; the phase-driven model derives both from one state and makes "hide the bar when not active" trivial.
- Percent-in-text variant (`Splitting 42%`) was considered and **not** chosen: it forces text updates on every fraction tick (flicker, more `PropertyChanged` traffic) for little gain in a 32-px row — the bar conveys percent visually. Easy to add later if wanted.

## 4. Progress Plumbing (`MainWindow.xaml.cs`)

`SplitAsync` is already awaited inside `Task.Run`, and `Progress<T>` created on the UI thread marshals callbacks back — that stays. The handler becomes index-keyed and phase-driven:

```csharp
private void OnSplitProgress(SplitProgress progress)
{
    if (!_isSplitting)
        return;

    TrackItem track = _tracks[progress.TrackIndex];   // direct index — O(1), unique
    track.Fraction = progress.TrackFraction;
    track.Phase = progress.Phase;
    track.Status = progress.Phase switch
    {
        SplitTrackPhase.Splitting => progress.TrackFraction > 0 ? "Splitting…" : "Starting…",
        SplitTrackPhase.Verifying => "Verifying…",
        SplitTrackPhase.Done      => progress.Track.Verified == true ? "Done ✓" : "Done",
        SplitTrackPhase.Failed    => "Failed",
        _                         => track.Status,
    };

    UpdateGlobalProgress();
}
```

Notes:

- **Terminal reports carry the verified flag.** The `Done` phase needs to know whether the track verified sample-exact so the row can show `Done ✓` the moment it finishes (today this only happens at run end via `ApplyFinalStatuses`). `SplitTrackResult.Verified` is `bool?`; the service's terminal progress report should therefore include it — simplest is to reuse the existing `Error` slot pattern and add an optional `bool? Verified = null` to `SplitProgress` (set on `Done`), or have the UI read it from the final `SplitResult` as today and treat live `Done` as plain `Done`. **Recommendation:** add `Verified` to the terminal report — rows light up correctly during the run, and `ApplyFinalStatuses` remains the authoritative end-of-run pass.
- `ApplyFinalStatuses(SplitResult)` stays as the final reconciliation pass (it already maps `Verified == true` → `Done ✓`); it also covers rows whose terminal event was missed.
- Cancellation / pre-flight failure paths keep their existing loops that mark unfinished rows `Cancelled` / `Not written` — with the phase model they additionally reset `Phase = null` so row bars hide.
- **Batch:** `OnBatchProgress` keeps its `(sheetIndex + sheetFraction) / sheetCount` global math, but `sheetFraction` is now computed from the rows (§5) instead of `SplitProgress.OverallFraction`. The per-sheet `Progress<T>` wrapper is unchanged in shape, keyed by track index within the sheet.

## 5. Global Progress Bar

With no meaningful `OverallFraction` anymore, the UI computes it from its own rows:

```csharp
double SumFractions() => _tracks.Sum(t =>
    t.Phase is SplitTrackPhase.Verifying or SplitTrackPhase.Done or SplitTrackPhase.Failed ? 1.0
    : t.Phase is SplitTrackPhase.Splitting ? t.Fraction
    : 0.0);

void UpdateGlobalProgress() =>
    SplitProgressBar.Value = _tracks.Count == 0 ? 0 : SumFractions() / _tracks.Count * 100;
```

- Queued rows contribute 0; splitting rows their fraction; rows past the split — verifying, done, failed — contribute 1. Backends report verification without a granular fraction (`Verifying` is always 0), so counting a verifying row's write share keeps the bar from rewinding when a track moves from `Splitting` to `Verifying`. The bar moves monotonically as tracks finish, whichever order they finish in.
- This is O(tracks) per update; with ≤ a few hundred rows and the §6 throttle, that is negligible. (If ever needed, maintain a running sum incremented on phase transitions.)
- Batch mode composes it per sheet as in §4.

## 6. Row Layout (XAML)

The Status cell (column 3) of each row template becomes a two-line stack; everything else in the row is unchanged:

```xml
<StackPanel Grid.Column="3" VerticalAlignment="Center" Spacing="2">
    <TextBlock Text="{x:Bind Status, Mode=OneWay}"
               Visibility="{x:Bind StatusVisibility, Mode=OneWay}"
               Foreground="{ThemeResource TextFillColorSecondaryBrush}"
               FontSize="14" />
    <ProgressBar Minimum="0"
                 Maximum="100"
                 Value="{x:Bind RowProgressPercent, Mode=OneWay}"
                 Visibility="{x:Bind ProgressVisibility, Mode=OneWay}"
                 Height="3"
                 VerticalAlignment="Stretch" />
</StackPanel>
```

- The 3-px bar reads as an underline-style activity indicator rather than a heavy control; it appears only while the row is `Splitting`/`Verifying` and disappears on any terminal state.
- `Verifying` uses the same bar (the phase text already says `Verifying…`); a distinct accent for verifying is a possible polish, not required.
- Row height: the track list rows are fixed-height today — confirm the extra 3-px bar + 2-px spacing fits, or overlay the bar on the row's bottom edge (absolute-positioned `Border`/`ProgressBar` inside the row `Grid`) if not. The overlay variant keeps row metrics pixel-identical and is the fallback.
- `TrackListColumns.StatusWidth` may need a slightly larger default so `Verifying…` + bar don't crowd the Time column; verify visually.

## 7. Throttling and UI Responsiveness

- Core-side throttling (per-track forwarder gate: phase change, ≥ 0.02 fraction delta, or ≥ 250 ms — see architecture spec §4.3) bounds the event rate at the source.
- `Progress<T>` already serializes callbacks onto the UI thread, so row updates can't race; with the gate, a degree-4 run produces at most ~16 updates/second worst case — smooth without flooding.
- No additional dispatcher-side coalescing is proposed; if profiling ever shows jank with very large track lists, batch row writes inside a single `DispatcherQueue.TryEnqueue` per flush tick.

## 8. Testing

- **Unit-level (no UI):** `TrackItem` phase/fraction derivation tests (`ProgressVisibility`, `RowProgressPercent`) — trivial but cheap.
- **UI smoke (`tests/UiSmoke/run-ui-smoke.ps1`):** status strings are intentionally unchanged (§1), so existing assertions should hold. Add one scenario check: during a multi-track PCM split, at least one row shows `Splitting…`/`Verifying…` while another shows `Done`/`Done ✓` (proves rows advance independently) — via UI Automation on the status text, tolerant of timing.
- **Manual:** watch a large album (30+ tracks) split with verification on — bars animate per row, global bar climbs monotonically, cancel leaves no stuck bars.

## 9. Out of Scope

- Per-row percent text, ETA/speed display, or per-track pause/cancel buttons.
- Animated indeterminate bars (the fraction is always known — PCM and ffmpeg both report progress; only exotic backends would need indeterminate mode).
- Batch queue view / per-sheet progress beyond the existing banner.
