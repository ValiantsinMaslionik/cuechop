using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace CueSplit.Core.Audio.Ffmpeg;

/// <summary>Default <see cref="IProcessRunner"/> backed by <see cref="Process"/>.</summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    public Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onStandardOutputLine,
        CancellationToken cancellationToken) =>
        RunAsync(fileName, arguments, onStandardOutputLine, outputEncoding: null, cancellationToken: cancellationToken);

    public async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onStandardOutputLine,
        Encoding? outputEncoding,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        // ffmpeg and ffprobe always emit UTF-8 regardless of the Windows ANSI/OEM code page; callers
        // override the encoding for tools that use another one (MAC.exe writes UTF-16LE).
        Encoding encoding = outputEncoding ?? Encoding.UTF8;
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
        };

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Could not start process '{fileName}'.");
        }

        // Read both pipes concurrently so the child can never block on a full pipe buffer.
        // The readers ignore the cancellation token: on cancellation we kill the process tree,
        // which closes the pipes and lets the reads finish.
        Task<string> standardOutputTask = ReadToEndAsync(process.StandardOutput, onStandardOutputLine);
        Task<string> standardErrorTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            try
            {
                await Task.WhenAll(standardOutputTask, standardErrorTask)
                    .WaitAsync(DrainTimeout)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Best-effort drain; the process tree has already been killed.
            }

            throw;
        }

        string standardOutput = await standardOutputTask.ConfigureAwait(false);
        string standardError = await standardErrorTask.ConfigureAwait(false);
        return new ProcessResult(process.ExitCode, standardOutput, standardError);
    }

    private static async Task<string> ReadToEndAsync(StreamReader reader, Action<string>? onLine)
    {
        var builder = new StringBuilder();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            builder.Append(line).Append('\n');
            if (onLine is not null)
            {
                try
                {
                    onLine(line);
                }
                catch (Exception)
                {
                    // A faulty progress callback must not stop draining the pipe.
                }
            }
        }

        return builder.ToString();
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // The process already exited or could not be killed; nothing more to do.
        }
    }
}
