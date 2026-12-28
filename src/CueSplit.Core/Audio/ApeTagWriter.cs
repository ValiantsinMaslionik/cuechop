using System.Buffers.Binary;
using System.Text;

namespace CueSplit.Core.Audio;

/// <summary>
/// Appends an APEv2 tag (header, UTF-8 text items, footer) to a freshly encoded APE file.
/// mac.exe's own <c>-t</c> option splits values on <c>|</c>, so writing the tag directly keeps
/// arbitrary tag text intact.
/// </summary>
internal static class ApeTagWriter
{
    private const uint TagVersion = 2000;
    private const uint FlagContainsHeader = 1u << 31;
    private const uint FlagIsHeader = 1u << 29;
    private const int BlockSize = 32;

    public static void Write(string filePath, TrackMetadata metadata)
    {
        var items = new List<(string Key, string Value)>();
        AddItem(items, "Title", metadata.Title);
        AddItem(items, "Artist", metadata.Performer);
        AddItem(items, "Album", metadata.Album);
        AddItem(items, "Album Artist", metadata.AlbumPerformer);
        AddItem(items, "Year", metadata.Date);
        AddItem(items, "Genre", metadata.Genre);
        AddItem(items, "Track", AudioTags.FormatTrackNumber(metadata));

        if (items.Count == 0)
        {
            return;
        }

        using MemoryStream itemStream = new();
        using (BinaryWriter writer = new(itemStream, Encoding.UTF8, leaveOpen: true))
        {
            foreach ((string key, string value) in items)
            {
                byte[] valueBytes = Encoding.UTF8.GetBytes(value);
                writer.Write((uint)valueBytes.Length);
                writer.Write(0u);
                writer.Write(Encoding.ASCII.GetBytes(key));
                writer.Write((byte)0);
                writer.Write(valueBytes);
            }
        }

        byte[] itemBytes = itemStream.ToArray();
        uint tagSize = (uint)(itemBytes.Length + BlockSize);
        uint itemCount = (uint)items.Count;

        using FileStream stream = new(filePath, FileMode.Open, FileAccess.Write, FileShare.None);
        stream.Seek(0, SeekOrigin.End);
        WriteBlock(stream, tagSize, itemCount, FlagContainsHeader | FlagIsHeader);
        stream.Write(itemBytes);
        WriteBlock(stream, tagSize, itemCount, FlagContainsHeader);
    }

    private static void AddItem(List<(string Key, string Value)> items, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            items.Add((key, value));
        }
    }

    private static void WriteBlock(Stream stream, uint tagSize, uint itemCount, uint flags)
    {
        Span<byte> block = stackalloc byte[BlockSize];
        block.Clear();
        "APETAGEX"u8.CopyTo(block);
        BinaryPrimitives.WriteUInt32LittleEndian(block[8..], TagVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(block[12..], tagSize);
        BinaryPrimitives.WriteUInt32LittleEndian(block[16..], itemCount);
        BinaryPrimitives.WriteUInt32LittleEndian(block[20..], flags);
        stream.Write(block);
    }
}
