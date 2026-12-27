using System.Diagnostics;
using System.IO;
using CueSplit.Core;
using CueSplit.Core.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace CueSplit;

public sealed partial class MainWindow : Window
{
    private readonly List<TrackItem> _tracks = [];
    private List<string> _batchQueue = [];    private readonly RecentFiles _recent;
    private readonly string _recentStorePath;
    private CueSheet? _sheet;
    private string? _cuePath;
    private string? _outputDirectory;
    private string? _lastOutputDirectory;
    private CancellationTokenSource? _splitCts;
    private bool _isSplitting;

    public MainWindow()
    {
        InitializeComponent();

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        _recentStorePath = Path.Combine(localAppData, "CueSplit", "recent.txt");
        _recent = RecentFiles.Load(_recentStorePath);

        NameTemplateBox.PlaceholderText = TrackFileNameBuilder.DefaultTemplate;
        NameTemplateHint.Text = "Tokens: {track}, {track:00}, {title}, {performer}, {album}. Leave empty to use the default.";
        UpdateRecentButton();

        // The window/taskbar icon needs the .ico file on disk next to the app (bundled content).
        try
        {
            var candidates = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, "Assets", "cuesplit.ico"),
                Path.Combine(AppContext.BaseDirectory, "cuesplit.ico"),
            };
            if (Environment.ProcessPath is { } processPath
                && Path.GetDirectoryName(processPath) is { } exeDirectory)
            {
                candidates.Add(Path.Combine(exeDirectory, "Assets", "cuesplit.ico"));
                candidates.Add(Path.Combine(exeDirectory, "cuesplit.ico"));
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

        Title = "cuesplit";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1080, 820));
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
        TracksList.Items.Clear();
        foreach (CueFile file in sheet.Files)
        {
            foreach (CueTrack track in file.Tracks)
            {
                TrackItem item = TrackItem.From(sheet, track, file.Name);
                _tracks.Add(item);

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
        UpdateNamePreview();
        AddRecent(_cuePath);

        StatusText.Text = $"Loaded {fileName} — {sheet.TrackCount} tracks from {sheet.Files.Count} source file(s)";
        Title = $"{albumTitle} — cuesplit";
        AppTitleBar.Title = Title;
    }

    private void NameTemplateBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateNamePreview();

    private void PregapCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateNamePreview();

    private PregapHandling SelectedPregap => PregapCombo.SelectedIndex switch
    {
        1 => PregapHandling.PrependToNextTrack,
        2 => PregapHandling.RemoveGaps,
        _ => PregapHandling.AppendToPreviousTrack,
    };

    private string? SelectedNameTemplate =>
        string.IsNullOrWhiteSpace(NameTemplateBox.Text) ? null : NameTemplateBox.Text.Trim();

    private void UpdateNamePreview()
    {
        if (_sheet is null || NamePreviewText is null)
        {
            return;
        }

        try
        {
            SplitPlan plan = SplitPlanner.CreatePlan(_sheet, SelectedPregap, SelectedNameTemplate);
            PlannedTrack? first = plan.Tracks.FirstOrDefault(t => t.Track.IsAudio);
            NamePreviewText.Text = first is null
                ? "No audio tracks to write."
                : $"First file: {first.OutputFileName}";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            NamePreviewText.Text = "This template cannot be applied to the current cue sheet.";
        }

        NamePreviewText.Visibility = Visibility.Visible;
    }

    private void UpdateRecentButton()
    {
        RecentButton.IsEnabled = !_isSplitting && _recent.Items.Count > 0;
    }

    private void AddRecent(string path)
    {
        if (_recent.Add(path))
        {
            SaveRecent();
        }

        UpdateRecentButton();
    }

    private void RemoveRecent(string path)
    {
        if (_recent.Remove(path))
        {
            SaveRecent();
        }

        UpdateRecentButton();
    }

    private void SaveRecent()
    {
        try
        {
            _recent.Save(_recentStorePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The recent list is best-effort; a read-only profile must not break opening or splitting.
        }
    }

    private void RecentMenu_Opening(object sender, object e)
    {
        RecentMenu.Items.Clear();
        for (int i = 0; i < _recent.Items.Count; i++)
        {
            string path = _recent.Items[i];
            string fileName = Path.GetFileName(path);
            string? folder = Path.GetDirectoryName(path);
            MenuFlyoutItem item = new()
            {
                Text = string.IsNullOrEmpty(folder) ? fileName : $"{fileName} — {folder}",
                Tag = path,
            };
            AutomationProperties.SetAutomationId(item, $"RecentItem{i}");
            ToolTipService.SetToolTip(item, path);
            item.Click += RecentItem_Click;
            RecentMenu.Items.Add(item);
        }

        if (_recent.Items.Count > 0)
        {
            RecentMenu.Items.Add(new MenuFlyoutSeparator());
            MenuFlyoutItem clear = new() { Text = "Clear recent files" };
            AutomationProperties.SetAutomationId(clear, "RecentClearItem");
            clear.Click += ClearRecent_Click;
            RecentMenu.Items.Add(clear);
        }
    }

    private void RecentItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string path })
        {
            OpenRecent(path);
        }
    }

    private void ClearRecent_Click(object sender, RoutedEventArgs e)
    {
        _recent.Clear();
        SaveRecent();
        UpdateRecentButton();
    }

    private void OpenRecent(string path)
    {
        if (_isSplitting)
        {
            return;
        }

        if (!File.Exists(path))
        {
            RemoveRecent(path);
            ShowMessage(InfoBarSeverity.Warning, "Could not open the recent cue sheet", $"The file no longer exists: {path}");
            return;
        }

        OpenCueSheet(path);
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
            Pregap: SelectedPregap,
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
                    track.Status = track.IsAudio ? "Queued" : "Data track — skipped";
                }

                StatusText.Text = $"Batch: sheet {index + 1} of {queue.Count} — {Path.GetFileNameWithoutExtension(cuePath)}";

                string cueDirectory = Path.GetDirectoryName(Path.GetFullPath(cuePath)) ?? Environment.CurrentDirectory;
                SplitOptions options = new(
                    OutputDirectory: cueDirectory,
                    Pregap: SelectedPregap,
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

        TrackItem? track = _tracks.FirstOrDefault(t => t.TrackNumber == progress.CurrentTrack.TrackNumber);
        if (track is not null && progress.TrackFraction < 1)
        {
            track.Status = progress.TrackFraction > 0 ? "Splitting…" : "Starting…";
        }

        SplitProgressBar.Value = (sheetIndex + progress.OverallFraction) / sheetCount * 100;
        StatusText.Text = $"Sheet {sheetIndex + 1} of {sheetCount}: splitting track {progress.CurrentTrack.TrackNumber:00}…";
    }

    private void OnSplitProgress(SplitProgress progress)
    {
        if (!_isSplitting)
        {
            return;
        }

        TrackItem? track = _tracks.FirstOrDefault(t => t.TrackNumber == progress.CurrentTrack.TrackNumber);
        if (track is not null && progress.TrackFraction < 1)
        {
            track.Status = progress.TrackFraction > 0 ? "Splitting…" : "Starting…";
        }

        SplitProgressBar.Value = progress.OverallFraction * 100;
        StatusText.Text = $"Splitting track {progress.CurrentTrack.TrackNumber:00} ({progress.CompletedTracks + 1} of {progress.TotalTracks})…";
    }

    private void ApplyFinalStatuses(SplitResult result)
    {
        Dictionary<int, SplitTrackResult> byTrack = result.Tracks.ToDictionary(t => t.TrackNumber);
        foreach (TrackItem track in _tracks)
        {
            if (!track.IsAudio)
            {
                continue;
            }

            if (byTrack.TryGetValue(track.TrackNumber, out SplitTrackResult? outcome))
            {
                track.Status = outcome.Succeeded
                    ? (outcome.Verified == true ? "Done ✓" : "Done")
                    : "Failed";
            }
        }
    }

    private void SetBusy(bool busy)
    {
        _isSplitting = busy;
        OpenButton.IsEnabled = !busy;
        BrowseButton.IsEnabled = !busy;
        NameTemplateBox.IsEnabled = !busy;
        SplitButton.IsEnabled = !busy;
        PregapCombo.IsEnabled = !busy;
        OverwriteCheck.IsEnabled = !busy;
        VerifyCheck.IsEnabled = !busy;
        OpenOutputButton.IsEnabled = !busy;
        CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.IsEnabled = busy;
        UpdateRecentButton();
    }

    private void ShowMessage(InfoBarSeverity severity, string title, string message)
    {
        ErrorBar.Severity = severity;
        ErrorBar.Title = title;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }
}
