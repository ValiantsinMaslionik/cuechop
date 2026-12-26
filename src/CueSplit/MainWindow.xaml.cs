using System.Collections.ObjectModel;
using System.IO;
using CueSplit.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace CueSplit;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<TrackItem> _tracks = [];

    public MainWindow()
    {
        InitializeComponent();

        Title = "cuesplit";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1040, 760));

        TracksList.ItemsSource = _tracks;
    }

    private async void OpenButton_Click(object sender, RoutedEventArgs e)
    {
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
            StorageFile? file = await picker.PickSingleFileAsync();
            if (file is not null)
            {
                OpenCueSheet(file.Path);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        IReadOnlyList<IStorageItem> items = await e.DataView.GetStorageItemsAsync();
        StorageFile? cueFile =
            items.OfType<StorageFile>().FirstOrDefault(f => string.Equals(f.FileType, ".cue", StringComparison.OrdinalIgnoreCase))
            ?? items.OfType<StorageFile>().FirstOrDefault();

        if (cueFile is null)
        {
            ShowError("Drop a .cue file to open it.");
            return;
        }

        OpenCueSheet(cueFile.Path);
    }

    /// <summary>Parses a cue sheet and shows its tracks. Parse errors are surfaced in the error banner.</summary>
    public void OpenCueSheet(string path)
    {
        CueSheet sheet;
        try
        {
            sheet = CueParser.ParseFile(path);
        }
        catch (Exception ex) when (ex is CueParseException or IOException or UnauthorizedAccessException)
        {
            ShowError(ex.Message);
            return;
        }

        _tracks.Clear();
        foreach (CueTrack track in sheet.Tracks)
        {
            _tracks.Add(TrackItem.From(sheet, track));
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

        ErrorBar.IsOpen = false;
        EmptyState.Visibility = Visibility.Collapsed;
        LoadedState.Visibility = Visibility.Visible;
        StatusText.Text = $"Loaded {fileName} — {sheet.TrackCount} tracks from {sheet.Files.Count} source file(s)";
        Title = $"{albumTitle} — cuesplit";
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
        StatusText.Text = "Ready";
    }
}
