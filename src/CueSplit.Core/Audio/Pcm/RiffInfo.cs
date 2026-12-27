using System.Buffers.Binary;
using System.Text;

namespace CueSplit.Core.Audio.Pcm;

/// <summary>Builds and parses the RIFF <c>LIST INFO</c> chunk used by WAV files for tags.</summary>
internal static class RiffInfo
{
    /// <summary>
    /// Builds the payload of a <c>LIST</c> chunk (starting with <c>INFO</c>), or
    /// <see langword="null"/> when there is no non-empty metadata to write. The returned
    /// payload always has an even length.
    /// </summary>
    public static byte[]? BuildPayload(TrackMetadata metadata)
    {
        var entries = new List<(string Id, string Value)>(6);
        AddEntry(entries, "INAM", metadata.Title);
        AddEntry(entries, "IART", metadata.Performer);
        AddEntry(entries, "IPRD", metadata.Album);
        AddEntry(entries, "ICRD", metadata.Date);
        AddEntry(entries, "IGNR", metadata.Genre);
        AddEntry(entries, "IPRT", AudioTags.FormatTrackNumber(metadata));

        if (entries.Count == 0)
        {
            return null;
        }

        using MemoryStream payload = new();
        payload.Write("INFO"u8);
        Span<byte> size = stackalloc byte[4];

        foreach ((string id, string value) in entries)
        {
            byte[] text = Encoding.UTF8.GetBytes(value);
            payload.Write(Encoding.ASCII.GetBytes(id));
            BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(text.Length + 1));
            payload.Write(size);
            payload.Write(text);
            payload.WriteByte(0);
            if (((text.Length + 1) & 1) != 0)
            {
                payload.WriteByte(0);
            }
        }

        return payload.ToArray();
    }

    /// <summary>Parses a <c>LIST</c> chunk payload into canonical tags; non-INFO payloads are ignored.</summary>
    public static void ParseList(ReadOnlySpan<byte> payload, Dictionary<string, string> tags)
    {
        if (payload.Length < 4 || !payload[..4].SequenceEqual("INFO"u8))
        {
            return;
        }

        int pos = 4;
        while (pos + 8 <= payload.Length)
        {
            string id = Encoding.ASCII.GetString(payload.Slice(pos, 4));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(pos + 4, 4));
            long dataStart = pos + 8;
            if (size > (ulong)(payload.Length - dataStart))
            {
                break;
            }

            int length = (int)size;
            if (length > 0)
            {
                ReadOnlySpan<byte> textBytes = payload.Slice((int)dataStart, length);
                int end = textBytes.Length;
                while (end > 0 && textBytes[end - 1] == 0)
                {
                    end--;
                }

                if (end > 0 && MapInfoId(id) is { } key)
                {
                    AudioTags.AddIfMissing(tags, key, AudioTags.DecodeText(textBytes[..end]));
                }
            }

            pos = (int)dataStart + length + (length & 1);
        }
    }

    private static string? MapInfoId(string id) => id switch
    {
        "INAM" => AudioTags.Title,
        "IART" => AudioTags.Artist,
        "IPRD" => AudioTags.Album,
        "ICRD" => AudioTags.Date,
        "IGNR" => AudioTags.Genre,
        "IPRT" or "ITRK" => AudioTags.Track,
        "ICMT" => AudioTags.Comment,
        _ => null,
    };

    private static void AddEntry(List<(string Id, string Value)> entries, string id, string? value)
    {
        string? cleaned = AudioTags.Clean(value);
        if (cleaned is not null)
        {
            entries.Add((id, cleaned));
        }
    }
}
