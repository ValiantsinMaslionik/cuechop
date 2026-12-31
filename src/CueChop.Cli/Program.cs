using System.Text;

namespace CueChop.Cli;

/// <summary>Process entry point; delegates to <see cref="CueChopCli"/> so all logic stays testable.</summary>
internal static class Program
{
    private static Task<int> Main(string[] args)
    {
        // Redirected output then keeps the Unicode progress glyphs (—, ✓, …) instead of the legacy code page.
        Console.OutputEncoding = Encoding.UTF8;
        return CueChopCli.RunAsync(args, Console.Out, Console.Error);
    }
}
