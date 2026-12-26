using CueSplit.Core;

namespace CueSplit.Core.Tests;

public class TrackFileNameBuilderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FormatBaseName_NullOrBlankTemplate_UsesDefaultTemplate(string? template)
    {
        string result = TrackFileNameBuilder.FormatBaseName(template!, 1, "Intro", "Artist", "Album");

        Assert.Equal("01 - Intro", result);
    }

    [Fact]
    public void FormatBaseName_DefaultTemplate_PadsTrackNumberToTwoDigits()
    {
        Assert.Equal("{track:00} - {title}", TrackFileNameBuilder.DefaultTemplate);
        Assert.Equal("01 - Speak to Me", TrackFileNameBuilder.FormatBaseName(
            TrackFileNameBuilder.DefaultTemplate, 1, "Speak to Me", null, null));
        Assert.Equal("12 - Breathe", TrackFileNameBuilder.FormatBaseName(
            TrackFileNameBuilder.DefaultTemplate, 12, "Breathe", null, null));
    }

    [Theory]
    [InlineData("{track}", 7, "7")]
    [InlineData("{track:0}", 7, "7")]
    [InlineData("{track:00}", 7, "07")]
    [InlineData("{track:000}", 7, "007")]
    [InlineData("{track:000}", 123, "123")]
    [InlineData("{track:0000}", 12, "0012")]
    public void FormatBaseName_TrackToken_PadsToRequestedWidth(string template, int trackNumber, string expected)
    {
        string result = TrackFileNameBuilder.FormatBaseName(template, trackNumber, "Song", null, null);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FormatBaseName_MissingTitle_FallsBackToTrackNumber(string? title)
    {
        string result = TrackFileNameBuilder.FormatBaseName("{title}", 3, title, null, null);

        Assert.Equal("Track 03", result);
    }

    [Fact]
    public void FormatBaseName_TrimsTitleAndMetadata()
    {
        string result = TrackFileNameBuilder.FormatBaseName(
            "{title}", 4, "  Song Title  ", "  Artist  ", "  Album  ");

        Assert.Equal("Song Title", result);
    }

    [Fact]
    public void FormatBaseName_PerformerAndAlbumTokens_ExpandValues()
    {
        string result = TrackFileNameBuilder.FormatBaseName(
            "{performer} - {album} - {title}", 2, "Song", "Artist", "Album");

        Assert.Equal("Artist - Album - Song", result);
    }

    [Fact]
    public void FormatBaseName_MissingPerformerAndAlbum_ExpandToEmpty()
    {
        string result = TrackFileNameBuilder.FormatBaseName(
            "{track}-{performer}-{album}", 1, "Song", "   ", null);

        Assert.Equal("1--", result);
    }

    [Fact]
    public void FormatBaseName_TokensAreCaseInsensitive()
    {
        string result = TrackFileNameBuilder.FormatBaseName(
            "{TRACK:00} - {Title} - {PERFORMER} - {Album}", 5, "Song", "Artist", "Album");

        Assert.Equal("05 - Song - Artist - Album", result);
    }

    [Fact]
    public void FormatBaseName_UnknownTokensAndStrayBraces_StayLiteral()
    {
        Assert.Equal("{genre} - Song", TrackFileNameBuilder.FormatBaseName(
            "{genre} - {title}", 1, "Song", null, null));
        // Malformed tokens stay literal during expansion, then the whole name is sanitized (':' is invalid).
        Assert.Equal("{track_0x} - Song", TrackFileNameBuilder.FormatBaseName(
            "{track:0x} - {title}", 1, "Song", null, null));
        Assert.Equal("{track_} - Song", TrackFileNameBuilder.FormatBaseName(
            "{track:} - {title}", 1, "Song", null, null));
        Assert.Equal("A{title", TrackFileNameBuilder.FormatBaseName(
            "A{title", 1, "Song", null, null));
        Assert.Equal("Song}", TrackFileNameBuilder.FormatBaseName(
            "{title}}", 1, "Song", null, null));
        Assert.Equal("}", TrackFileNameBuilder.FormatBaseName(
            "}", 1, "Song", null, null));
    }

    [Fact]
    public void FormatBaseName_InvalidCharacters_AreReplaced()
    {
        string result = TrackFileNameBuilder.FormatBaseName(
            "{title}", 1, "AC/DC: Back\\In?Black*", null, null);

        Assert.Equal("AC_DC_ Back_In_Black_", result);
    }

    [Fact]
    public void FormatBaseName_ReservedName_IsPrefixed()
    {
        Assert.Equal("_CON", TrackFileNameBuilder.FormatBaseName("{title}", 1, "CON", null, null));
        Assert.Equal("_com1", TrackFileNameBuilder.FormatBaseName("{title}", 1, "com1", null, null));

        // Reserved-name detection applies to the whole formatted base name, not individual tokens.
        Assert.Equal("01 - NUL", TrackFileNameBuilder.FormatBaseName(
            TrackFileNameBuilder.DefaultTemplate, 1, "NUL", null, null));
    }

    [Fact]
    public void FormatBaseName_StripsTrailingDotsAndSpaces()
    {
        string result = TrackFileNameBuilder.FormatBaseName("{title}", 1, "  Song...  ", null, null);

        Assert.Equal("Song", result);
    }

    [Fact]
    public void FormatBaseName_ResultThatSanitizesToEmpty_FallsBackToTrackNumber()
    {
        Assert.Equal("Track 05", TrackFileNameBuilder.FormatBaseName("{performer}", 5, "Song", null, null));
        Assert.Equal("Track 05", TrackFileNameBuilder.FormatBaseName("...", 5, "Song", null, null));
    }

    [Fact]
    public void FormatBaseName_LongTitle_IsTruncatedTo150CharsWithoutTrailingDot()
    {
        string title = new string('a', 149) + "." + new string('b', 50);

        string result = TrackFileNameBuilder.FormatBaseName("{title}", 1, title, null, null);

        Assert.Equal(new string('a', 149), result);
        Assert.Equal(149, result.Length);
    }

    [Fact]
    public void FormatBaseName_LongSingleToken_IsTruncatedTo150Chars()
    {
        string title = new string('x', 300);

        string result = TrackFileNameBuilder.FormatBaseName("{title}", 1, title, null, null);

        Assert.Equal(150, result.Length);
        Assert.Equal(new string('x', 150), result);
    }

    [Fact]
    public void FormatBaseName_PreservesUnicode()
    {
        string result = TrackFileNameBuilder.FormatBaseName(
            "{performer} - {title}", 1, "Jóga", "Björk", "日本語");

        Assert.Equal("Björk - Jóga", result);
    }

    [Fact]
    public void Sanitize_EmptyInput_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, TrackFileNameBuilder.Sanitize(""));
        Assert.Equal(string.Empty, TrackFileNameBuilder.Sanitize("   "));
        Assert.Equal(string.Empty, TrackFileNameBuilder.Sanitize("..."));
    }

    [Fact]
    public void Sanitize_ReplacesAllWindowsInvalidCharacters()
    {
        string result = TrackFileNameBuilder.Sanitize("a<b>c:d\"e/f\\g|h?i*j");

        Assert.Equal("a_b_c_d_e_f_g_h_i_j", result);
    }

    [Fact]
    public void Sanitize_ReplacesControlCharacters()
    {
        Assert.Equal("a_b_c", TrackFileNameBuilder.Sanitize("a\u0000b\u001fc"));
        Assert.Equal("a_b", TrackFileNameBuilder.Sanitize("a\tb"));
    }

    [Fact]
    public void Sanitize_KeepsUnicodeLettersAndDigits()
    {
        Assert.Equal("Björk - Jóga - 日本語 - Ωmega42", TrackFileNameBuilder.Sanitize("Björk - Jóga - 日本語 - Ωmega42"));
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("con", "_con")]
    [InlineData("PRN", "_PRN")]
    [InlineData("AUX", "_AUX")]
    [InlineData("NUL", "_NUL")]
    [InlineData("COM1", "_COM1")]
    [InlineData("com9", "_com9")]
    [InlineData("LPT1", "_LPT1")]
    [InlineData("lpt9", "_lpt9")]
    [InlineData("CON.txt", "_CON.txt")]
    public void Sanitize_ReservedDosDeviceNames_ArePrefixed(string input, string expected)
    {
        Assert.Equal(expected, TrackFileNameBuilder.Sanitize(input));
    }

    [Theory]
    [InlineData("CONCERT")]
    [InlineData("COM0")]
    [InlineData("COM10")]
    [InlineData("LPT0")]
    [InlineData("NULL")]
    [InlineData("My CON")]
    public void Sanitize_NamesContainingReservedWords_AreNotPrefixed(string input)
    {
        Assert.Equal(input, TrackFileNameBuilder.Sanitize(input));
    }

    [Fact]
    public void Sanitize_TrimsLeadingAndTrailingWhitespaceAndTrailingDots()
    {
        Assert.Equal("Track 1", TrackFileNameBuilder.Sanitize("  Track 1  "));
        Assert.Equal("Track 1", TrackFileNameBuilder.Sanitize("Track 1. . .  "));
        Assert.Equal("Track 1", TrackFileNameBuilder.Sanitize("Track 1. "));
        Assert.Equal(".hidden", TrackFileNameBuilder.Sanitize(" .hidden "));
    }

    [Fact]
    public void Sanitize_TruncatesLongNamesAndTrimsAgain()
    {
        string longName = new string('a', 149) + "." + new string('b', 50);

        string result = TrackFileNameBuilder.Sanitize(longName);

        Assert.Equal(149, result.Length);
        Assert.Equal(new string('a', 149), result);
        Assert.False(result.EndsWith('.'));
        Assert.False(result.EndsWith(' '));

        string spaces = new string('c', 148) + "  " + new string('d', 20);
        string resultWithSpaces = TrackFileNameBuilder.Sanitize(spaces);
        Assert.True(resultWithSpaces.Length <= 150);
        Assert.False(resultWithSpaces.EndsWith(' '));
    }

    [Fact]
    public void Sanitize_DoesNotCollapseSpacesOrUnderscores()
    {
        Assert.Equal("a  __  b", TrackFileNameBuilder.Sanitize("a  __  b"));
    }
}
