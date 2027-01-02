using System.CommandLine;
using System.Globalization;
using CueChop.Core;
using CueChop.Core.Audio;

namespace CueChop.Cli;

/// <summary>
/// Command-line front end for cuechop: parses arguments with System.CommandLine, maps them onto
/// <see cref="SplitService"/> options, and prints progress and results. All logic stays in CueChop.Core.
/// </summary>
internal static class CueChopCli
{
    /// <summary>
    /// Runs the CLI and returns the exit code: 0 all tracks written · 1 a track or the run failed ·
    /// 2 usage error or malformed cue sheet · 130 cancelled.
    /// </summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="stdout">Receives the run log: track table, progress lines and summaries.</param>
    /// <param name="stderr">Receives error messages.</param>
    /// <param name="cancellationToken">Cancels a running split.</param>
    internal static async Task<int> RunAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken = default)
    {
        Option<string?> outputDirOption = new("--output-dir", "-o")
        {
            Description = "Directory the tracks are written to. Defaults to each cue sheet's own directory.",
        };
        Option<string?> templateOption = new("-t", "--template")
        {
            Description = "Output file name template, e.g. '{track:00} - {title}'. Defaults to '{track:00} - {title}'.",
        };
        Option<bool> overwriteOption = new("--overwrite")
        {
            Description = "Overwrite output files that already exist.",
        };
        Option<bool> noVerifyOption = new("--no-verify")
        {
            Description = "Skip the sample-exact integrity verification after writing each track.",
        };
        Option<int?> parallelOption = new("--parallel")
        {
            Description = "Maximum number of tracks written at the same time. Defaults to an automatic value based on the processor count.",
        };
        Option<string> pregapOption = new("--pregap")
        {
            Description = "Pregap handling: append (pregap joins the previous track), prepend (pregap joins the next track) or remove (drop pregaps).",
        };
        pregapOption.DefaultValueFactory = _ => "remove";
        Option<bool> listOption = new("--list")
        {
            Description = "Dry run: print the planned tracks of each cue sheet and exit without writing anything.",
        };
        Option<bool> quietOption = new("-q", "--quiet")
        {
            Description = "Suppress the per-track progress and result lines.",
        };
        Argument<string[]> cuesArgument = new("cues")
        {
            Description = "One or more .cue sheets to split.",
            Arity = ArgumentArity.OneOrMore,
        };

        RootCommand root = new("cuechop splits single-file audio albums (WAV, FLAC, MP3, ...) into per-track files using a .cue sheet.")
        {
            outputDirOption,
            templateOption,
            overwriteOption,
            noVerifyOption,
            parallelOption,
            pregapOption,
            listOption,
            quietOption,
            cuesArgument,
        };

        root.SetAction(async (parseResult, ct) =>
        {
            string? outputDirectory = parseResult.GetValue(outputDirOption);
            string[] cues = parseResult.GetValue(cuesArgument) ?? [];
            string pregapValue = parseResult.GetValue(pregapOption)!;
            int? parallel = parseResult.GetValue(parallelOption);

            PregapHandling? pregap = MapPregap(pregapValue);
            if (pregap is null)
            {
                stderr.WriteLine($"Invalid value for '--pregap': '{pregapValue}'. Valid values: append, prepend, remove.");
                return 2;
            }

            if (parallel is < 1)
            {
                stderr.WriteLine($"Invalid value for '--parallel': '{parallel}'. The value must be 1 or greater.");
                return 2;
            }

            if (outputDirectory is not null && cues.Length > 1)
            {
                stderr.WriteLine("-o/--output-dir applies only to a single cue sheet.");
                return 2;
            }

            RunSettings settings = new(
                cues,
                outputDirectory,
                parseResult.GetValue(templateOption),
                parseResult.GetValue(overwriteOption),
                VerifyIntegrity: !parseResult.GetValue(noVerifyOption),
                MaxParallelTracks: parallel,
                pregap.Value,
                parseResult.GetValue(listOption),
                parseResult.GetValue(quietOption));

            try
            {
                return await RunCoreAsync(settings, stdout, stderr, ct);
            }
            catch (CueParseException ex)
            {
                stderr.WriteLine(ex.Message);
                return 2;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                stderr.WriteLine("Cancelled.");
                return 130;
            }
            catch (Exception ex)
            {
                // Missing files, backend problems, existing outputs, unsafe paths, bugs — all exit 1.
                stderr.WriteLine(ex.Message);
                return 1;
            }
        });

        ParseResult parse = root.Parse(args);
        if (parse.Errors.Count > 0)
        {
            foreach (var error in parse.Errors)
            {
                stderr.WriteLine(error.Message);
            }

            stderr.WriteLine("Run 'cuechop --help' for usage.");
            return 2;
        }

        return await parse.InvokeAsync(new InvocationConfiguration { Output = stdout, Error = stderr });
    }

    /// <summary>Runs the <c>--list</c> dry run or the split, then prints the summary line.</summary>
    private static async Task<int> RunCoreAsync(
        RunSettings settings,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (settings.List)
        {
            return PrintTrackTable(settings, stdout);
        }

        // Managed PCM handling comes first; ffmpeg handles everything else when it is installed.
        List<IAudioSplitter> splitters = [new PcmAudioSplitter()];
        FfmpegTools? ffmpeg = FfmpegLocator.Locate();
        if (ffmpeg is not null)
        {
            splitters.Add(new FfmpegAudioSplitter(ffmpeg));
        }

        SplitService service = new(splitters);
        bool batch = settings.Cues.Length > 1;
        string singleOutputDirectory = settings.OutputDirectory
            ?? Path.GetDirectoryName(Path.GetFullPath(settings.Cues[0]))!;
        int writtenTracks = 0;
        int totalTracks = 0;
        bool allSucceeded = true;

        for (int index = 0; index < settings.Cues.Length; index++)
        {
            string cue = settings.Cues[index];

            // Batch sheets always split into their own cue directory (mirrors the GUI app);
            // a single sheet uses -o when given.
            string outputDirectory = settings.OutputDirectory
                ?? Path.GetDirectoryName(Path.GetFullPath(cue))!;

            SplitOptions options = new(
                OutputDirectory: outputDirectory,
                Pregap: settings.Pregap,
                NameTemplate: settings.NameTemplate,
                OverwriteExisting: settings.OverwriteExisting,
                VerifyIntegrity: settings.VerifyIntegrity,
                MaxParallelTracks: settings.MaxParallelTracks);

            SplitResult result;
            try
            {
                result = await service.SplitAsync(
                    cue,
                    options,
                    settings.Quiet ? null : new StageProgressReporter(stdout),
                    cancellationToken);
            }
            catch (Exception ex) when (batch && ex is CueParseException or AudioSplitException or IOException
                or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                // One bad sheet does not stop the batch; the run still exits non-zero.
                stderr.WriteLine($"{Path.GetFileName(cue)}: {ex.Message}");
                allSucceeded = false;
                continue;
            }

            if (!settings.Quiet)
            {
                PrintTrackResults(result, stdout);
            }

            writtenTracks += result.SucceededCount;
            totalTracks += result.Tracks.Count;
            allSucceeded &= result.Succeeded;
        }

        stdout.WriteLine(batch
            ? $"Wrote {writtenTracks} of {totalTracks} tracks from {settings.Cues.Length} cue sheets"
            : $"Wrote {writtenTracks} of {totalTracks} tracks to {singleOutputDirectory}");

        return allSucceeded ? 0 : 1;
    }

    /// <summary>Dry run: prints the planned tracks of each cue sheet and writes nothing.</summary>
    private static int PrintTrackTable(RunSettings settings, TextWriter stdout)
    {
        foreach (string cue in settings.Cues)
        {
            CueSheet sheet = CueParser.ParseFile(cue);
            SplitPlan plan = SplitPlanner.CreatePlan(sheet, settings.Pregap, settings.NameTemplate);

            stdout.WriteLine($"== {cue} ==");
            foreach (PlannedTrack track in plan.Tracks.Where(t => t.Track.IsAudio))
            {
                string end = track.End is { } endTime ? FormatTime(endTime) : "—";
                stdout.WriteLine($"{track.TrackNumber:00}  {FormatTime(track.Start)}  {end}  {track.OutputFileName}");
            }
        }

        return 0;
    }

    /// <summary>Prints one final line per written track: done ✓ (verified), done, or failed.</summary>
    private static void PrintTrackResults(SplitResult result, TextWriter stdout)
    {
        for (int i = 0; i < result.Tracks.Count; i++)
        {
            SplitTrackResult track = result.Tracks[i];
            string status = !track.Succeeded
                ? $"failed: {track.Error}"
                : track.Verified == true
                    ? "done ✓"
                    : "done";
            stdout.WriteLine($"[{i + 1:00}/{result.Tracks.Count:00}] {track.TrackNumber:00}. {track.Title} — {status}");
        }
    }

    private static PregapHandling? MapPregap(string value) => value.ToLowerInvariant() switch
    {
        "append" => PregapHandling.AppendToPreviousTrack,
        "prepend" => PregapHandling.PrependToNextTrack,
        "remove" => PregapHandling.RemoveGaps,
        _ => null,
    };

    private static string FormatTime(TimeSpan value) => value.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    /// <summary>Command-line values mapped onto one split run.</summary>
    /// <param name="Cues">Cue sheet paths in command-line order.</param>
    /// <param name="OutputDirectory">The <c>-o</c> value, or <see langword="null"/> to use each cue's own directory.</param>
    /// <param name="NameTemplate">The <c>-t</c> value, or <see langword="null"/> for the default template.</param>
    /// <param name="OverwriteExisting">Whether <c>--overwrite</c> was given.</param>
    /// <param name="VerifyIntegrity">Whether verification runs (on unless <c>--no-verify</c>).</param>
    /// <param name="MaxParallelTracks">
    /// The <c>--parallel</c> value, or <see langword="null"/> for the automatic default.
    /// </param>
    /// <param name="Pregap">The mapped <c>--pregap</c> mode.</param>
    /// <param name="List">Whether this is a <c>--list</c> dry run.</param>
    /// <param name="Quiet">Whether <c>-q/--quiet</c> was given.</param>
    private sealed record RunSettings(
        string[] Cues,
        string? OutputDirectory,
        string? NameTemplate,
        bool OverwriteExisting,
        bool VerifyIntegrity,
        int? MaxParallelTracks,
        PregapHandling Pregap,
        bool List,
        bool Quiet);

    /// <summary>
    /// Prints one line whenever a track's phase changes — <c>splitting…</c>, <c>verifying…</c>,
    /// <c>done</c> or <c>failed: …</c> — and skips repeat reports for the same phase. Tracks run in
    /// parallel, so reports arrive on arbitrary worker threads: the last-phase state and the writes
    /// share one lock so lines never interleave mid-line. Live lines stay plain; the final results
    /// table carries the ✓ for verified tracks.
    /// </summary>
    private sealed class StageProgressReporter(TextWriter stdout) : IProgress<SplitProgress>
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<int, SplitTrackPhase> _lastPhaseByTrack = [];

        public void Report(SplitProgress progress)
        {
            lock (_lock)
            {
                if (_lastPhaseByTrack.TryGetValue(progress.TrackIndex, out SplitTrackPhase lastPhase)
                    && lastPhase == progress.Phase)
                {
                    return;
                }

                _lastPhaseByTrack[progress.TrackIndex] = progress.Phase;
                stdout.WriteLine(FormatLine(progress, Describe(progress)));
            }
        }

        private static string Describe(SplitProgress progress) => progress.Phase switch
        {
            SplitTrackPhase.Splitting => "splitting…",
            SplitTrackPhase.Verifying => "verifying…",
            SplitTrackPhase.Done => "done",
            SplitTrackPhase.Failed => $"failed: {progress.Error}",
            _ => progress.Phase.ToString(),
        };

        private static string FormatLine(SplitProgress progress, string stage) =>
            $"[{progress.TrackIndex + 1:00}/{progress.TotalTracks:00}] {progress.Track.TrackNumber:00}. {progress.Track.Title} — {stage}";
    }
}
