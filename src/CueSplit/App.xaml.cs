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

        // Allow "CueSplit.exe path\to\album.cue" (drag onto the exe, Open with, shortcuts).
        string[] commandLine = Environment.GetCommandLineArgs();
        if (commandLine.Length > 1 && !string.IsNullOrWhiteSpace(commandLine[1]))
        {
            window.OpenCueSheet(commandLine[1]);
        }

        _window = window;
        _window.Activate();
    }
}
