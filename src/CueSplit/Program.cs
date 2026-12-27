using Microsoft.UI.Xaml;

namespace CueSplit;

/// <summary>
/// Custom entry point (DISABLE_XAML_GENERATED_MAIN): the Windows App SDK single-file publish
/// requires MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY to point at the extraction directory
/// before the bootstrapper runs.
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Environment.SetEnvironmentVariable(
            "MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY",
            AppContext.BaseDirectory);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            System.Threading.SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
    }
}
