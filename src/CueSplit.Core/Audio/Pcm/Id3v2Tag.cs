using System.Buffers.Binary;
using System.Text;

namespace CueSplit.Core.Audio.Pcm;

/// <summary>
/// Builds and parses the ID3v2 tag embedded in AIFF files (as an <c>ID3 </c> chunk) and in WAV
/// files. Tags are written as ID3v2.4 with UTF-8 text frames, matching what ffmpeg produces.
/// </summary>
internal static class Id3v2Tag
{
    private const int FrameHeaderSize = 10;
    private const int TagHeaderSize = 10;
    private const int MaxTagBodySize = 0x0FFFFFFF;

    /// <summary>Builds a complete ID3v2.4 tag, or <see langword="null"/> when there are no tags.</summary>
    public static byte[]? Build(TrackMetadata metadata)
    {
        var frames = new List<(string Id, string Value)>(7);
        AddFrame(frames, "TRCK", AudioTags.FormatTrackNumber(metadata));
        AddFrame(frames, "TIT2", metadata.Title);
        AddFrame(frames, "TPE1", metadata.Performer);
        AddFrame(frames, "TALB", metadata.Album);
        AddFrame(frames, "TPE2", metadata.AlbumPerformer);
        AddFrame(frames, "TDRC", metadata.Date);
        AddFrame(frames, "TCON", metadata.Genre);

        if (frames.Count == 0)
        {
            return null;
        }

        using MemoryStream body = new();
        foreach ((string id, string value) in frames)
        {
            byte[] text = Encoding.UTF8.GetBytes(value);
            int payloadSize = 1 + text.Length + 1; // encoding byte + text + NUL terminator
            byte[] frame = new byte[FrameHeaderSize + payloadSize];
            Encoding.ASCII.GetBytes(id, frame.AsSpan(0, 4));
            WriteSyncSafeSize(frame.AsSpan(4, 4), payloadSize);
            frame[FrameHeaderSize] = 0x03; // UTF-8 (ID3v2.4)
            text.CopyTo(frame, FrameHeaderSize + 1);
            frame[^1] = 0;
            body.Write(frame);
        }

        int bodyLength = checked((int)body.Length);
        if (bodyLength > MaxTagBodySize)
        {
            throw new AudioSplitException("The track metadata is too large for an ID3v2 tag.");
        }

        byte[] tag = new byte[TagHeaderSize + bodyLength];
        tag[0] = (byte)'I';
        tag[1] = (byte)'D';
        tag[2] = (byte)'3';
        tag[3] = 4; // ID3v2.4
        tag[4] = 0;
        tag[5] = 0;
        WriteSyncSafeSize(tag.AsSpan(6, 4), bodyLength);
        body.ToArray().CopyTo(tag, TagHeaderSize);
        return tag;
    }

    /// <summary>Parses text frames of an ID3v2.2/2.3/2.4 tag into canonical tags. Malformed data is ignored.</summary>
    public static void Parse(ReadOnlySpan<byte> data, Dictionary<string, string> tags)
    {
        if (data.Length < TagHeaderSize || data[0] != 'I' || data[1] != 'D' || data[2] != '3')
        {
            return;
        }

        int major = data[3];
        if (major is < 2 or > 4)
        {
            return;
        }

        byte flags = data[5];
        if ((flags & 0x80) != 0)
        {
            // Unsynchronised tags are rare in WAV/AIFF and not worth decoding for tag fallback.
            return;
        }

        int bodySize = ReadSyncSafeSize(data.Slice(6, 4));
        int end = Math.Min(data.Length, TagHeaderSize + bodySize);
        int pos = TagHeaderSize;

        if ((flags & 0x40) != 0)
        {
            if (pos + 4 > end)
            {
                return;
            }

            long extendedSize;
            if (major == 4)
            {
                extendedSize = ReadSyncSafeSize(data.Slice(pos, 4));
            }
            else
            {
                extendedSize = (long)BinaryPrimitives.ReadUInt32BigEndian(data.Slice(pos, 4)) + 4;
            }

            if (extendedSize < 4 || extendedSize > end - pos)
            {
                return;
            }

            pos += (int)extendedSize;
        }

        int headerSize = major == 2 ? 6 : FrameHeaderSize;
        while (pos + headerSize <= end)
        {
            if (data[pos] == 0)
            {
                break; // padding
            }

            string id;
            int frameSize;
            int payloadStart;

            if (major == 2)
            {
                id = Encoding.ASCII.GetString(data.Slice(pos, 3));
                frameSize = (data[pos + 3] << 16) | (data[pos + 4] << 8) | data[pos + 5];
                payloadStart = pos + 6;
            }
            else
            {
                id = Encoding.ASCII.GetString(data.Slice(pos, 4));
                ReadOnlySpan<byte> sizeBytes = data.Slice(pos + 4, 4);
                long rawSize = major == 4
                    ? ReadSyncSafeSize(sizeBytes)
                    : BinaryPrimitives.ReadUInt32BigEndian(sizeBytes);
                if (rawSize > int.MaxValue)
                {
                    break;
                }

                frameSize = (int)rawSize;
                payloadStart = pos + FrameHeaderSize;
            }

            if (frameSize <= 0 || frameSize > end - payloadStart)
            {
                break;
            }

            if (MapFrameId(id) is { } key)
            {
                string? value = DecodeFrameText(data.Slice(payloadStart, frameSize));
                AudioTags.AddIfMissing(tags, key, value);
            }

            pos = payloadStart + frameSize;
        }
    }

    private static string? MapFrameId(string id) => id.ToUpperInvariant() switch
    {
        "TIT2" or "TT2" => AudioTags.Title,
        "TPE1" or "TP1" => AudioTags.Artist,
        "TALB" or "TAL" => AudioTags.Album,
        "TPE2" or "TP2" => AudioTags.AlbumArtist,
        "TCON" or "TCO" => AudioTags.Genre,
        "TDRC" or "TYER" or "TYE" or "TDAT" => AudioTags.Date,
        "TRCK" or "TRK" => AudioTags.Track,
        _ => null,
    };

    private static string? DecodeFrameText(ReadOnlySpan<byte> payload)
    {
        if (payload.Length == 0)
        {
            return null;
        }

        byte encoding = payload[0];
        ReadOnlySpan<byte> text = payload[1..];
        string decoded = encoding switch
        {
            0 => Encoding.Latin1.GetString(text),
            1 => DecodeUtf16(text),
            2 => Encoding.BigEndianUnicode.GetString(text),
            3 => Encoding.UTF8.GetString(text),
            _ => string.Empty,
        };

        // ID3v2.4 allows several NUL-separated values in one text frame; the first is enough here.
        int terminator = decoded.IndexOf('\0');
        if (terminator >= 0)
        {
            decoded = decoded[..terminator];
        }

        return decoded.Replace("\uFEFF", string.Empty, StringComparison.Ordinal).Trim();
    }

    private static string DecodeUtf16(ReadOnlySpan<byte> text)
    {
        if (text.Length >= 2)
        {
            if (text[0] == 0xFF && text[1] == 0xFE)
            {
                return Encoding.Unicode.GetString(text[2..]);
            }

            if (text[0] == 0xFE && text[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(text[2..]);
            }
        }

        return Encoding.Unicode.GetString(text);
    }

    private static int ReadSyncSafeSize(ReadOnlySpan<byte> bytes) =>
        ((bytes[0] & 0x7F) << 21)
        | ((bytes[1] & 0x7F) << 14)
        | ((bytes[2] & 0x7F) << 7)
        | (bytes[3] & 0x7F);

    private static void WriteSyncSafeSize(Span<byte> destination, int size)
    {
        destination[0] = (byte)((size >> 21) & 0x7F);
        destination[1] = (byte)((size >> 14) & 0x7F);
        destination[2] = (byte)((size >> 7) & 0x7F);
        destination[3] = (byte)(size & 0x7F);
    }

    private static void AddFrame(List<(string Id, string Value)> frames, string id, string? value)
    {
        string? cleaned = AudioTags.Clean(value);
        if (cleaned is not null)
        {
            frames.Add((id, cleaned));
        }
    }
}
