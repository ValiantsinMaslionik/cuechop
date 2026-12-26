using CueSplit.Core;

namespace CueSplit.Core.Tests;

public class SplitPlannerTests
{
    private const string ThreeTrackSheet = """
        PERFORMER "Artist"
        TITLE "Album"
        FILE "album.flac" WAVE
          TRACK 01 AUDIO
            TITLE "One"
            INDEX 01 00:00:00
          TRACK 02 AUDIO
            TITLE "Two"
            INDEX 00 03:00:00
            INDEX 01 03:02:00
          TRACK 03 AUDIO
            TITLE "Three"
            INDEX 00 06:00:00
            INDEX 01 06:10:00
        """;

    private const string NoPregapSheet = """
        PERFORMER "Artist"
        TITLE "Album"
        FILE "album.wav" WAVE
          TRACK 01 AUDIO
            TITLE "One"
            INDEX 01 00:00:00
          TRACK 02 AUDIO
            TITLE "Two"
            INDEX 01 02:30:00
        """;

    private static TimeSpan At(string cueTime) => CueTime.Parse(cueTime).ToTimeSpan();

    [Fact]
    public void CreatePlan_DefaultAppendMode_AssignsRangesAndMetadata()
    {
        CueSheet sheet = CueParser.Parse(ThreeTrackSheet);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(3, plan.Tracks.Count);

        PlannedTrack first = plan.Tracks[0];
        Assert.Equal(1, first.TrackNumber);
        Assert.Equal(0, first.SourceFileIndex);
        Assert.Equal("album.flac", first.SourceFileName);
        Assert.Equal(At("00:00:00"), first.Start);
        Assert.Equal(At("03:02:00"), first.End);
        Assert.Equal("01 - One.flac", first.OutputFileName);
        Assert.Equal("One", first.Title);
        Assert.Equal("Artist", first.Performer);
        Assert.Same(sheet.Files[0].Tracks[0], first.Track);

        PlannedTrack second = plan.Tracks[1];
        Assert.Equal(2, second.TrackNumber);
        Assert.Equal(0, second.SourceFileIndex);
        Assert.Equal(At("03:02:00"), second.Start);
        Assert.Equal(At("06:10:00"), second.End);
        Assert.Equal("02 - Two.flac", second.OutputFileName);
        Assert.Equal("Two", second.Title);
        Assert.Equal("Artist", second.Performer);
        Assert.Same(sheet.Files[0].Tracks[1], second.Track);

        PlannedTrack third = plan.Tracks[2];
        Assert.Equal(3, third.TrackNumber);
        Assert.Equal(At("06:10:00"), third.Start);
        Assert.Null(third.End);
        Assert.Equal("03 - Three.flac", third.OutputFileName);
        Assert.Equal("Three", third.Title);
        Assert.Same(sheet.Files[0].Tracks[2], third.Track);
    }

    [Fact]
    public void CreatePlan_NoPregap_AppendsPregapModeIsSameAsStarts()
    {
        CueSheet sheet = CueParser.Parse(NoPregapSheet);

        SplitPlan append = SplitPlanner.CreatePlan(sheet, PregapHandling.AppendToPreviousTrack);
        SplitPlan prepend = SplitPlanner.CreatePlan(sheet, PregapHandling.PrependToNextTrack);
        SplitPlan remove = SplitPlanner.CreatePlan(sheet, PregapHandling.RemoveGaps);

        foreach (SplitPlan plan in new[] { append, prepend, remove })
        {
            Assert.Equal(2, plan.Tracks.Count);
            Assert.Equal(At("00:00:00"), plan.Tracks[0].Start);
            Assert.Equal(At("02:30:00"), plan.Tracks[0].End);
            Assert.Equal(At("02:30:00"), plan.Tracks[1].Start);
            Assert.Null(plan.Tracks[1].End);
        }
    }

    [Fact]
    public void CreatePlan_PrependToNextTrack_IncludesOwnPregapAndEndsAtNextPregap()
    {
        CueSheet sheet = CueParser.Parse(ThreeTrackSheet);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet, PregapHandling.PrependToNextTrack);

        Assert.Equal(3, plan.Tracks.Count);

        Assert.Equal(At("00:00:00"), plan.Tracks[0].Start);
        Assert.Equal(At("03:00:00"), plan.Tracks[0].End);

        Assert.Equal(At("03:00:00"), plan.Tracks[1].Start);
        Assert.Equal(At("06:00:00"), plan.Tracks[1].End);

        Assert.Equal(At("06:00:00"), plan.Tracks[2].Start);
        Assert.Null(plan.Tracks[2].End);
    }

    [Fact]
    public void CreatePlan_RemoveGaps_StartsAtIndex01AndEndsAtNextPregapOrStart()
    {
        CueSheet sheet = CueParser.Parse(ThreeTrackSheet);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet, PregapHandling.RemoveGaps);

        Assert.Equal(3, plan.Tracks.Count);

        Assert.Equal(At("00:00:00"), plan.Tracks[0].Start);
        Assert.Equal(At("03:00:00"), plan.Tracks[0].End);

        Assert.Equal(At("03:02:00"), plan.Tracks[1].Start);
        Assert.Equal(At("06:00:00"), plan.Tracks[1].End);

        Assert.Equal(At("06:10:00"), plan.Tracks[2].Start);
        Assert.Null(plan.Tracks[2].End);
    }

    [Fact]
    public void CreatePlan_MultipleFiles_ResetsRangesPerFileAndSetsSourceFields()
    {
        const string text = """
            PERFORMER "Artist"
            TITLE "Double Album"
            FILE "disc1.flac" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 00 01:50:00
                INDEX 01 02:00:00
            FILE "disc2.MP3" MP3
              TRACK 03 AUDIO
                TITLE "Three"
                INDEX 01 00:00:00
              TRACK 04 AUDIO
                TITLE "Four"
                INDEX 00 01:00:00
                INDEX 01 01:30:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(4, plan.Tracks.Count);
        Assert.Equal(new[] { 1, 2, 3, 4 }, plan.Tracks.Select(t => t.TrackNumber));
        Assert.Equal(new[] { 0, 0, 1, 1 }, plan.Tracks.Select(t => t.SourceFileIndex));
        Assert.Equal(new[] { "disc1.flac", "disc1.flac", "disc2.MP3", "disc2.MP3" }, plan.Tracks.Select(t => t.SourceFileName));
        Assert.Equal(new[] { "01 - One.flac", "02 - Two.flac", "03 - Three.mp3", "04 - Four.mp3" }, plan.Tracks.Select(t => t.OutputFileName));

        Assert.Equal(At("00:00:00"), plan.Tracks[0].Start);
        Assert.Equal(At("02:00:00"), plan.Tracks[0].End);
        Assert.Equal(At("02:00:00"), plan.Tracks[1].Start);
        Assert.Null(plan.Tracks[1].End);

        Assert.Equal(At("00:00:00"), plan.Tracks[2].Start);
        Assert.Equal(At("01:30:00"), plan.Tracks[2].End);
        Assert.Equal(At("01:30:00"), plan.Tracks[3].Start);
        Assert.Null(plan.Tracks[3].End);

        Assert.Same(sheet.Files[0].Tracks[0], plan.Tracks[0].Track);
        Assert.Same(sheet.Files[0].Tracks[1], plan.Tracks[1].Track);
        Assert.Same(sheet.Files[1].Tracks[0], plan.Tracks[2].Track);
        Assert.Same(sheet.Files[1].Tracks[1], plan.Tracks[3].Track);
    }

    [Fact]
    public void CreatePlan_MultipleFilesWithPrepend_ResetsRangesPerFile()
    {
        const string text = """
            FILE "disc1.flac" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 00 00:05:00
                INDEX 01 00:10:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 01 02:00:00
            FILE "disc2.flac" WAVE
              TRACK 03 AUDIO
                TITLE "Three"
                INDEX 00 00:02:00
                INDEX 01 00:08:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet, PregapHandling.PrependToNextTrack);

        Assert.Equal(At("00:05:00"), plan.Tracks[0].Start);
        Assert.Equal(At("02:00:00"), plan.Tracks[0].End);
        Assert.Equal(At("02:00:00"), plan.Tracks[1].Start);
        Assert.Null(plan.Tracks[1].End);
        Assert.Equal(At("00:02:00"), plan.Tracks[2].Start);
        Assert.Null(plan.Tracks[2].End);
    }

    [Theory]
    [InlineData("FILE \"album.FLAC\" WAVE", "01 - Song.flac")]
    [InlineData("FILE \"disc\" FLAC", "01 - Song.flac")]
    [InlineData("FILE \"disc\" WAVE", "01 - Song.wav")]
    [InlineData("FILE \"disc\" WAV", "01 - Song.wav")]
    [InlineData("FILE \"disc\" MP3", "01 - Song.mp3")]
    [InlineData("FILE \"disc\" AIFF", "01 - Song.aiff")]
    [InlineData("FILE \"disc\" AIFC", "01 - Song.aif")]
    [InlineData("FILE \"disc\" OGG", "01 - Song.ogg")]
    [InlineData("FILE \"disc\" OPUS", "01 - Song.opus")]
    [InlineData("FILE \"disc\" APE", "01 - Song.ape")]
    [InlineData("FILE \"disc\" WAVPACK", "01 - Song.wv")]
    [InlineData("FILE \"disc\" WV", "01 - Song.wv")]
    [InlineData("FILE \"disc\" M4A", "01 - Song.m4a")]
    [InlineData("FILE \"disc\" MP4", "01 - Song.m4a")]
    [InlineData("FILE \"disc\" BINARY", "01 - Song.bin")]
    [InlineData("FILE \"disc\" UNKNOWN", "01 - Song.wav")]
    public void CreatePlan_Extension_ComesFromFileNameElseFileType(string fileLine, string expectedName)
    {
        string text = $"""
            {fileLine}
              TRACK 01 AUDIO
                TITLE "Song"
                INDEX 01 00:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(expectedName, Assert.Single(plan.Tracks).OutputFileName);
    }

    [Theory]
    [InlineData("flac", "01 - Song.flac")]
    [InlineData("Mp3", "01 - Song.mp3")]
    [InlineData("wavpack", "01 - Song.wv")]
    [InlineData("unknown", "01 - Song.wav")]
    public void CreatePlan_FileTypeMapping_IsCaseInsensitive(string fileType, string expectedName)
    {
        CueSheet sheet = new()
        {
            Files =
            [
                new CueFile
                {
                    Name = "disc",
                    Type = fileType,
                    Tracks =
                    [
                        new CueTrack
                        {
                            Number = 1,
                            Title = "Song",
                            Start = CueTime.Parse("00:00:00"),
                        },
                    ],
                },
            ],
        };

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(expectedName, Assert.Single(plan.Tracks).OutputFileName);
    }

    [Fact]
    public void CreatePlan_FileNameWithPathSeparators_UsesFinalSegmentExtension()
    {
        CueSheet sheet = new()
        {
            Files =
            [
                new CueFile
                {
                    Name = @"folder.name/disc.FLAC",
                    Type = "WAVE",
                    Tracks =
                    [
                        new CueTrack
                        {
                            Number = 1,
                            Title = "Song",
                            Start = CueTime.Parse("00:00:00"),
                        },
                    ],
                },
            ],
        };

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal("01 - Song.flac", Assert.Single(plan.Tracks).OutputFileName);
    }

    [Fact]
    public void CreatePlan_DuplicateNames_GetNumberedSuffixBeforeExtension()
    {
        const string text = """
            FILE "disc1.flac" WAVE
              TRACK 01 AUDIO
                TITLE "Intro"
                INDEX 01 00:00:00
            FILE "disc2.flac" WAVE
              TRACK 01 AUDIO
                TITLE "INTRO"
                INDEX 01 00:00:00
            FILE "disc3.flac" WAVE
              TRACK 01 AUDIO
                TITLE "Intro"
                INDEX 01 00:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(
            new[] { "01 - Intro.flac", "01 - INTRO (2).flac", "01 - Intro (3).flac" },
            plan.Tracks.Select(t => t.OutputFileName));
    }

    [Fact]
    public void CreatePlan_CollisionWithExistingSuffixedName_SkipsTakenName()
    {
        const string text = """
            FILE "disc1.flac" WAVE
              TRACK 01 AUDIO
                TITLE "Intro (2)"
                INDEX 01 00:00:00
            FILE "disc2.flac" WAVE
              TRACK 01 AUDIO
                TITLE "Intro"
                INDEX 01 00:00:00
            FILE "disc3.flac" WAVE
              TRACK 01 AUDIO
                TITLE "Intro"
                INDEX 01 00:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(
            new[] { "01 - Intro (2).flac", "01 - Intro.flac", "01 - Intro (3).flac" },
            plan.Tracks.Select(t => t.OutputFileName));
        Assert.Equal(3, plan.Tracks.Select(t => t.OutputFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void CreatePlan_CollisionAcrossDifferentExtensions_IsNotACollision()
    {
        const string text = """
            FILE "disc1.flac" FLAC
              TRACK 01 AUDIO
                TITLE "Intro"
                INDEX 01 00:00:00
            FILE "disc2.wav" WAVE
              TRACK 01 AUDIO
                TITLE "Intro"
                INDEX 01 00:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(
            new[] { "01 - Intro.flac", "01 - Intro.wav" },
            plan.Tracks.Select(t => t.OutputFileName));
    }

    [Fact]
    public void CreatePlan_CustomTemplate_FlowsThroughAndResolvesFallbackTitle()
    {
        const string text = """
            PERFORMER "Album Artist"
            TITLE "Album"
            FILE "album.flac" FLAC
              TRACK 01 AUDIO
                TITLE "One"
                PERFORMER "Track Artist"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 01 01:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet, nameTemplate: "{track:000} - {performer} - {album} - {title}");

        // Template tokens use resolved values: {title} falls back to "Track NN", {performer} to the album performer, {album} is the album title.
        Assert.Equal("001 - Track Artist - Album - One.flac", plan.Tracks[0].OutputFileName);
        Assert.Equal("002 - Album Artist - Album - Track 02.flac", plan.Tracks[1].OutputFileName);
    }

    [Fact]
    public void CreatePlan_NullOrBlankTemplate_UsesDefaultTemplate()
    {
        CueSheet sheet = CueParser.Parse(NoPregapSheet);

        Assert.Equal("01 - One.wav", SplitPlanner.CreatePlan(sheet, nameTemplate: null).Tracks[0].OutputFileName);
        Assert.Equal("01 - One.wav", SplitPlanner.CreatePlan(sheet, nameTemplate: "   ").Tracks[0].OutputFileName);
        Assert.Equal("01 - One.wav", SplitPlanner.CreatePlan(sheet, nameTemplate: "").Tracks[0].OutputFileName);
    }

    [Fact]
    public void CreatePlan_TitleAndPerformerFallbacks()
    {
        const string text = """
            PERFORMER "Album Artist"
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                PERFORMER "Track Artist"
                TITLE "One"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                INDEX 01 01:00:00
              TRACK 03 AUDIO
                PERFORMER "   "
                TITLE "   "
                INDEX 01 02:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal("Track Artist", plan.Tracks[0].Performer);
        Assert.Equal("One", plan.Tracks[0].Title);

        Assert.Equal("Album Artist", plan.Tracks[1].Performer);
        Assert.Equal("Track 02", plan.Tracks[1].Title);
        Assert.Equal("02 - Track 02.wav", plan.Tracks[1].OutputFileName);

        Assert.Equal("Album Artist", plan.Tracks[2].Performer);
        Assert.Equal("Track 03", plan.Tracks[2].Title);
        Assert.Equal("03 - Track 03.wav", plan.Tracks[2].OutputFileName);
    }

    [Fact]
    public void CreatePlan_NoTrackOrAlbumPerformer_YieldsEmptyPerformer()
    {
        const string text = """
            FILE "album.wav" WAVE
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        PlannedTrack track = Assert.Single(SplitPlanner.CreatePlan(sheet).Tracks);

        Assert.Equal(string.Empty, track.Performer);
    }

    [Fact]
    public void CreatePlan_ZeroLengthRange_IsAllowed()
    {
        const string text = """
            FILE "album.flac" FLAC
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 00 00:00:00
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 00 01:00:00
                INDEX 01 01:00:00
              TRACK 03 AUDIO
                TITLE "Three"
                INDEX 00 01:00:00
                INDEX 01 02:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        SplitPlan prepend = SplitPlanner.CreatePlan(sheet, PregapHandling.PrependToNextTrack);
        Assert.Equal(At("00:00:00"), prepend.Tracks[0].Start);
        Assert.Equal(At("01:00:00"), prepend.Tracks[0].End);
        Assert.Equal(At("01:00:00"), prepend.Tracks[1].Start);
        Assert.Equal(At("01:00:00"), prepend.Tracks[1].End);
        Assert.Equal(At("01:00:00"), prepend.Tracks[2].Start);
        Assert.Null(prepend.Tracks[2].End);

        SplitPlan remove = SplitPlanner.CreatePlan(sheet, PregapHandling.RemoveGaps);
        Assert.Equal(At("00:00:00"), remove.Tracks[0].Start);
        Assert.Equal(At("01:00:00"), remove.Tracks[0].End);
        Assert.Equal(At("01:00:00"), remove.Tracks[1].Start);
        Assert.Equal(At("01:00:00"), remove.Tracks[1].End);
        Assert.Equal(At("02:00:00"), remove.Tracks[2].Start);
        Assert.Null(remove.Tracks[2].End);
    }

    [Theory]
    [InlineData(PregapHandling.PrependToNextTrack)]
    [InlineData(PregapHandling.RemoveGaps)]
    public void CreatePlan_PregapBeforePreviousStart_ThrowsInvalidOperationException(PregapHandling pregap)
    {
        const string text = """
            FILE "album.flac" FLAC
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 01 00:10:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 00 00:05:00
                INDEX 01 00:20:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => SplitPlanner.CreatePlan(sheet, pregap));

        Assert.Contains("01", ex.Message);
        Assert.Contains("before", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreatePlan_PrependWithOwnPregapAfterNextPregap_ThrowsWithTrackNumber()
    {
        const string text = """
            FILE "album.flac" FLAC
              TRACK 01 AUDIO
                TITLE "One"
                INDEX 00 00:05:00
                INDEX 01 00:10:00
              TRACK 02 AUDIO
                TITLE "Two"
                INDEX 00 00:02:00
                INDEX 01 00:20:00
            """;
        CueSheet sheet = CueParser.Parse(text);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => SplitPlanner.CreatePlan(sheet, PregapHandling.PrependToNextTrack));

        Assert.Contains("01", ex.Message);
        Assert.Contains("before", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreatePlan_NullSheet_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SplitPlanner.CreatePlan(null!));
    }

    [Fact]
    public void CreatePlan_PreservesSheetOrderAndTrackReferences()
    {
        const string text = """
            FILE "disc1.flac" FLAC
              TRACK 01 AUDIO
                TITLE "A"
                INDEX 01 00:00:00
              TRACK 02 AUDIO
                TITLE "B"
                INDEX 01 01:00:00
            FILE "disc2.flac" FLAC
              TRACK 03 AUDIO
                TITLE "C"
                INDEX 01 00:00:00
            """;
        CueSheet sheet = CueParser.Parse(text);
        CueTrack[] expectedTracks = sheet.Tracks.ToArray();

        int[] countsBefore = [sheet.Files.Count, sheet.TrackCount];
        SplitPlan plan = SplitPlanner.CreatePlan(sheet);

        Assert.Equal(expectedTracks.Length, plan.Tracks.Count);
        for (int i = 0; i < expectedTracks.Length; i++)
        {
            Assert.Same(expectedTracks[i], plan.Tracks[i].Track);
            Assert.Equal(expectedTracks[i].Number, plan.Tracks[i].TrackNumber);
        }

        Assert.Equal(countsBefore, new[] { sheet.Files.Count, sheet.TrackCount });
    }
}
