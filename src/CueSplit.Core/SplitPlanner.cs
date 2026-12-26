using System.Globalization;

namespace CueSplit.Core;

/// <summary>Computes track ranges and output file names from a parsed cue sheet (pure, no I/O).</summary>
public static class SplitPlanner
{
    /// <summary>
    /// Builds a split plan: one <see cref="PlannedTrack"/> per cue track, in sheet order.
    /// </summary>
    /// <param name="sheet">Parsed cue sheet.</param>
    /// <param name="pregap">How <c>INDEX 00</c> pregaps are assigned to tracks.</param>
    /// <param name="nameTemplate">Output name template; <see langword="null"/> uses <see cref="TrackFileNameBuilder.DefaultTemplate"/>.</param>
    public static SplitPlan CreatePlan(
        CueSheet sheet,
        PregapHandling pregap = PregapHandling.AppendToPreviousTrack,
        string? nameTemplate = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        if (!Enum.IsDefined(pregap))
        {
            throw new ArgumentOutOfRangeException(nameof(pregap), pregap, "Unknown pregap handling mode.");
        }

        string template = string.IsNullOrWhiteSpace(nameTemplate)
            ? TrackFileNameBuilder.DefaultTemplate
            : nameTemplate;

        var planned = new List<PlannedTrack>(sheet.TrackCount);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int fileIndex = 0; fileIndex < sheet.Files.Count; fileIndex++)
        {
            CueFile file = sheet.Files[fileIndex];
            IReadOnlyList<CueTrack> tracks = file.Tracks;
            string extension = ResolveExtension(file);

            for (int i = 0; i < tracks.Count; i++)
            {
                CueTrack track = tracks[i];
                TimeSpan start = ComputeStart(track, pregap);
                TimeSpan? end = i + 1 < tracks.Count
                    ? ComputeNextBoundary(tracks[i + 1], pregap)
                    : null;

                if (end is { } endTime && endTime < start)
                {
                    throw new InvalidOperationException(
                        $"Track {track.Number:00} would end at {endTime} before it starts at {start}: " +
                        "the next track's pregap (INDEX 00) or start (INDEX 01) is earlier than this track's start.");
                }

                string title = string.IsNullOrWhiteSpace(track.Title)
                    ? "Track " + track.Number.ToString("00", CultureInfo.InvariantCulture)
                    : track.Title.Trim();

                string performer;
                if (!string.IsNullOrWhiteSpace(track.Performer))
                {
                    performer = track.Performer.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(sheet.Performer))
                {
                    performer = sheet.Performer.Trim();
                }
                else
                {
                    performer = string.Empty;
                }

                string baseName = TrackFileNameBuilder.FormatBaseName(
                    template,
                    track.Number,
                    title,
                    performer,
                    sheet.Title);
                string outputFileName = MakeUnique(baseName, extension, usedNames);

                planned.Add(new PlannedTrack(
                    TrackNumber: track.Number,
                    SourceFileIndex: fileIndex,
                    SourceFileName: file.Name,
                    Start: start,
                    End: end,
                    OutputFileName: outputFileName,
                    Title: title,
                    Performer: performer,
                    Track: track));
            }
        }

        return new SplitPlan(planned);
    }

    private static TimeSpan ComputeStart(CueTrack track, PregapHandling pregap) =>
        pregap == PregapHandling.PrependToNextTrack
            ? (track.Index00 ?? track.Start).ToTimeSpan()
            : track.Start.ToTimeSpan();

    private static TimeSpan ComputeNextBoundary(CueTrack nextTrack, PregapHandling pregap) =>
        pregap == PregapHandling.AppendToPreviousTrack
            ? nextTrack.Start.ToTimeSpan()
            : (nextTrack.Index00 ?? nextTrack.Start).ToTimeSpan();

    private static string ResolveExtension(CueFile file)
    {
        string extension = Path.GetExtension(file.Name ?? string.Empty);
        if (string.IsNullOrEmpty(extension))
        {
            extension = MapFileType(file.Type);
        }

        return extension.ToLowerInvariant();
    }

    private static string MapFileType(string? type) =>
        (type ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "WAVE" or "WAV" => ".wav",
            "MP3" => ".mp3",
            "FLAC" => ".flac",
            "AIFF" => ".aiff",
            "AIFC" => ".aif",
            "OGG" => ".ogg",
            "OPUS" => ".opus",
            "APE" => ".ape",
            "WAVPACK" or "WV" => ".wv",
            "M4A" or "MP4" => ".m4a",
            "BINARY" => ".bin",
            _ => ".wav",
        };

    private static string MakeUnique(string baseName, string extension, HashSet<string> usedNames)
    {
        string candidate = baseName + extension;
        if (usedNames.Add(candidate))
        {
            return candidate;
        }

        for (int suffix = 2; ; suffix++)
        {
            candidate = baseName + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")" + extension;
            if (usedNames.Add(candidate))
            {
                return candidate;
            }
        }
    }
}
