using System.Text;
using CueSplit.Core;

namespace CueSplit.Core.Tests;

public class CueParserTests
{
    private const string TypicalSheet = """
        REM GENRE "Progressive Rock"
        REM DATE 1973
        REM DISCID 12345678
        REM COMMENT "ExactAudioCopy v1.6"
        PERFORMER "Pink Floyd"
        TITLE "The Dark Side of the Moon"
        CATALOG 5099902987613
        FILE "Pink Floyd - The Dark Side of the Moon.flac" WAVE
          TRACK 01 AUDIO
            TITLE "Speak to Me"
            PERFORMER "Pink Floyd"
            ISRC GBAYE7300001
            FLAGS DCP
            INDEX 01 00:00:00
          TRACK 02 AUDIO
            TITLE "Breathe (In the Air)"
            FLAGS DCP PRE
            INDEX 00 02:10:00
            INDEX 01 02:13:50
          TRACK 03 AUDIO
            TITLE "On the Run"
            SONGWRITER "Waters, Gilmour"
            INDEX 01 05:55:00
        """;

    [Fact]
    public void Parse_TypicalSheet_ReadsAlbumMetadata()
    {
        CueSheet sheet = CueParser.Parse(TypicalSheet);

        Assert.Equal("The Dark Side of the Moon", sheet.Title);
        Assert.Equal("Pink Floyd", sheet.Performer);
        Assert.Equal("Progressive Rock", sheet.Genre);
        Assert.Equal("1973", sheet.Date);
        Assert.Equal("12345678", sheet.DiscId);
        Assert.Equal("ExactAudioCopy v1.6", sheet.Comment);
        Assert.Equal("5099902987613", sheet.Catalog);
        Assert.Equal("ExactAudioCopy v1.6", sheet.Remarks["comment"]);
        Assert.Null(sheet.Songwriter);
    }

    [Fact]
    public void Parse_TypicalSheet_ReadsFileAndTracks()
    {
        CueSheet sheet = CueParser.Parse(TypicalSheet);

        CueFile file = Assert.Single(sheet.Files);
        Assert.Equal("Pink Floyd - The Dark Side of the Moon.flac", file.Name);
        Assert.Equal("WAVE", file.Type);
        Assert.Equal(3, sheet.TrackCount);
        Assert.Equal(new[] { 1, 2, 3 }, sheet.Tracks.Select(t => t.Number));

        CueTrack first = file.Tracks[0];
        Assert.Equal("Speak to Me", first.Title);
        Assert.Equal("Pink Floyd", first.Performer);
        Assert.Equal("GBAYE7300001", first.Isrc);
        Assert.Equal(new[] { "DCP" }, first.Flags);
        Assert.Equal(CueTime.Parse("00:00:00"), first.Start);
        Assert.Null(first.Index00);
        Assert.True(first.IsAudio);

        CueTrack second = file.Tracks[1];
        Assert.Equal("Breathe (In the Air)", second.Title);
        Assert.Null(second.Performer);
        Assert.Equal(new[] { "DCP", "PRE" }, second.Flags);
        Assert.Equal(CueTime.Parse("02:10:00"), second.Index00);
        Assert.Equal(CueTime.Parse("02:13:50"), second.Start);
        Assert.Equal(new[] { new CueIndex(0, CueTime.Parse("02:10:00")), new CueIndex(1, CueTime.Parse("02:13:50")) }, second.Indexes);

        CueTrack third = file.Tracks[2];
        Assert.Equal("Waters, Gilmour", third.Songwriter);
        Assert.Equal(CueTime.Parse("05:55:00"), third.Start);
    }

    [Fact]
    public void Parse_MultipleFiles_AssignsTracksToEachFile()
    {
        const string text = """
            PERFORMER "Artist"
            TITLE "Double Album"
            FILE "disc1.flac" FLAC
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 01 03:00:00
            FILE "disc2.flac" WAVE
              TRACK 03 AUDIO
                TITLE "Three"
                INDEX 01 00:00:00
            """;

        CueSheet sheet = CueParser.Parse(text);

        Assert.Equal("Double Album", sheet.Title);
        Assert.Equal(2, sheet.Files.Count);
        Assert.Equal("disc1.flac", sheet.Files[0].Name);
        Assert.Equal("FLAC", sheet.Files[0].Type);
        Assert.Equal(new[] { 1, 2 }, sheet.Files[0].Tracks.Select(t => t.Number));
        Assert.Equal("disc2.flac", sheet.Files[1].Name);
        Assert.Equal("WAVE", sheet.Files[1].Type);
        Assert.Equal(new[] { 3 }, sheet.Files[1].Tracks.Select(t => t.Number));
        Assert.Equal(3, sheet.TrackCount);
    }

    [Theory]
    [InlineData("FILE \"album.flac\" WAVE", "album.flac", "WAVE")]
    [InlineData("FILE album.flac WAVE", "album.flac", "WAVE")]
    [InlineData("FILE My Long Album.flac WAVE", "My Long Album.flac", "WAVE")]
    [InlineData("FILE My Long Album.flac", "My Long Album.flac", "WAVE")]
    [InlineData("FILE album.flac", "album.flac", "WAVE")]
    [InlineData("FILE \"album.flac\"", "album.flac", "WAVE")]
    [InlineData("FILE \"album.flac\" mp3", "album.flac", "MP3")]
    [InlineData("FILE \"01 - It's (Live).flac\" WAVE", "01 - It's (Live).flac", "WAVE")]
    public void Parse_FileDirective_HandlesQuotingAndTypes(string fileLine, string expectedName, string expectedType)
    {
        string text = $"""
            {fileLine}
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            """;

        CueSheet sheet = CueParser.Parse(text);

        CueFile file = Assert.Single(sheet.Files);
        Assert.Equal(expectedName, file.Name);
        Assert.Equal(expectedType, file.Type);
    }

    [Fact]
    public void Parse_IsCaseInsensitiveAndAcceptsSingleDigitNumbers()
    {
        const string text = """
            performer "Artist"
            title "Album"
            file "album.wav" wave
              track 1 audio
                title "One"
                index 1 00:00:00
              track 2 audio
                title "Two"
                index 01 02:30:00
            """;

        CueSheet sheet = CueParser.Parse(text);

        Assert.Equal("Album", sheet.Title);
        Assert.Equal("Artist", sheet.Performer);
        Assert.Equal("WAVE", sheet.Files[0].Type);
        Assert.Equal(new[] { 1, 2 }, sheet.Tracks.Select(t => t.Number));
        Assert.Equal("One", sheet.Tracks.First().Title);
    }

    [Fact]
    public void Parse_PregapPostgapAndTrackRemarks()
    {
        const string text = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                REM TRACK LEVEL NOTE
                INDEX 01 03:00:00
                PREGAP 00:02:00
                POSTGAP 00:01:30
            """;

        CueSheet sheet = CueParser.Parse(text);

        CueTrack second = sheet.Tracks.ElementAt(1);
        Assert.Equal(CueTime.Parse("00:02:00"), second.Pregap);
        Assert.Equal(CueTime.Parse("00:01:30"), second.Postgap);
        Assert.DoesNotContain("TRACK LEVEL NOTE", sheet.Remarks.Values);
    }

    [Fact]
    public void Parse_UnknownDirectivesAndNonStandardLines_AreIgnored()
    {
        const string text = """
            REM GENRE "Ambient"
            CDTEXTFILE "album.cdt"
            FILE "album.flac" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                SOMETHINGWEIRD whatever
                INDEX 01 00:00:00
            """;

        CueSheet sheet = CueParser.Parse(text);

        Assert.Equal("Ambient", sheet.Genre);
        Assert.Equal("One", Assert.Single(sheet.Tracks).Title);
    }

    [Fact]
    public void Parse_NonAudioTrack_IsNotAudio()
    {
        const string text = """
            FILE "disc.bin" BINARY
              TRACK 01 MODE1/2352
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 01 03:12:00
            """;

        CueSheet sheet = CueParser.Parse(text);

        Assert.False(sheet.Tracks.First().IsAudio);
        Assert.Equal("MODE1/2352", sheet.Tracks.First().TrackMode);
        Assert.True(sheet.Tracks.Last().IsAudio);
    }

    [Fact]
    public void Parse_LeadingBomAndCrLfLineEndings_AreHandled()
    {
        string text = "\uFEFFPERFORMER \"A\"\r\nTITLE \"B\"\r\nFILE \"x.wav\" WAVE\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00\r\n";

        CueSheet sheet = CueParser.Parse(text);

        Assert.Equal("B", sheet.Title);
        Assert.Equal("x.wav", sheet.Files[0].Name);
    }

    [Fact]
    public void Parse_IndexBeforeTrack_ThrowsWithLineNumber()
    {
        const string text = """
            FILE "album.wav" WAVE
              INDEX 01 00:00:00
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(2, ex.LineNumber);
        Assert.Contains("INDEX", ex.Message);
    }

    [Fact]
    public void Parse_TrackBeforeFile_ThrowsWithLineNumber()
    {
        const string text = """
            PERFORMER "A"
            TRACK 01 AUDIO
              INDEX 01 00:00:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(2, ex.LineNumber);
        Assert.Contains("before any FILE", ex.Message);
    }

    [Fact]
    public void Parse_TrackWithoutIndex01_ThrowsAtTrackLine()
    {
        const string text = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 00 03:00:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(4, ex.LineNumber);
        Assert.Contains("TRACK 02 has no INDEX 01", ex.Message);
    }

    [Fact]
    public void Parse_DuplicateIndex_ThrowsWithLineNumber()
    {
        const string text = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
                INDEX 01 00:01:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(4, ex.LineNumber);
        Assert.Contains("Duplicate INDEX 01", ex.Message);
    }

    [Theory]
    [InlineData("00:60:00")]
    [InlineData("00:00:75")]
    [InlineData("not-a-time")]
    [InlineData("")]
    public void Parse_InvalidIndexTime_ThrowsWithLineNumber(string time)
    {
        string text = $"""
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 {time}
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(3, ex.LineNumber);
    }

    [Fact]
    public void Parse_TrackStartsGoingBackwards_ThrowsAtOffendingIndex()
    {
        const string text = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:10:00
              TRACK 02 AUDIO
                INDEX 01 00:05:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(5, ex.LineNumber);
        Assert.Contains("not after TRACK 01", ex.Message);
    }

    [Fact]
    public void Parse_Index00AfterIndex01_Throws()
    {
        const string text = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 01:00:00
                INDEX 00 02:00:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(3, ex.LineNumber);
        Assert.Contains("INDEX 00", ex.Message);
    }

    [Fact]
    public void Parse_EqualTrackStartTimes_AreRejected()
    {
        const string text = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 01 00:00:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(5, ex.LineNumber);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n\r\n")]
    [InlineData("REM GENRE \"Rock\"\r\nPERFORMER \"Artist\"\r\n")]
    public void Parse_SheetWithoutFiles_Throws(string text)
    {
        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(1, ex.LineNumber);
        Assert.Contains("no FILE", ex.Message);
    }

    [Fact]
    public void Parse_FileWithoutTracks_ThrowsAtFileLine()
    {
        const string text = """
            FILE "empty.flac" WAVE
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(1, ex.LineNumber);
        Assert.Contains("no TRACK", ex.Message);
    }

    [Fact]
    public void Parse_UnterminatedFileQuote_ThrowsAtFileLine()
    {
        const string text = """
            FILE "album.flac WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(1, ex.LineNumber);
        Assert.Contains("Unterminated", ex.Message);
    }

    [Theory]
    [InlineData("TRACK 00 AUDIO")]
    [InlineData("TRACK 100 AUDIO")]
    [InlineData("TRACK abc AUDIO")]
    public void Parse_InvalidTrackNumber_Throws(string trackLine)
    {
        string text = $"""
            FILE "album.wav" WAVE
              {trackLine}
                INDEX 01 00:00:00
            """;

        CueParseException ex = Assert.Throws<CueParseException>(() => CueParser.Parse(text));

        Assert.Equal(2, ex.LineNumber);
    }

    [Fact]
    public void Parse_Remarks_AreStoredCaseInsensitively()
    {
        const string text = """
            REM ReplayGain_Album_Gain -6.5 dB
            FILE "album.flac" WAVE
              TRACK 01 AUDIO
                INDEX 01 00:00:00
            """;

        CueSheet sheet = CueParser.Parse(text);

        Assert.Equal("-6.5 dB", sheet.Remarks["REPLAYGAIN_ALBUM_GAIN"]);
    }

    [Fact]
    public void ParseFile_DetectsUtf8BomUtf16BomAndPlainUtf8()
    {
        const string content = "PERFORMER \"Björk\"\nTITLE \"Jóga\"\nFILE \"x.flac\" WAVE\n  TRACK 01 AUDIO\n    INDEX 01 00:00:00\n";

        using TempFile utf8Bom = TempFile.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble().Concat(Encoding.UTF8.GetBytes(content)).ToArray());
        using TempFile utf8 = TempFile.Write(Encoding.UTF8.GetBytes(content));
        using TempFile utf16Le = TempFile.Write(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(content)).ToArray());
        using TempFile utf16Be = TempFile.Write(Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(content)).ToArray());

        foreach (TempFile file in new[] { utf8Bom, utf8, utf16Le, utf16Be })
        {
            CueSheet sheet = CueParser.ParseFile(file.Path);
            Assert.Equal("Björk", sheet.Performer);
            Assert.Equal("Jóga", sheet.Title);
        }
    }

    [Fact]
    public void ParseFile_WithExplicitEncoding_ReadsLegacyCodePage()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cp1252 = Encoding.GetEncoding(1252);
        const string content = "PERFORMER \"Mötley Crüe\"\r\nTITLE \"Dr. Feelgood\"\r\nFILE \"x.wav\" WAVE\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00\r\n";

        using TempFile file = TempFile.Write(cp1252.GetBytes(content));

        CueSheet sheet = CueParser.ParseFile(file.Path, cp1252);

        Assert.Equal("Mötley Crüe", sheet.Performer);
        Assert.Equal("Dr. Feelgood", sheet.Title);
    }

    [Fact]
    public void ParseFile_NoBomNonUtf8_FallsBackToAnsiCodePage()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        int ansiCodePage = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
        if (ansiCodePage == 0)
        {
            return;
        }

        byte[] bytes = Encoding.GetEncoding(ansiCodePage).GetBytes("PERFORMER \"Mötley\"\r\nFILE \"x.wav\" WAVE\r\n  TRACK 01 AUDIO\r\n    INDEX 01 00:00:00\r\n");
        if (bytes.All(b => b < 0x80))
        {
            return; // ANSI code page is UTF-8; nothing to test.
        }

        using TempFile file = TempFile.Write(bytes);

        CueSheet sheet = CueParser.ParseFile(file.Path);

        Assert.Equal("Mötley", sheet.Performer);
    }

    private sealed class TempFile : IDisposable
    {
        private TempFile(string path) => Path = path;

        public string Path { get; }

        public static TempFile Write(byte[] bytes)
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cuesplit-test-{Guid.NewGuid():N}.cue");
            File.WriteAllBytes(path, bytes);
            return new TempFile(path);
        }

        public void Dispose()
        {
            try
            {
                File.Delete(Path);
            }
            catch (IOException)
            {
            }
        }
    }
}
