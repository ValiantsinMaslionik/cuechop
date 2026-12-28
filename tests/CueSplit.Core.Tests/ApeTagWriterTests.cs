using System.Buffers.Binary;
using System.Text;
using CueSplit.Core.Audio;

namespace CueSplit.Core.Tests;

public sealed class ApeTagWriterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cuesplit-tests", Guid.NewGuid().ToString("N"));

    public ApeTagWriterTests() => Directory.CreateDirectory(_directory);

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

    [Fact]
    public void Write_WithMetadata_AppendsApeV2HeaderItemsAndFooter()
    {
        string path = CreateFile([0xAA, 0xBB]);
        var metadata = new TrackMetadata(3, 12, "Тест | Title=1", "Artist", "Album", "Album Artist", "Rock", "2026");

        ApeTagWriter.Write(path, metadata);

        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, bytes[..2]);

        ReadOnlySpan<byte> header = bytes.AsSpan(2, 32);
        Assert.Equal("APETAGEX", Encoding.ASCII.GetString(header[..8]));
        Assert.Equal(2000u, BinaryPrimitives.ReadUInt32LittleEndian(header[8..]));
        uint tagSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        Assert.Equal((uint)(bytes.Length - 2 - 32), tagSize);
        Assert.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(header[16..]));
        Assert.Equal(0xA0000000u, BinaryPrimitives.ReadUInt32LittleEndian(header[20..]));

        ReadOnlySpan<byte> footer = bytes.AsSpan(bytes.Length - 32, 32);
        Assert.Equal("APETAGEX", Encoding.ASCII.GetString(footer[..8]));
        Assert.Equal(2000u, BinaryPrimitives.ReadUInt32LittleEndian(footer[8..]));
        Assert.Equal(tagSize, BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]));
        Assert.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]));
        Assert.Equal(0x80000000u, BinaryPrimitives.ReadUInt32LittleEndian(footer[20..]));

        Dictionary<string, string> items = ReadItems(bytes.AsSpan(2 + 32, (int)tagSize - 32));
        Assert.Equal("Тест | Title=1", items["Title"]);
        Assert.Equal("Artist", items["Artist"]);
        Assert.Equal("Album", items["Album"]);
        Assert.Equal("Album Artist", items["Album Artist"]);
        Assert.Equal("2026", items["Year"]);
        Assert.Equal("Rock", items["Genre"]);
        Assert.Equal("03/12", items["Track"]);
    }

    [Fact]
    public void Write_BlankMetadata_LeavesFileUnchanged()
    {
        string path = CreateFile([0x01]);

        ApeTagWriter.Write(path, new TrackMetadata(0, 0, " ", string.Empty, null, null, "  ", null));

        Assert.Equal(new byte[] { 0x01 }, File.ReadAllBytes(path));
    }

    private string CreateFile(byte[] content)
    {
        string path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".ape");
        File.WriteAllBytes(path, content);
        return path;
    }

    private static Dictionary<string, string> ReadItems(ReadOnlySpan<byte> bytes)
    {
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        int position = 0;
        while (position < bytes.Length)
        {
            int valueLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[position..]);
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(bytes[(position + 4)..]));
            position += 8;

            int keyEnd = bytes[position..].IndexOf((byte)0);
            string key = Encoding.ASCII.GetString(bytes.Slice(position, keyEnd));
            position += keyEnd + 1;

            items[key] = Encoding.UTF8.GetString(bytes.Slice(position, valueLength));
            position += valueLength;
        }

        return items;
    }
}
