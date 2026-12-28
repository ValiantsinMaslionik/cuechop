using System.Text;

namespace CueSplit.Core.Audio.Ffmpeg;

/// <summary>Result of a completed child process run.</summary>
/// <param name="ExitCode">Process exit code.</param>
/// <param name="StandardOutput">Everything the process wrote to stdout.</param>
/// <param name="StandardError">Everything the process wrote to stderr.</param>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>Runs an external executable with a list of arguments (no shell) and captures its output.</summary>
public interface IProcessRunner
{
    /// <summary>
    /// Starts <paramref name="fileName"/> with <paramref name="arguments"/> and waits for it to exit.
    /// <paramref name="onStandardOutputLine"/> is invoked for every stdout line as it arrives.
    /// On cancellation the process tree is killed and <see cref="OperationCanceledException"/> is thrown.
    /// </summary>
    Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onStandardOutputLine,
        CancellationToken cancellationToken);

    /// <summary>
    /// Same as <see cref="RunAsync(string, IReadOnlyList{string}, Action{string}?, CancellationToken)"/>
    /// but overrides the default UTF-8 decoding of the redirected stdout/stderr streams with
    /// <paramref name="outputEncoding"/>.
    /// </summary>
    Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<string>? onStandardOutputLine,
        Encoding? outputEncoding,
        CancellationToken cancellationToken) =>
        RunAsync(fileName, arguments, onStandardOutputLine, cancellationToken);
}
