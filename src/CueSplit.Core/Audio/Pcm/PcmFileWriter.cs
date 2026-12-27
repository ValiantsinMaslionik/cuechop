using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace CueSplit.Core.Audio.Pcm;

/// <summary>Builds canonical WAV/AIFF headers for sliced output files.</summary>
internal static class PcmFileWriter
{
    private const int WavPcmFmtSize = 16;
    private const int WavFloatFmtSize = 18;
    private const int AiffCommSize = 18;
    private const int AifcCommSize = 28;

    public static byte[] BuildHeader(PcmFormat format, long dataBytes, long sampleFrames, TrackMetadata? metadata = null)
    {
        return format.Container switch
        {
            PcmContainer.Wav => BuildWavHeader(format, dataBytes, metadata),
            PcmContainer.Aiff => BuildAiffHeader(format, dataBytes, sampleFrames, isAifc: false, metadata),
            PcmContainer.Aifc => BuildAiffHeader(format, dataBytes, sampleFrames, isAifc: true, metadata),
            _ => throw new AudioSplitException($"Unsupported PCM container '{format.Container}'."),
        };
    }

    private static byte[] BuildWavHeader(PcmFormat format, long dataBytes, TrackMetadata? metadata)
    {
        int fmtSize = format.IsFloat ? WavFloatFmtSize : WavPcmFmtSize;
        byte[]? infoPayload = metadata is null ? null : RiffInfo.BuildPayload(metadata);
        int infoChunkBytes = infoPayload is null ? 0 : 8 + infoPayload.Length;
        long riffSize = 4 + (8 + fmtSize) + infoChunkBytes + (8 + dataBytes) + (dataBytes & 1);
        if (dataBytes > uint.MaxValue || riffSize > uint.MaxValue)
        {
            throw new AudioSplitException("The output audio is too large for a RIFF/WAVE file (4 GiB limit).");
        }

        byte[] header = new byte[12 + 8 + fmtSize + infoChunkBytes + 8];
        int pos = 0;

        WriteAscii(header, ref pos, "RIFF");
        WriteU32LE(header, ref pos, (uint)riffSize);
        WriteAscii(header, ref pos, "WAVE");

        WriteAscii(header, ref pos, "fmt ");
        WriteU32LE(header, ref pos, (uint)fmtSize);
        WriteU16LE(header, ref pos, format.IsFloat ? (ushort)3 : (ushort)1);
        WriteU16LE(header, ref pos, (ushort)format.Channels);
        WriteU32LE(header, ref pos, (uint)format.SampleRate);
        WriteU32LE(header, ref pos, unchecked((uint)((long)format.SampleRate * format.BlockAlign)));
        WriteU16LE(header, ref pos, (ushort)format.BlockAlign);
        WriteU16LE(header, ref pos, (ushort)format.BitsPerSample);
        if (fmtSize == WavFloatFmtSize)
        {
            WriteU16LE(header, ref pos, 0);
        }

        if (infoPayload is not null)
        {
            WriteAscii(header, ref pos, "LIST");
            WriteU32LE(header, ref pos, (uint)infoPayload.Length);
            infoPayload.CopyTo(header, pos);
            pos += infoPayload.Length;
        }

        WriteAscii(header, ref pos, "data");
        WriteU32LE(header, ref pos, (uint)dataBytes);

        return header;
    }

    private static byte[] BuildAiffHeader(PcmFormat format, long dataBytes, long sampleFrames, bool isAifc, TrackMetadata? metadata)
    {
        int commSize = isAifc ? AifcCommSize : AiffCommSize;
        int fverBytes = isAifc ? 8 + 4 : 0;
        long ssndSize = 8 + dataBytes;
        byte[]? id3 = metadata is null ? null : Id3v2Tag.Build(metadata);
        int id3ChunkBytes = id3 is null ? 0 : 8 + id3.Length + (id3.Length & 1);
        long formSize = 4 + fverBytes + (8 + commSize) + id3ChunkBytes + (8 + ssndSize) + (dataBytes & 1);

        if (dataBytes > uint.MaxValue || ssndSize > uint.MaxValue || sampleFrames < 0 || sampleFrames > uint.MaxValue || formSize > uint.MaxValue)
        {
            throw new AudioSplitException("The output audio is too large for an AIFF file (4 GiB limit).");
        }

        byte[] header = new byte[12 + fverBytes + 8 + commSize + id3ChunkBytes + 8 + 8];
        int pos = 0;

        WriteAscii(header, ref pos, "FORM");
        WriteU32BE(header, ref pos, (uint)formSize);
        WriteAscii(header, ref pos, isAifc ? "AIFC" : "AIFF");

        if (isAifc)
        {
            WriteAscii(header, ref pos, "FVER");
            WriteU32BE(header, ref pos, 4);
            WriteU32BE(header, ref pos, 0xA2805140);
        }

        WriteAscii(header, ref pos, "COMM");
        WriteU32BE(header, ref pos, (uint)commSize);
        WriteI16BE(header, ref pos, (short)format.Channels);
        WriteU32BE(header, ref pos, (uint)sampleFrames);
        WriteI16BE(header, ref pos, (short)format.BitsPerSample);
        WriteExtended80(header, ref pos, format.SampleRate);
        if (isAifc)
        {
            WriteAscii(header, ref pos, "sowt");
            // Pascal string compression name: length byte + "sowt" + pad to even.
            header[pos++] = 4;
            WriteAscii(header, ref pos, "sowt");
            header[pos++] = 0;
        }

        if (id3 is not null)
        {
            WriteAscii(header, ref pos, "ID3 ");
            WriteU32BE(header, ref pos, (uint)id3.Length);
            id3.CopyTo(header, pos);
            pos += id3.Length;
            if ((id3.Length & 1) != 0)
            {
                header[pos++] = 0;
            }
        }

        WriteAscii(header, ref pos, "SSND");
        WriteU32BE(header, ref pos, (uint)ssndSize);
        WriteU32BE(header, ref pos, 0);
        WriteU32BE(header, ref pos, 0);

        return header;
    }

    private static void WriteExtended80(byte[] buffer, ref int pos, int sampleRate)
    {
        if (sampleRate <= 0)
        {
            throw new AudioSplitException($"Invalid sample rate {sampleRate}.");
        }

        ulong value = (ulong)sampleRate;
        int mostSignificantBit = 63 - BitOperations.LeadingZeroCount(value);
        int exponent = 16383 + mostSignificantBit;
        ulong mantissa = value << (63 - mostSignificantBit);

        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(pos, 2), (ushort)exponent);
        BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(pos + 2, 8), mantissa);
        pos += 10;
    }

    private static void WriteAscii(byte[] buffer, ref int pos, string text)
    {
        int written = Encoding.ASCII.GetBytes(text, buffer.AsSpan(pos));
        pos += written;
    }

    private static void WriteU16LE(byte[] buffer, ref int pos, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(pos, 2), value);
        pos += 2;
    }

    private static void WriteU32LE(byte[] buffer, ref int pos, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(pos, 4), value);
        pos += 4;
    }

    private static void WriteI16BE(byte[] buffer, ref int pos, short value)
    {
        BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(pos, 2), value);
        pos += 2;
    }

    private static void WriteU32BE(byte[] buffer, ref int pos, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(pos, 4), value);
        pos += 4;
    }
}
