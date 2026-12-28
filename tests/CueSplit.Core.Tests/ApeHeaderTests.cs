using CueSplit.Core.Audio;

namespace CueSplit.Core.Tests;

public sealed class ApeHeaderTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cuesplit-tests", Guid.NewGuid().ToString("N"));

    public ApeHeaderTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(3000)]
    [InlineData(4000)]
    [InlineData(5000)]
    public void ReadCompressionLevel_ModernHeader_ReadsLevelAtDescriptorOffset(int level)
    {
        string path = WriteHeader(version: 3990, level, offset: 52);

        Assert.Equal(level, ApeHeader.ReadCompressionLevel(path));
    }

    [Fact]
    public void ReadCompressionLevel_LegacyHeader_ReadsLevelAfterVersion()
    {
        string path = WriteHeader(version: 3950, level: 3000, offset: 6);

        Assert.Equal(3000, ApeHeader.ReadCompressionLevel(path));
    }

    [Theory]
    [InlineData(900)]
    [InlineData(6000)]
    [InlineData(0)]
    public void ReadCompressionLevel_UnknownLevel_FallsBackToNormal(int level)
    {
        string path = WriteHeader(version: 3990, level, offset: 52);

        Assert.Equal(2000, ApeHeader.ReadCompressionLevel(path));
    }

    [Fact]
    public void ReadCompressionLevel_WrongMagicOrTruncatedHeader_FallsBackToNormal()
    {
        string wrongMagic = Path.Combine(_directory, "wrong.ape");
        File.WriteAllBytes(wrongMagic, [0x01, 0x02, 0x03, 0x04]);
        string truncated = Path.Combine(_directory, "short.ape");
        byte[] header = new byte[20];
        "MAC "u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(4), (ushort)3990);
        File.WriteAllBytes(truncated, header);

        Assert.Equal(2000, ApeHeader.ReadCompressionLevel(wrongMagic));
        Assert.Equal(2000, ApeHeader.ReadCompressionLevel(truncated));
        Assert.Equal(2000, ApeHeader.ReadCompressionLevel(Path.Combine(_directory, "missing.ape")));
    }

    private string WriteHeader(int version, int level, int offset)
    {
        string path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".ape");
        byte[] header = new byte[54];
        "MAC "u8.CopyTo(header);
        BitConverter.TryWriteBytes(header.AsSpan(4), (ushort)version);
        BitConverter.TryWriteBytes(header.AsSpan(offset), (ushort)level);
        File.WriteAllBytes(path, header);
        return path;
    }
}
