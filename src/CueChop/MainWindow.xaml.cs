using System.Diagnostics;
using System.IO;
using CueChop.Core;
using CueChop.Core.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace CueChop;

public sealed partial class MainWindow : Window
{
    private readonly List<TrackItem> _tracks = [];

    // The audio rows of _tracks in plan order. Progress reports key rows by their index in the
    // audio-track list (data tracks such as MODE1/2352 are excluded from the plan), so progress
    // lookups must use this list rather than _tracks.
    private readonly List<TrackItem> _audioRows = [];

    private List<string> _batchQueue = [];
    private CueSheet? _sheet;
    private string? _cuePath;
    private string? _outputDirectory;
    private string? _lastOutputDirectory;
    private CancellationTokenSource? _splitCts;
    private bool _isSplitting;

    public TrackListColumns Columns { get; } = new();

    public MainWindow()
    {
        InitializeComponent();

        NameTemplateBox.PlaceholderText = TrackFileNameBuilder.DefaultTemplate;
        NameTemplateHint.Text = "Tokens: {track}, {track:00}, {title}, {performer}, {album}. Leave empty to use the default.";

        // The window/taskbar icon needs the .ico file on disk next to the app (bundled content).
        try
        {
            var candidates = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, "Assets", "cuechop.ico"),
                Path.Combine(AppContext.BaseDirectory, "cuechop.ico"),
            };
            if (Environment.ProcessPath is { } processPath
                && Path.GetDirectoryName(processPath) is { } exeDirectory)
            {
                candidates.Add(Path.Combine(exeDirectory, "Assets", "cuechop.ico"));
                candidates.Add(Path.Combine(exeDirectory, "cuechop.ico"));
            }

            string? iconPath = candidates.FirstOrDefault(File.Exists);
            if (iconPath is not null)
            {
                AppWindow.SetIcon(iconPath);
            }
        }
        catch
        {
            // The icon is cosmetic; the app must still start when it cannot be loaded.
        }

        Title = "CueChop";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1080, 820));
    }

    private void HeaderText_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        AppIconImage.Width = e.NewSize.Height;
        AppIconImage.Height = e.NewSize.Height;
    }

    private void ColumnResizer_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string column })
        {
            Columns.Resize(column, e.HorizontalChange);
        }
    }

    private void TrackListHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double spacing = TrackListHeader.ColumnSpacing * 5;
        Columns.SetAvailableWidth(e.NewSize.Width - TrackListHeader.Padding.Left - TrackListHeader.Padding.Right - spacing);
    }

    private async void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSplitting)
        {
            return;
        }

        FileOpenPicker picker = new()
        {
            SuggestedStartLocation = PickerLocationId.MusicLibrary,
            ViewMode = PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".cue");

        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        try
        {
            IReadOnlyList<StorageFile>? files = await picker.PickMultipleFilesAsync();
            if (files is { Count: > 0 })
            {
                OpenCueSheets(files.Select(f => f.Path).ToArray());
            }
        }
        catch (Exception ex)
        {
            ShowMessage(InfoBarSeverity.Error, "Could not open the cue sheet", ex.Message);
        }
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!_isSplitting && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (_isSplitting || !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
        List<StorageFile> cueFiles = items.OfType<StorageFile>()
            .Where(f => string.Equals(f.FileType, ".cue", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (cueFiles.Count == 0)
        {
            StorageFile? first = items.OfType<StorageFile>().FirstOrDefault();
            if (first is null)
            {
                ShowMessage(InfoBarSeverity.Error, "Could not open the cue sheet", "Drop a .cue file to open it.");
                return;
            }

            cueFiles.Add(first);
        }

        OpenCueSheets(cueFiles.Select(f => f.Path).ToArray());
    }

    /// <summary>
    /// Opens one cue sheet, or several: the first is shown immediately and the rest are queued for a
    /// batch split that writes each sheet's tracks next to that sheet's own cue file.
    /// </summary>
    public void OpenCueSheets(IReadOnlyList<string> paths)
    {
        if (_isSplitting)
        {
            return;
        }

        var cues = new List<string>();
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (cues.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            cues.Add(fullPath);
        }

        if (cues.Count == 0)
        {
            return;
        }

        OpenCueSheet(cues[0]);
        for (int i = 1; i < cues.Count; i++)
        {
            _batchQueue.Add(cues[i]);
        }

        UpdateBatchBanner();
    }

    /// <summary>Parses a cue sheet and shows its tracks. Parse errors are surfaced in the error banner.</summary>
    public void OpenCueSheet(string path)
    {
        if (_isSplitting)
        {
            return;
        }

        _batchQueue.Clear();
        UpdateBatchBanner();
        LoadSheet(path);
    }

    private void LoadSheet(string path)
    {
        CueSheet sheet;
        try
        {
            sheet = CueParser.ParseFile(path);
        }
        catch (Exception ex) when (ex is CueParseException or IOException or UnauthorizedAccessException)
        {
            ShowMessage(InfoBarSeverity.Error, "Could not open the cue sheet", ex.Message);
            return;
        }

        _sheet = sheet;
        _cuePath = Path.GetFullPath(path);
        _tracks.Clear();
        _audioRows.Clear();
        TracksList.Items.Clear();
        foreach (CueFile file in sheet.Files)
        {
            foreach (CueTrack track in file.Tracks)
            {
                string title = string.IsNullOrWhiteSpace(track.Title)
                    ? $"Track {track.Number:00}"
                    : track.Title.Trim();
                TrackItem item = TrackItem.From(track, file.Name, title, Columns);
                _tracks.Add(item);
                if (track.IsAudio)
                {
                    _audioRows.Add(item);
                }

                // Add through Items rather than ItemsSource: CsWinRT's Native AOT support does not
                // expose managed collections such as ObservableCollection<T> as IBindableVector.
                TracksList.Items.Add(item);
            }
        }

        string fileName = Path.GetFileName(path);
        string albumTitle = string.IsNullOrWhiteSpace(sheet.Title)
            ? Path.GetFileNameWithoutExtension(path)
            : sheet.Title;

        AlbumTitleText.Text = albumTitle;
        AlbumPerformerText.Text = sheet.Performer ?? string.Empty;
        AlbumPerformerText.Visibility = string.IsNullOrWhiteSpace(sheet.Performer) ? Visibility.Collapsed : Visibility.Visible;
        TrackCountText.Text = sheet.TrackCount == 1 ? "1 track" : $"{sheet.TrackCount} tracks";
        SourceFileText.Text = string.Join(", ", sheet.Files.Select(f => f.Name));

        SetDefaultOutputDirectory();

        if (!_isSplitting)
        {
            SplitProgressBar.Value = 0;
            SplitProgressBar.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
            OpenOutputButton.Visibility = Visibility.Collapsed;
            _lastOutputDirectory = null;
            SplitButton.IsEnabled = true;
        }

        ErrorBar.IsOpen = false;
        EmptyState.Visibility = Visibility.Collapsed;
        LoadedState.Visibility = Visibility.Visible;
        ApplyNameTemplate();

        StatusText.Text = $"Loaded {fileName} — {sheet.TrackCount} tracks from {sheet.Files.Count} source file(s)";
        Title = $"{albumTitle} — CueChop";
        AppTitleBar.Title = Title;
    }

    private void ApplyTemplateButton_Click(object sender, RoutedEventArgs e) => ApplyNameTemplate(showError: true);

    private string? SelectedNameTemplate =>
        string.IsNullOrWhiteSpace(NameTemplateBox.Text) ? null : NameTemplateBox.Text.Trim();

    private void ApplyNameTemplate(bool showError = false)
    {
        if (_sheet is null)
        {
            return;
        }

        try
        {
            SplitPlan plan = SplitPlanner.CreatePlan(_sheet, PregapHandling.RemoveGaps, SelectedNameTemplate);
            for (int i = 0; i < _tracks.Count && i < plan.Tracks.Count; i++)
            {
                _tracks[i].FileName = plan.Tracks[i].OutputFileName;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            if (showError)
            {
                ShowMessage(InfoBarSeverity.Error, "Could not apply the name template", ex.Message);
            }
        }
    }

    private void OpenOutputButton_Click(object sender, RoutedEventArgs e)
    {
        string? directory = _lastOutputDirectory;
        if (directory is null)
        {
            return;
        }

        if (!Directory.Exists(directory))
        {
            OpenOutputButton.Visibility = Visibility.Collapsed;
            _lastOutputDirectory = null;
            ShowMessage(InfoBarSeverity.Warning, "Output folder not found", $"The folder no longer exists: {directory}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowMessage(InfoBarSeverity.Error, "Could not open the output folder", ex.Message);
        }
    }

    private void UpdateBatchBanner()
    {
        if (_batchQueue.Count == 0)
        {
            BatchBar.Visibility = Visibility.Collapsed;
            return;
        }

        BatchText.Text = _batchQueue.Count == 1
            ? "1 more cue sheet is queued — it will split into its own folder next to its cue."
            : $"{_batchQueue.Count} more cue sheets are queued — each splits into its own folder next to its cue.";
        BatchBar.Visibility = Visibility.Visible;
    }

    private void BatchClearButton_Click(object sender, RoutedEventArgs e)
    {
        _batchQueue.Clear();
        UpdateBatchBanner();
    }

    private void SetDefaultOutputDirectory()
    {
        // By default tracks are written next to the cue sheet; the picker can override this.
        _outputDirectory = Path.GetDirectoryName(_cuePath!) ?? Environment.CurrentDirectory;
        OutputFolderBox.Text = _outputDirectory;
    }

    private async void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSplitting)
        {
            return;
        }

        FolderPicker picker = new()
        {
            SuggestedStartLocation = PickerLocationId.MusicLibrary,
        };
        picker.FileTypeFilter.Add("*");

        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        try
        {
            StorageFolder? folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                _outputDirectory = folder.Path;
                OutputFolderBox.Text = folder.Path;
            }
        }
        catch (Exception ex)
        {
            ShowMessage(InfoBarSeverity.Error, "Could not choose the output folder", ex.Message);
        }
    }

    private async void SplitButton_Click(object sender, RoutedEventArgs e)
    {
        await StartSplitAsync();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_splitCts is { IsCancellationRequested: false })
        {
            CancelButton.IsEnabled = false;
            StatusText.Text = "Cancelling…";
            _splitCts.Cancel();
        }
    }

    private async Task StartSplitAsync()
    {
        if (_isSplitting || _cuePath is null)
        {
            return;
        }

        if (_batchQueue.Count > 0)
        {
            await StartBatchSplitAsync();
            return;
        }

        if (string.IsNullOrWhiteSpace(_outputDirectory))
        {
            ShowMessage(InfoBarSeverity.Error, "Could not split the album", "Choose an output folder first.");
            return;
        }

        SplitOptions options = new(
            OutputDirectory: _outputDirectory,
            Pregap: PregapHandling.RemoveGaps,
            NameTemplate: SelectedNameTemplate,
            OverwriteExisting: OverwriteCheck.IsChecked == true,
            VerifyIntegrity: VerifyCheck.IsChecked == true);

        // Managed PCM handling comes first; ffmpeg handles everything else when it is installed.
        SplitService service = new(BuildSplitters());
        using CancellationTokenSource cts = new();
        _splitCts = cts;

        ErrorBar.IsOpen = false;
        OpenOutputButton.Visibility = Visibility.Collapsed;
        _lastOutputDirectory = null;
        SetBusy(true);
        SplitProgressBar.Value = 0;
        SplitProgressBar.Visibility = Visibility.Visible;
        foreach (TrackItem track in _tracks)
        {
            track.Phase = null;
            track.Fraction = 0;
            track.Status = track.IsAudio ? "Queued" : "Data track — skipped";
        }

        StatusText.Text = "Starting split…";

        // Progress<T> is created on the UI thread, so its callbacks are marshalled back to the UI thread.
        IProgress<SplitProgress> progress = new Progress<SplitProgress>(OnSplitProgress);

        try
        {
            SplitResult result = await Task.Run(() => service.SplitAsync(_cuePath, options, progress, cts.Token));

            ApplyFinalStatuses(result);
            SplitProgressBar.Value = 100;

            if (result.SucceededCount > 0)
            {
                _lastOutputDirectory = options.OutputDirectory;
                OpenOutputButton.Visibility = Visibility.Visible;
            }

            if (result.Succeeded)
            {
                string message = result.Tracks.Count == 1 ? "Wrote 1 track" : $"Wrote all {result.Tracks.Count} tracks";
                string verified = result.Tracks.Any(t => t.Verified == true) ? " · cuts verified sample-exact" : string.Empty;
                StatusText.Text = $"{message} to {options.OutputDirectory}{verified}";
            }
            else
            {
                StatusText.Text = $"Wrote {result.SucceededCount} of {result.Tracks.Count} tracks to {options.OutputDirectory}";
                string details = string.Join(
                    Environment.NewLine,
                    result.Failures.Take(6).Select(f => $"Track {f.TrackNumber:00} ({f.Title}): {f.Error}"));
                if (result.FailedCount > 6)
                {
                    details += Environment.NewLine + $"…and {result.FailedCount - 6} more.";
                }

                ShowMessage(InfoBarSeverity.Warning, $"{result.FailedCount} of {result.Tracks.Count} tracks could not be written", details);
            }
        }
        catch (OperationCanceledException)
        {
            foreach (TrackItem track in _tracks)
            {
                if (track.IsAudio && track.Status is not ("Done" or "Done ✓" or "Failed"))
                {
                    track.Status = "Cancelled";
                    track.Phase = null;
                }
            }

            SplitProgressBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "Split cancelled.";
        }
        catch (Exception ex) when (ex is CueParseException or AudioSplitException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            foreach (TrackItem track in _tracks)
            {
                if (track.IsAudio && track.Status is not ("Done" or "Done ✓" or "Failed" or "Cancelled"))
                {
                    track.Status = "Not written";
                    track.Phase = null;
                }
            }

            SplitProgressBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "Split failed — nothing was written.";
            ShowMessage(InfoBarSeverity.Error, "Could not split the album", ex.Message);
        }
        catch (Exception ex)
        {
            SplitProgressBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "Split failed — nothing was written.";
            ShowMessage(InfoBarSeverity.Error, "Could not split the album", ex.Message);
        }
        finally
        {
            _splitCts = null;
            SetBusy(false);
        }
    }

    private static List<IAudioSplitter> BuildSplitters()
    {
        // Managed PCM handling comes first; ffmpeg handles everything else when it is installed.
        List<IAudioSplitter> splitters = [new PcmAudioSplitter()];
        FfmpegTools? ffmpeg = FfmpegLocator.Locate();
        if (ffmpeg is not null)
        {
            splitters.Add(new FfmpegAudioSplitter(ffmpeg));
        }

        return splitters;
    }

    /// <summary>
    /// Splits every queued cue sheet in sequence. Each sheet's tracks are written next to that
    /// sheet's own cue file, and the track list is re-populated per sheet as the batch runs.
    /// </summary>
    private async Task StartBatchSplitAsync()
    {
        List<string> queue = [_cuePath!, .. _batchQueue];
        SplitService service = new(BuildSplitters());
        using CancellationTokenSource cts = new();
        _splitCts = cts;

        ErrorBar.IsOpen = false;
        OpenOutputButton.Visibility = Visibility.Collapsed;
        _lastOutputDirectory = null;
        SetBusy(true);
        SplitProgressBar.Value = 0;
        SplitProgressBar.Visibility = Visibility.Visible;

        int writtenTracks = 0;
        int totalTracks = 0;
        var failures = new List<string>();

        try
        {
            for (int index = 0; index < queue.Count; index++)
            {
                string cuePath = queue[index];
                cts.Token.ThrowIfCancellationRequested();

                // Show the next sheet while the batch runs; keep the busy UI state intact.
                LoadSheet(cuePath);
                _batchQueue = queue.Skip(index + 1).ToList();
                UpdateBatchBanner();
                foreach (TrackItem track in _tracks)
                {
                    track.Phase = null;
                    track.Fraction = 0;
                    track.Status = track.IsAudio ? "Queued" : "Data track — skipped";
                }

                StatusText.Text = $"Batch: sheet {index + 1} of {queue.Count} — {Path.GetFileNameWithoutExtension(cuePath)}";

                string cueDirectory = Path.GetDirectoryName(Path.GetFullPath(cuePath)) ?? Environment.CurrentDirectory;
                SplitOptions options = new(
                    OutputDirectory: cueDirectory,
                    Pregap: PregapHandling.RemoveGaps,
                    NameTemplate: SelectedNameTemplate,
                    OverwriteExisting: OverwriteCheck.IsChecked == true,
                    VerifyIntegrity: VerifyCheck.IsChecked == true);

                // Progress<T> is created on the UI thread, so callbacks are marshalled back to the UI thread.
                int sheetIndex = index;
                IProgress<SplitProgress> progress = new Progress<SplitProgress>(p => OnBatchProgress(sheetIndex, queue.Count, p));

                try
                {
                    SplitResult result = await Task.Run(() => service.SplitAsync(cuePath, options, progress, cts.Token));

                    ApplyFinalStatuses(result);
                    writtenTracks += result.SucceededCount;
                    totalTracks += result.Tracks.Count;
                    foreach (SplitTrackResult failure in result.Failures)
                    {
                        failures.Add($"{Path.GetFileNameWithoutExtension(cuePath)}: track {failure.TrackNumber:00} ({failure.Title}): {failure.Error}");
                    }
                }
                catch (Exception ex) when (ex is CueParseException or AudioSplitException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    failures.Add($"{Path.GetFileName(cuePath)}: {ex.Message}");
                    foreach (TrackItem track in _tracks)
                    {
                        if (track.IsAudio && track.Status is not ("Done" or "Done ✓" or "Failed"))
                        {
                            track.Status = "Not written";
                            track.Phase = null;
                        }
                    }
                }
            }

            SplitProgressBar.Value = 100;
            _batchQueue = [];
            UpdateBatchBanner();

            if (failures.Count == 0)
            {
                StatusText.Text = queue.Count == 1
                    ? "Batch split finished — wrote 1 track"
                    : $"Batch split finished — wrote all {totalTracks} tracks from {queue.Count} cue sheets";
            }
            else
            {
                StatusText.Text = $"Batch split finished — wrote {writtenTracks} of {totalTracks} tracks from {queue.Count} cue sheets";
                string details = string.Join(Environment.NewLine, failures.Take(6));
                if (failures.Count > 6)
                {
                    details += Environment.NewLine + $"…and {failures.Count - 6} more.";
                }

                ShowMessage(InfoBarSeverity.Warning, $"{failures.Count} failure(s) across the batch", details);
            }
        }
        catch (OperationCanceledException)
        {
            foreach (TrackItem track in _tracks)
            {
                if (track.IsAudio && track.Status is not ("Done" or "Done ✓" or "Failed"))
                {
                    track.Status = "Cancelled";
                    track.Phase = null;
                }
            }

            SplitProgressBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "Batch split cancelled.";
        }
        catch (Exception ex)
        {
            SplitProgressBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "Batch split failed.";
            ShowMessage(InfoBarSeverity.Error, "Could not split the batch", ex.Message);
        }
        finally
        {
            _splitCts = null;
            SetBusy(false);
        }
    }

    private void OnBatchProgress(int sheetIndex, int sheetCount, SplitProgress progress)
    {
        if (!_isSplitting)
        {
            return;
        }

        UpdateRowFromProgress(progress);

        double sheetFraction = _audioRows.Count == 0 ? 0 : SumFractions() / _audioRows.Count;
        SplitProgressBar.Value = (sheetIndex + sheetFraction) / sheetCount * 100;
        StatusText.Text = $"Sheet {sheetIndex + 1} of {sheetCount} — {FinishedRowCount()} of {_audioRows.Count} tracks finished…";
    }

    private void OnSplitProgress(SplitProgress progress)
    {
        if (!_isSplitting)
        {
            return;
        }

        UpdateRowFromProgress(progress);
        UpdateGlobalProgress();
        StatusText.Text = $"Splitting — {FinishedRowCount()} of {_audioRows.Count} tracks finished…";
    }

    /// <summary>
    /// Applies one per-track progress report to its row. <paramref name="progress"/> keys rows by
    /// their position in the audio-track list, so the lookup goes through <see cref="_audioRows"/>
    /// — <see cref="_tracks"/> also holds data-track rows ("Data track — skipped") that are not
    /// part of the plan's audio list.
    /// </summary>
    private void UpdateRowFromProgress(SplitProgress progress)
    {
        if (progress.TrackIndex < 0 || progress.TrackIndex >= _audioRows.Count)
        {
            return;
        }

        TrackItem track = _audioRows[progress.TrackIndex];
        track.Fraction = progress.TrackFraction;
        track.Phase = progress.Phase;
        track.Status = progress.Phase switch
        {
            SplitTrackPhase.Splitting => progress.TrackFraction > 0 ? "Splitting…" : "Starting…",
            SplitTrackPhase.Verifying => "Verifying…",
            SplitTrackPhase.Done => progress.Verified == true ? "Done ✓" : "Done",
            SplitTrackPhase.Failed => "Failed",
            _ => track.Status,
        };
    }

    /// <summary>
    /// Sums the audio rows' progress: rows past the split (verifying, done, failed) count 1,
    /// splitting rows their fraction, queued rows 0. Backends report verification without a
    /// granular fraction, so counting a verifying row's write share keeps the global bar from
    /// rewinding when a track moves from Splitting to Verifying. Data-track rows are excluded —
    /// they never run, so counting them would cap the bar below 100%.
    /// </summary>
    private double SumFractions() => _audioRows.Sum(t =>
        t.Phase is SplitTrackPhase.Verifying or SplitTrackPhase.Done or SplitTrackPhase.Failed ? 1.0
        : t.Phase is SplitTrackPhase.Splitting ? t.Fraction
        : 0.0);

    private int FinishedRowCount() => _audioRows.Count(t => t.Phase is SplitTrackPhase.Done or SplitTrackPhase.Failed);

    private void UpdateGlobalProgress() =>
        SplitProgressBar.Value = _audioRows.Count == 0 ? 0 : SumFractions() / _audioRows.Count * 100;

    private void ApplyFinalStatuses(SplitResult result)
    {
        // result.Tracks is in plan order (audio tracks only), so it lines up one-to-one with
        // _audioRows. Keying rows by TrackNumber instead would break on multi-FILE sheets,
        // where track numbers repeat across files.
        for (int i = 0; i < result.Tracks.Count && i < _audioRows.Count; i++)
        {
            SplitTrackResult outcome = result.Tracks[i];
            TrackItem track = _audioRows[i];
            track.Status = outcome.Succeeded
                ? (outcome.Verified == true ? "Done ✓" : "Done")
                : "Failed";
        }
    }

    private void SetBusy(bool busy)
    {
        _isSplitting = busy;
        OpenButton.IsEnabled = !busy;
        BrowseButton.IsEnabled = !busy;
        NameTemplateBox.IsEnabled = !busy;
        ApplyTemplateButton.IsEnabled = !busy;
        SplitButton.IsEnabled = !busy;
        OverwriteCheck.IsEnabled = !busy;
        VerifyCheck.IsEnabled = !busy;
        OpenOutputButton.IsEnabled = !busy;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
    }

    private void ShowMessage(InfoBarSeverity severity, string title, string message)
    {
        ErrorBar.Severity = severity;
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }
}
