using CueSplit.Core;

namespace CueSplit.Core.Tests;

public class CueTimeTests
{
    [Fact]
    public void Parse_ValidTime_ExposesPartsAndTotalFrames()
    {
        CueTime time = CueTime.Parse("04:32:68");

        Assert.Equal(4, time.Minutes);
        Assert.Equal(32, time.Seconds);
        Assert.Equal(68, time.Frames);
        Assert.Equal((4 * 60 + 32) * 75L + 68, time.TotalFrames);
        Assert.Equal("04:32:68", time.ToString());
    }

    [Theory]
    [InlineData(0, "00:00:00")]
    [InlineData(74, "00:00:74")]
    [InlineData(75, "00:01:00")]
    [InlineData(20468, "04:32:68")]
    [InlineData(4500 + 150 + 74, "01:02:74")]
    [InlineData(6000 * 75, "100:00:00")]
    public void FromTotalFrames_FormatsAndRoundTrips(long totalFrames, string expected)
    {
        CueTime time = CueTime.FromTotalFrames(totalFrames);

        Assert.Equal(totalFrames, time.TotalFrames);
        Assert.Equal(expected, time.ToString());
        Assert.Equal(time, CueTime.Parse(expected));
    }

    [Fact]
    public void ToTimeSpan_ConvertsFramesAt75PerSecond()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), CueTime.Parse("00:01:00").ToTimeSpan());
        Assert.Equal(TimeSpan.FromSeconds(1 / 75.0), CueTime.Parse("00:00:01").ToTimeSpan());
        Assert.Equal(272.9066666666667, CueTime.Parse("04:32:68").ToTimeSpan().TotalSeconds, precision: 6);
    }

    [Theory]
    [InlineData("00:60:00")]
    [InlineData("00:00:75")]
    [InlineData("-1:00:00")]
    [InlineData("1:2")]
    [InlineData("00:00")]
    [InlineData("00:00:00:00")]
    [InlineData("aa:bb:cc")]
    [InlineData("00:00:0x")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("99999999999999999999:00:00")]
    public void TryParse_InvalidText_ReturnsFalse(string text)
    {
        Assert.False(CueTime.TryParse(text, out _));
    }

    [Fact]
    public void Parse_InvalidText_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => CueTime.Parse("00:00:99"));
    }

    [Fact]
    public void Constructor_RejectsOutOfRangeParts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CueTime(-1, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CueTime(0, 60, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CueTime(0, 0, 75));
    }

    [Fact]
    public void FromTotalFrames_RejectsNegative()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CueTime.FromTotalFrames(-1));
    }

    [Fact]
    public void ComparisonOperators_UseTotalFrames()
    {
        CueTime earlier = CueTime.Parse("00:59:74");
        CueTime later = CueTime.Parse("01:00:00");

        Assert.True(earlier < later);
        Assert.True(earlier <= later);
        Assert.True(later > earlier);
        Assert.True(later >= earlier);
        Assert.True(earlier <= CueTime.Parse("00:59:74"));
        Assert.Equal(-1, earlier.CompareTo(later));
    }
}
