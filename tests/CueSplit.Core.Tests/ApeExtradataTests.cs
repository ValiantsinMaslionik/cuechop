using CueSplit.Core.Audio;

namespace CueSplit.Core.Tests;

public sealed class ApeExtradataTests
{
    [Theory]
    [InlineData("960f e803 0000", 1000)]
    [InlineData("960f d007 0000", 2000)]
    [InlineData("960f b80b 0000", 3000)]
    [InlineData("960f a00f 0000", 4000)]
    [InlineData("960f 8813 0000", 5000)]
    public void ParseCompressionLevel_FfprobeHexDump_ReturnsLevel(string groups, int expected)
    {
        string extradata = $"\n00000000: {groups}                           ......\n";

        Assert.Equal(expected, ApeExtradata.ParseCompressionLevel(extradata));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a hex dump")]
    [InlineData("\n00000000: 960f\n")]
    [InlineData("\n00000000: 960f 8403 0000                           ......\n")]
    [InlineData("\n00000000: 96gg d007 0000                           ......\n")]
    public void ParseCompressionLevel_MissingMalformedOrUnknown_FallsBackToNormal(string? extradata)
    {
        Assert.Equal(2000, ApeExtradata.ParseCompressionLevel(extradata));
    }
}
