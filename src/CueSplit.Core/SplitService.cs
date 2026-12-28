using System.Globalization;
using CueSplit.Core.Audio;

namespace CueSplit.Core;

/// <summary>
/// Orchestrates a split run: parses the cue sheet, plans tracks, picks a backend per source file,
/// probes audio lengths, and writes each audio track while reporting progress.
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
                    "install it and make sure ffmpeg.exe and ffprobe.exe are on PATH or beside CueSplit.");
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

        var results = new List<SplitTrackResult>(tracks.Count);
        for (int i = 0; i < tracks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            PlannedTrack track = tracks[i];
            string sourcePath = sourcePaths[track.SourceFileIndex];
            IAudioSplitter splitter = splittersByFile[track.SourceFileIndex];
            string outputPath = outputPaths[i];

            progress?.Report(new SplitProgress(i, tracks.Count, track, 0));

            TrackMetadata metadata = BuildMetadata(
                sheet,
                track,
                tracks.Count,
                infoByFile[track.SourceFileIndex],
                trackCountByFile[track.SourceFileIndex]);

            try
            {
                IProgress<TrackProgress> trackProgress = new TrackProgressForwarder(i, tracks.Count, track, progress);
                bool verified = await splitter
                    .SplitAsync(sourcePath, outputPath, track.Start, track.End, metadata, options.VerifyIntegrity, trackProgress, cancellationToken)
                    .ConfigureAwait(false);

                progress?.Report(new SplitProgress(i, tracks.Count, track, 1));
                results.Add(new SplitTrackResult(
                    track.TrackNumber,
                    metadata.Title,
                    outputPath,
                    Succeeded: true,
                    Verified: verified ? true : null));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                progress?.Report(new SplitProgress(i, tracks.Count, track, 1));
                results.Add(new SplitTrackResult(track.TrackNumber, track.Title, outputPath, Succeeded: false, ex.Message));
            }
        }

        return new SplitResult(results);
    }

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
        int completedTracks,
        int totalTracks,
        PlannedTrack track,
        IProgress<SplitProgress>? target) : IProgress<TrackProgress>
    {
        public void Report(TrackProgress value) =>
            target?.Report(new SplitProgress(
                completedTracks,
                totalTracks,
                track,
                value.Stage == TrackProgressStage.Verifying ? 1 : Math.Clamp(value.Fraction, 0, 1),
                value.Stage));
    }
}
