using Microsoft.UI.Xaml;

namespace CueSplit;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow window = new();

        // Allow "CueSplit.exe path\to\album.cue" (drag onto the exe, Open with, shortcuts); several
        // cue paths start a batch split.
        string[] cuePaths = Environment.GetCommandLineArgs()
            .Skip(1)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        if (cuePaths.Length > 0)
        {
            window.OpenCueSheets(cuePaths);
        }

        _window = window;
        _window.Activate();
    }
}
