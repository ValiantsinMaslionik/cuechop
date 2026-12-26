using System.Globalization;
using System.Text;

namespace CueSplit.Core;

/// <summary>Parses CDRWIN-style <c>.cue</c> sheets into a <see cref="CueSheet"/>.</summary>
public static class CueParser
{
    /// <summary>Reads and parses a cue file, detecting UTF-8/UTF-16 BOMs and falling back to the system ANSI code page.</summary>
    public static CueSheet ParseFile(string path) => Parse(DecodeText(File.ReadAllBytes(path)));

    /// <summary>Reads and parses a cue file using the given encoding.</summary>
    public static CueSheet ParseFile(string path, Encoding encoding) => Parse(File.ReadAllText(path, encoding));

    /// <summary>Parses cue-sheet text that has already been decoded.</summary>
    public static CueSheet Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        string? albumTitle = null;
        string? albumPerformer = null;
        string? albumSongwriter = null;
        string? albumCatalog = null;
        var remarks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<CueFile>();

        FileBuilder? currentFile = null;
        TrackBuilder? currentTrack = null;

        void CommitTrack()
        {
            if (currentTrack is null)
            {
                return;
            }

            CueTrack track = currentTrack.Build();
            FileBuilder file = currentFile!;

            if (file.Tracks.Count > 0)
            {
                CueTrack previous = file.Tracks[^1];
                if (track.Start <= previous.Start)
                {
                    throw Error(
                        currentTrack.StartLine,
                        $"TRACK {track.Number:00} starts at {track.Start}, which is not after TRACK {previous.Number:00} ({previous.Start}).");
                }
            }

            file.Tracks.Add(track);
            currentTrack = null;
        }

        void CommitFile()
        {
            CommitTrack();
            if (currentFile is null)
            {
                return;
            }

            if (currentFile.Tracks.Count == 0)
            {
                throw Error(currentFile.LineNumber, $"FILE \"{currentFile.Name}\" has no TRACK entries.");
            }

            files.Add(currentFile.Build());
            currentFile = null;
        }

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            int lineNumber = i + 1;
            string line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            (string keyword, string rest) = SplitKeyword(line);
            switch (keyword.ToUpperInvariant())
            {
                case "REM":
                {
                    if (currentTrack is not null)
                    {
                        break;
                    }

                    (string key, string value) = SplitKeyword(rest);
                    if (key.Length > 0)
                    {
                        remarks[key] = ParseValue(value) ?? string.Empty;
                    }

                    break;
                }

                case "TITLE":
                case "PERFORMER":
                case "SONGWRITER":
                {
                    string? value = ParseValue(rest);
                    bool isTitle = keyword.Equals("TITLE", StringComparison.OrdinalIgnoreCase);
                    bool isPerformer = keyword.Equals("PERFORMER", StringComparison.OrdinalIgnoreCase);

                    if (currentTrack is not null)
                    {
                        if (isTitle)
                        {
                            currentTrack.Title = value;
                        }
                        else if (isPerformer)
                        {
                            currentTrack.Performer = value;
                        }
                        else
                        {
                            currentTrack.Songwriter = value;
                        }
                    }
                    else if (currentFile is null)
                    {
                        // Album-level fields belong before the first FILE.
                        if (isTitle)
                        {
                            albumTitle = value;
                        }
                        else if (isPerformer)
                        {
                            albumPerformer = value;
                        }
                        else
                        {
                            albumSongwriter = value;
                        }
                    }

                    break;
                }

                case "CATALOG":
                {
                    if (currentTrack is null)
                    {
                        albumCatalog = ParseValue(rest);
                    }

                    break;
                }

                case "FILE":
                {
                    CommitFile();
                    (string name, string type) = ParseFileLine(rest, lineNumber);
                    currentFile = new FileBuilder(name, type, lineNumber);
                    break;
                }

                case "TRACK":
                {
                    if (currentFile is null)
                    {
                        throw Error(lineNumber, "TRACK appears before any FILE.");
                    }

                    CommitTrack();
                    (int number, string mode) = ParseTrackLine(rest, lineNumber);
                    currentTrack = new TrackBuilder(number, mode, lineNumber);
                    break;
                }

                case "INDEX":
                {
                    if (currentTrack is null)
                    {
                        throw Error(lineNumber, "INDEX appears outside a TRACK.");
                    }

                    (string indexToken, string timeToken) = SplitKeyword(rest);
                    if (!int.TryParse(indexToken, NumberStyles.None, CultureInfo.InvariantCulture, out int indexNumber)
                        || indexNumber is < 0 or > 99)
                    {
                        throw Error(lineNumber, $"Invalid INDEX number '{indexToken}' (expected 0-99).");
                    }

                    if (timeToken.Length == 0)
                    {
                        throw Error(lineNumber, $"INDEX {indexNumber:00} is missing its time.");
                    }

                    if (!CueTime.TryParse(timeToken, out CueTime time))
                    {
                        throw Error(lineNumber, $"Invalid time '{timeToken}' (expected mm:ss:ff with seconds 0-59 and frames 0-74).");
                    }

                    currentTrack.AddIndex(lineNumber, indexNumber, time);
                    break;
                }

                case "PREGAP":
                case "POSTGAP":
                {
                    if (currentTrack is null)
                    {
                        throw Error(lineNumber, $"{keyword.ToUpperInvariant()} appears outside a TRACK.");
                    }

                    (string timeToken, _) = SplitKeyword(rest);
                    if (!CueTime.TryParse(timeToken, out CueTime gap))
                    {
                        throw Error(lineNumber, $"Invalid {keyword.ToUpperInvariant()} time '{timeToken}' (expected mm:ss:ff).");
                    }

                    if (keyword.Equals("PREGAP", StringComparison.OrdinalIgnoreCase))
                    {
                        currentTrack.Pregap = gap;
                    }
                    else
                    {
                        currentTrack.Postgap = gap;
                    }

                    break;
                }

                case "FLAGS":
                {
                    if (currentTrack is not null)
                    {
                        foreach (string flag in rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                        {
                            currentTrack.Flags.Add(flag);
                        }
                    }

                    break;
                }

                case "ISRC":
                {
                    if (currentTrack is not null)
                    {
                        currentTrack.Isrc = ParseValue(rest);
                    }

                    break;
                }

                default:
                    // Unknown directives are ignored so slightly non-standard sheets still load.
                    break;
            }
        }

        CommitFile();

        if (files.Count == 0)
        {
            throw Error(1, "Cue sheet contains no FILE entries.");
        }

        remarks.TryGetValue("GENRE", out string? genre);
        remarks.TryGetValue("DATE", out string? date);
        remarks.TryGetValue("COMMENT", out string? comment);
        remarks.TryGetValue("DISCID", out string? discId);

        return new CueSheet
        {
            Title = albumTitle,
            Performer = albumPerformer,
            Songwriter = albumSongwriter,
            Catalog = albumCatalog,
            Genre = genre,
            Date = date,
            Comment = comment,
            DiscId = discId,
            Remarks = remarks,
            Files = files,
        };
    }

    internal static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return GetSystemAnsiEncoding().GetString(bytes);
        }
    }

    private static Encoding GetSystemAnsiEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        int codePage = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
        if (codePage == 0)
        {
            codePage = 1252;
        }

        try
        {
            return Encoding.GetEncoding(codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    private static (string First, string Remainder) SplitKeyword(string text)
    {
        int i = 0;
        while (i < text.Length && !char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return (text[..i], text[i..].Trim());
    }

    /// <summary>Strips one pair of surrounding double quotes and returns <see langword="null"/> for empty values.</summary>
    private static string? ParseValue(string rest)
    {
        string value = rest.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        return value.Length == 0 ? null : value;
    }

    private static (string Name, string Type) ParseFileLine(string rest, int lineNumber)
    {
        rest = rest.Trim();
        if (rest.Length == 0)
        {
            throw Error(lineNumber, "FILE requires a file name.");
        }

        string name;
        string type;

        if (rest[0] == '"')
        {
            int closing = rest.IndexOf('"', 1);
            if (closing < 0)
            {
                throw Error(lineNumber, "Unterminated quoted file name in FILE.");
            }

            name = rest[1..closing];
            (type, _) = SplitKeyword(rest[(closing + 1)..].Trim());
        }
        else
        {
            int lastSpace = rest.LastIndexOfAny([' ', '\t']);
            if (lastSpace >= 0 && LooksLikeFileType(rest[(lastSpace + 1)..]))
            {
                name = rest[..lastSpace].Trim();
                type = rest[(lastSpace + 1)..];
            }
            else
            {
                name = rest;
                type = string.Empty;
            }
        }

        if (name.Length == 0)
        {
            throw Error(lineNumber, "FILE requires a file name.");
        }

        if (type.Length == 0)
        {
            type = "WAVE";
        }

        return (name, type.ToUpperInvariant());
    }

    private static bool LooksLikeFileType(string token)
    {
        if (token.Length is < 2 or > 10)
        {
            return false;
        }

        foreach (char c in token)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static (int Number, string Mode) ParseTrackLine(string rest, int lineNumber)
    {
        (string numberToken, string modeToken) = SplitKeyword(rest);
        if (!int.TryParse(numberToken, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            || number is < 1 or > 99)
        {
            throw Error(lineNumber, $"Invalid TRACK number '{numberToken}' (expected 1-99).");
        }

        (string mode, _) = SplitKeyword(modeToken);
        return (number, mode.Length == 0 ? "AUDIO" : mode.ToUpperInvariant());
    }

    private static CueParseException Error(int lineNumber, string message) => new(message, lineNumber);

    private sealed class FileBuilder(string name, string type, int lineNumber)
    {
        public string Name { get; } = name;

        public string Type { get; } = type;

        public int LineNumber { get; } = lineNumber;

        public List<CueTrack> Tracks { get; } = [];

        public CueFile Build() => new() { Name = Name, Type = Type, Tracks = Tracks.ToArray() };
    }

    private sealed class TrackBuilder(int number, string mode, int lineNumber)
    {
        private readonly List<CueIndex> _indexes = [];

        public int Number { get; } = number;

        public string TrackMode { get; } = mode;

        public int LineNumber { get; } = lineNumber;

        public int StartLine { get; private set; } = lineNumber;

        public string? Title { get; set; }

        public string? Performer { get; set; }

        public string? Songwriter { get; set; }

        public string? Isrc { get; set; }

        public List<string> Flags { get; } = [];

        public CueTime? Pregap { get; set; }

        public CueTime? Postgap { get; set; }

        public void AddIndex(int indexLineNumber, int indexNumber, CueTime time)
        {
            if (_indexes.Any(index => index.Number == indexNumber))
            {
                throw Error(indexLineNumber, $"Duplicate INDEX {indexNumber:00} in TRACK {Number:00}.");
            }

            if (indexNumber == 1)
            {
                StartLine = indexLineNumber;
            }

            _indexes.Add(new CueIndex(indexNumber, time));
        }

        public CueTrack Build()
        {
            CueTime? start = null;
            CueTime? index00 = null;

            foreach (CueIndex index in _indexes)
            {
                if (index.Number == 1)
                {
                    start = index.Time;
                }
                else if (index.Number == 0)
                {
                    index00 = index.Time;
                }
            }

            if (start is null)
            {
                throw Error(LineNumber, $"TRACK {Number:00} has no INDEX 01.");
            }

            if (index00 > start)
            {
                throw Error(StartLine, $"TRACK {Number:00} has INDEX 00 ({index00}) after INDEX 01 ({start}).");
            }

            return new CueTrack
            {
                Number = Number,
                TrackMode = TrackMode,
                Title = Title,
                Performer = Performer,
                Songwriter = Songwriter,
                Isrc = Isrc,
                Flags = Flags.ToArray(),
                Indexes = _indexes.ToArray(),
                Index00 = index00,
                Start = start.Value,
                Pregap = Pregap,
                Postgap = Postgap,
            };
        }
    }
}
