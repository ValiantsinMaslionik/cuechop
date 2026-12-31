using CueChop.Cli;

namespace CueChop.Cli.Tests;

/// <summary>Shared fixtures: a temp directory, a tiny PCM WAV + cue album generator, and an in-process CLI runner.</summary>
internal static class TestFixtures
{
    /// <summary>
    /// Creates <paramref name="name"/> with a 10-second mono 44.1 kHz WAV and a two-track cue sheet.
    /// Cue times are mm:ss:ff (75 frames per second): pregaps (INDEX 00) at 0 s and 5 s,
    /// track starts (INDEX 01) at 2 s and 7 s. 44100 Hz keeps frames sample-exact (588 samples/frame).
    /// </summary>
    internal static string CreateAlbum(string root, string name)
    {
        string dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        WritePcm16Wav(Path.Combine(dir, name + ".wav"), sampleRate: 44100, sampleCount: 441_000);
        File.WriteAllText(Path.Combine(dir, name + ".cue"), TwoTrackCue(name + ".wav"));
        return dir;
    }

    internal static string TwoTrackCue(string wavFileName) =>
        $$"""
        PERFORMER "Test Artist"
        TITLE "Test Album"
        FILE "{{wavFileName}}" WAVE
          TRACK 01 AUDIO
            TITLE "First"
            INDEX 00 00:00:00
            INDEX 01 00:02:00
          TRACK 02 AUDIO
            TITLE "Second"
            INDEX 00 00:05:00
            INDEX 01 00:07:00
        """;

    /// <summary>Writes a minimal PCM16 mono WAV: 44-byte header plus zero-filled data.</summary>
    internal static void WritePcm16Wav(string path, int sampleRate, int sampleCount)
    {
        int dataBytes = sampleCount * 2;
        using FileStream stream = File.Create(path);
        using BinaryWriter writer = new(stream);

        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        writer.Write(new byte[dataBytes]);
    }

    /// <summary>Runs the CLI in-process and captures both streams.</summary>
    internal static async Task<(int Exit, string StdOut, string StdErr)> RunCliAsync(string[] args)
    {
        StringWriter stdout = new();
        StringWriter stderr = new();
        int exit = await CueChopCli.RunAsync(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    internal sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), "cuechop-cli-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
