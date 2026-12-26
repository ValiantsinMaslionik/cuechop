namespace CueSplit.Core.Audio;

/// <summary>Paths to the user-installed ffmpeg and ffprobe executables.</summary>
/// <param name="FfmpegPath">Path to <c>ffmpeg.exe</c>.</param>
/// <param name="FfprobePath">Path to <c>ffprobe.exe</c>.</param>
public sealed record FfmpegTools(string FfmpegPath, string FfprobePath);
