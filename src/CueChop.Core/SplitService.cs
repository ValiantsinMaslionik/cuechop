using System.Globalization;
using CueChop.Core.Audio;

namespace CueChop.Core;

/// <summary>
/// Orchestrates a split run: parses the cue sheet, plans tracks, picks a backend per source file,
/// probes audio lengths, and writes the audio tracks with bounded parallelism while reporting
/// per-track progress.
/// </summary>
public sealed class SplitService
{
    private readonly IReadOnlyList<IAudioSplitter> _splitters;

    public SplitService(IEnumerable<IAudioSplitter> splitters)
    {
        ArgumentNullException.ThrowIfNull(splitters);
        _splitters = splitters.ToArray();
    }

    /// <summary>Splitters available to this service, in priority order.</summary>
    public IReadOnlyList<IAudioSplitter> Splitters => _splitters;

    /// <summary>
    /// Splits the audio tracks referenced by <paramref name="cuePath"/> into <see cref="SplitOptions.OutputDirectory"/>.
    /// </summary>
    /// <remarks>
    /// Setup problems (missing cue or source file, malformed cue, no suitable backend, probe failure,
    /// unreadable ranges, existing output files, unsafe output paths) throw before any track is written.
    /// Tracks are written in parallel up to <see cref="SplitOptions.MaxParallelTracks"/> at a time;
    /// <see cref="SplitResult.Tracks"/> stays in cue order regardless.
    /// Failures while writing an individual track are recorded in <see cref="SplitResult"/> and the run continues.
    /// Cancellation throws <see cref="OperationCanceledException"/>.
    /// Non-audio tracks (e.g. MODE1/2352 data tracks) are skipped.
    /// </remarks>
    public async Task<SplitResult> SplitAsync(
        string cuePath,
        SplitOptions options,
        IProgress<SplitProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cuePath);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.OutputDirectory);

        string fullCuePath = Path.GetFullPath(cuePath);
        if (!File.Exists(fullCuePath))
        {
            throw new FileNotFoundException($"Cue sheet not found: {fullCuePath}", fullCuePath);
        }

        string cueDirectory = Path.GetDirectoryName(fullCuePath)!;
        CueSheet sheet = CueParser.ParseFile(fullCuePath);
        SplitPlan plan = SplitPlanner.CreatePlan(sheet, options.Pregap, options.NameTemplate);

        List<PlannedTrack> tracks = plan.Tracks.Where(t => t.Track.IsAudio).ToList();
        if (tracks.Count == 0)
        {
            return new SplitResult([]);
        }

        // Resolve the source path for every referenced FILE.
        var sourcePaths = new Dictionary<int, string>();
        foreach (PlannedTrack track in tracks)
        {
            if (sourcePaths.ContainsKey(track.SourceFileIndex))
            {
                continue;
            }

            CueFile file = sheet.Files[track.SourceFileIndex];
            string sourcePath = Path.GetFullPath(Path.Combine(cueDirectory, file.Name));
            if (!File.Exists(sourcePath))
            {
                throw new FileNotFoundException(
                    $"Source audio file not found: {sourcePath} (cue FILE \"{file.Name}\").",
                    sourcePath);
            }

            sourcePaths[track.SourceFileIndex] = sourcePath;
        }

        // Pick a backend and probe each distinct source once.
        var splittersByFile = new Dictionary<int, IAudioSplitter>();
        var infoByFile = new Dictionary<int, AudioSourceInfo>();
        foreach ((int fileIndex, string sourcePath) in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            CueFile file = sheet.Files[fileIndex];
            IAudioSplitter? splitter = _splitters.FirstOrDefault(s => s.CanHandle(sourcePath));
            if (splitter is null)
            {
                throw new AudioSplitException(
                    $"No splitter is available for \"{file.Name}\". PCM WAV/AIFF files are split natively; other formats need ffmpeg — " +
                    "install it and make sure ffmpeg.exe and ffprobe.exe are on PATH or beside CueChop.");
            }

            AudioSourceInfo info = await splitter.ProbeAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            splittersByFile[fileIndex] = splitter;
            infoByFile[fileIndex] = info;
        }

        // Validate planned ranges against the real audio length.
        foreach (PlannedTrack track in tracks)
        {
            AudioSourceInfo info = infoByFile[track.SourceFileIndex];
            TimeSpan duration = info.Duration;

            if (track.Start < TimeSpan.Zero)
            {
                throw new AudioSplitException($"Track {track.TrackNumber:00} has a negative start position.");
            }

            if (track.Start >= duration)
            {
                throw new AudioSplitException(
                    $"Track {track.TrackNumber:00} starts at {FormatTime(track.Start)}, past the end of \"{track.SourceFileName}\" ({FormatTime(duration)}).");
            }

            if (track.End is { } end && end > duration)
            {
                throw new AudioSplitException(
                    $"Track {track.TrackNumber:00} ends at {FormatTime(end)}, past the end of \"{track.SourceFileName}\" ({FormatTime(duration)}).");
            }
        }

        // Pre-flight output paths before touching the disk.
        string fullOutputDirectory = Path.GetFullPath(options.OutputDirectory);
        var protectedInputs = new HashSet<string>(sourcePaths.Values, StringComparer.OrdinalIgnoreCase) { fullCuePath };
        var seenOutputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outputPaths = new List<string>(tracks.Count);

        foreach (PlannedTrack track in tracks)
        {
            string outputPath = Path.GetFullPath(Path.Combine(fullOutputDirectory, track.OutputFileName));

            if (protectedInputs.Contains(outputPath))
            {
                throw new InvalidOperationException(
                    $"Refusing to overwrite an input file: {outputPath}. Choose a different output directory or name template.");
            }

            if (!seenOutputs.Add(outputPath))
            {
                throw new InvalidOperationException(
                    $"Two tracks map to the same output file: {outputPath}. Adjust the name template to include the track number.");
            }

            if (!options.OverwriteExisting && File.Exists(outputPath))
            {
                throw new IOException(
                    $"Output file already exists: {outputPath}. Choose an empty output folder or allow overwriting existing files.");
            }

            outputPaths.Add(outputPath);
        }

        Directory.CreateDirectory(fullOutputDirectory);

        var trackCountByFile = tracks
            .GroupBy(t => t.SourceFileIndex)
            .ToDictionary(group => group.Key, group => group.Count());

        // Write the tracks with bounded parallelism. Each iteration owns a distinct result slot, so
        // no locking is needed; results stay in cue order because the array is index-addressed.
        int degree = Math.Clamp(options.MaxParallelTracks ?? AutoParallelism(), 1, 64);
        var results = new SplitTrackResult?[tracks.Count];

        await Parallel.ForEachAsync(
            Enumerable.Range(0, tracks.Count),
            new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = cancellationToken },
            async (index, ct) =>
            {
                PlannedTrack track = tracks[index];
                string sourcePath = sourcePaths[track.SourceFileIndex];
                IAudioSplitter splitter = splittersByFile[track.SourceFileIndex];
                string outputPath = outputPaths[index];

                progress?.Report(new SplitProgress(index, tracks.Count, track, SplitTrackPhase.Splitting, 0));

                TrackMetadata metadata = BuildMetadata(
                    sheet,
                    track,
                    tracks.Count,
                    infoByFile[track.SourceFileIndex],
                    trackCountByFile[track.SourceFileIndex]);

                try
                {
                    IProgress<TrackProgress> trackProgress = new TrackProgressForwarder(index, tracks.Count, track, progress);
                    bool verified = await splitter
                        .SplitAsync(sourcePath, outputPath, track.Start, track.End, metadata, options.VerifyIntegrity, trackProgress, ct)
                        .ConfigureAwait(false);

                    progress?.Report(new SplitProgress(index, tracks.Count, track, SplitTrackPhase.Done, 1, Verified: verified ? true : null));
                    results[index] = new SplitTrackResult(
                        track.TrackNumber,
                        metadata.Title,
                        outputPath,
                        Succeeded: true,
                        Verified: verified ? true : null);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    progress?.Report(new SplitProgress(index, tracks.Count, track, SplitTrackPhase.Failed, 1, ex.Message));
                    results[index] = new SplitTrackResult(track.TrackNumber, track.Title, outputPath, Succeeded: false, ex.Message);
                }
            });

        return new SplitResult(results.Select(r => r!).ToArray());
    }

    /// <summary>
    /// Automatic parallelism heuristic: ffmpeg encode/decode and Monkey's Audio are effectively
    /// single-threaded per process, and verification adds a second pass of CPU + disk I/O per track.
    /// Halving the core count keeps headroom for the UI/OS; capping at 4 bounds peak memory (decoded
    /// verify WAVs) and disk thrash. A 2-core machine gets 1 (the sequential behavior).
    /// </summary>
    private static int AutoParallelism() => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    private static TrackMetadata BuildMetadata(
        CueSheet sheet,
        PlannedTrack track,
        int trackTotal,
        AudioSourceInfo source,
        int tracksInSourceFile)
    {
        // Tags come from the cue sheet first; fields the sheet does not provide fall back to the
        // source file's own tags. A source TITLE is only used for a single-track source, where it
        // cannot ambiguously describe an album instead of the track.
        string? sourceTitle = tracksInSourceFile == 1 ? SourceTag(source.Tags, AudioTags.Title) : null;
        string title = !string.IsNullOrWhiteSpace(track.Track.Title)
            ? track.Title
            : sourceTitle ?? track.Title;

        string performer = NullIfBlank(track.Performer)
            ?? SourceTag(source.Tags, AudioTags.Artist)
            ?? SourceTag(source.Tags, AudioTags.AlbumArtist)
            ?? string.Empty;

        return new TrackMetadata(
            TrackNumber: track.TrackNumber,
            TrackTotal: trackTotal,
            Title: title,
            Performer: performer,
            Album: NullIfBlank(sheet.Title) ?? SourceTag(source.Tags, AudioTags.Album),
            AlbumPerformer: NullIfBlank(sheet.Performer)
                ?? SourceTag(source.Tags, AudioTags.AlbumArtist)
                ?? SourceTag(source.Tags, AudioTags.Artist),
            Genre: NullIfBlank(sheet.Genre) ?? SourceTag(source.Tags, AudioTags.Genre),
            Date: NullIfBlank(sheet.Date) ?? SourceTag(source.Tags, AudioTags.Date));
    }

    private static string? SourceTag(IReadOnlyDictionary<string, string>? tags, string key)
    {
        if (tags is null || tags.Count == 0)
        {
            return null;
        }

        if (tags.TryGetValue(key, out string? direct))
        {
            return NullIfBlank(direct);
        }

        foreach ((string tagKey, string value) in tags)
        {
            if (string.Equals(tagKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return NullIfBlank(value);
            }
        }

        return null;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FormatTime(TimeSpan value) => value.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    private sealed class TrackProgressForwarder(
        int trackIndex,
        int totalTracks,
        PlannedTrack track,
        IProgress<SplitProgress>? target) : IProgress<TrackProgress>
    {
        private const double FractionStep = 0.02;
        private const long EmitIntervalMs = 250;

        // Throttle state is confined to one track's iteration (the forwarder is created per track),
        // so no locking is needed. Initial state mirrors the Splitting(0) report the service already sent.
        private SplitTrackPhase _lastPhase = SplitTrackPhase.Splitting;
        private double _lastFraction;
        private long _lastEmitMs = Environment.TickCount64;

        public void Report(TrackProgress value)
        {
            SplitTrackPhase phase = value.Stage == TrackProgressStage.Verifying
                ? SplitTrackPhase.Verifying
                : SplitTrackPhase.Splitting;
            double fraction = Math.Clamp(value.Fraction, 0, 1);
            long nowMs = Environment.TickCount64;

            // Emit only on a phase change, a fraction step of at least 0.02, or every 250 ms;
            // PCM and ffmpeg progress streams are otherwise too chatty for the UI marshal.
            if (phase == _lastPhase
                && Math.Abs(fraction - _lastFraction) < FractionStep
                && nowMs - _lastEmitMs < EmitIntervalMs)
            {
                return;
            }

            _lastPhase = phase;
            _lastFraction = fraction;
            _lastEmitMs = nowMs;
            target?.Report(new SplitProgress(trackIndex, totalTracks, track, phase, fraction));
        }
    }
}
