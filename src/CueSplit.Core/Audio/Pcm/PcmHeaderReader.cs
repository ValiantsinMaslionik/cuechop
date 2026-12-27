using System.Buffers.Binary;
using System.Text;

namespace CueSplit.Core.Audio.Pcm;

/// <summary>Reads and validates WAV/AIFF headers without loading the audio payload into memory.</summary>
internal static class PcmHeaderReader
{
    private const uint MaxTagChunkSize = 16 * 1024 * 1024;

    private static ReadOnlySpan<byte> PcmSubFormatGuid =>
    [
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    private static ReadOnlySpan<byte> IeeeFloatSubFormatGuid =>
    [
        0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71,
    ];

    /// <summary>Parses the header of <paramref name="path"/> or throws <see cref="AudioSplitException"/>.</summary>
    public static PcmFormat Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new AudioSplitException("No audio file path was provided.");
        }

        if (!File.Exists(path))
        {
            throw new AudioSplitException($"Audio file not found: {path}");
        }

        try
        {
            using FileStream stream = OpenRead(path);
            if (TryParse(stream, out PcmFormat? format, out string? error))
            {
                return format!;
            }

            throw new AudioSplitException($"'{path}' is not a supported PCM audio file: {error}");
        }
        catch (AudioSplitException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AudioSplitException($"Failed to read audio file '{path}': {ex.Message}", ex);
        }
    }

    /// <summary>Never throws; returns <see langword="false"/> for missing, malformed, or unsupported files.</summary>
    public static bool TryRead(string path, out PcmFormat? format)
    {
        format = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return false;
            }

            using FileStream stream = OpenRead(path);
            if (!TryParse(stream, out PcmFormat? parsed, out _))
            {
                return false;
            }

            format = parsed;
            return true;
        }
        catch
        {
            format = null;
            return false;
        }
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.SequentialScan);

    private static bool TryParse(Stream stream, out PcmFormat? format, out string? error)
    {
        format = null;
        error = null;

        try
        {
            long length = stream.Length;
            if (length < 12)
            {
                error = "file is too small to contain a WAV or AIFF header.";
                return false;
            }

            Span<byte> header = stackalloc byte[12];
            ReadAt(stream, 0, header);
            string container = Encoding.ASCII.GetString(header[..4]);
            string form = Encoding.ASCII.GetString(header[8..12]);

            if (container == "RF64" && form == "WAVE")
            {
                error = "RF64 files are not supported by the built-in PCM splitter.";
                return false;
            }

            if (container == "RIFF" && form == "WAVE")
            {
                return TryParseWav(stream, length, out format, out error);
            }

            if (container == "FORM" && (form == "AIFF" || form == "AIFC"))
            {
                return TryParseAiff(stream, length, form == "AIFC", out format, out error);
            }

            error = "file is not a RIFF/WAVE or FORM/AIFF audio file.";
            return false;
        }
        catch (EndOfStreamException)
        {
            error = "header is truncated.";
            return false;
        }
        catch (IOException ex)
        {
            error = $"I/O error while reading header: {ex.Message}";
            return false;
        }
    }

    private static bool TryParseWav(Stream stream, long length, out PcmFormat? format, out string? error)
    {
        format = null;
        error = null;

        Span<byte> chunk = stackalloc byte[8];
        Span<byte> fmt = stackalloc byte[40];

        long pos = 12;
        bool hasFmt = false;
        string codec = string.Empty;
        int channels = 0;
        int sampleRate = 0;
        int bitsPerSample = 0;
        int blockAlign = 0;
        bool isFloat = false;
        PcmFormat? parsed = null;
        Dictionary<string, string> infoTags = AudioTags.CreateDictionary();
        Dictionary<string, string> id3Tags = AudioTags.CreateDictionary();

        while (pos + 8 <= length)
        {
            ReadAt(stream, pos, chunk);
            string chunkId = Encoding.ASCII.GetString(chunk[..4]);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long dataStart = pos + 8;

            if (chunkSize > (ulong)(length - dataStart))
            {
                if (parsed is not null)
                {
                    // Ignore trailing garbage once a complete data chunk has been found.
                    break;
                }

                return Fail(out format, out error, $"WAV chunk '{chunkId}' is truncated.");
            }

            if (chunkId == "data" && parsed is null)
            {
                if (!hasFmt)
                {
                    return Fail(out format, out error, "WAV file has a data chunk before its fmt chunk or no fmt chunk at all.");
                }

                parsed = new PcmFormat
                {
                    Container = PcmContainer.Wav,
                    Codec = codec,
                    SampleRate = sampleRate,
                    Channels = channels,
                    BitsPerSample = bitsPerSample,
                    BlockAlign = blockAlign,
                    IsFloat = isFloat,
                    DataOffset = dataStart,
                    DataLength = chunkSize,
                };
            }
            else if (chunkId == "fmt " && !hasFmt)
            {
                if (chunkSize < 16)
                {
                    return Fail(out format, out error, "WAV fmt chunk is too small.");
                }

                int toRead = (int)Math.Min(chunkSize, 40);
                ReadAt(stream, dataStart, fmt[..toRead]);

                if (!TryParseWavFmt(fmt[..toRead], chunkSize, out codec, out channels, out sampleRate, out bitsPerSample, out blockAlign, out isFloat, out error))
                {
                    format = null;
                    return false;
                }

                hasFmt = true;
            }
            else if (chunkId == "LIST" && chunkSize > 0 && chunkSize <= MaxTagChunkSize)
            {
                byte[] payload = new byte[chunkSize];
                ReadAt(stream, dataStart, payload);
                RiffInfo.ParseList(payload, infoTags);
            }
            else if (chunkId.Equals("id3 ", StringComparison.OrdinalIgnoreCase) && chunkSize > 0 && chunkSize <= MaxTagChunkSize)
            {
                byte[] payload = new byte[chunkSize];
                ReadAt(stream, dataStart, payload);
                Id3v2Tag.Parse(payload, id3Tags);
            }

            pos = dataStart + chunkSize + (chunkSize & 1);
        }

        if (parsed is null)
        {
            return Fail(out format, out error, hasFmt ? "WAV file has no data chunk." : "WAV file has no fmt chunk.");
        }

        foreach ((string key, string value) in infoTags)
        {
            id3Tags.TryAdd(key, value);
        }

        parsed.Tags = id3Tags;
        format = parsed;
        return true;
    }

    private static bool TryParseWavFmt(
        ReadOnlySpan<byte> fmt,
        uint chunkSize,
        out string codec,
        out int channels,
        out int sampleRate,
        out int bitsPerSample,
        out int blockAlign,
        out bool isFloat,
        out string? error)
    {
        codec = string.Empty;
        channels = 0;
        sampleRate = 0;
        bitsPerSample = 0;
        blockAlign = 0;
        isFloat = false;
        error = null;

        ushort formatTag = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
        channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
        sampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmt[4..]);
        blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmt[12..]);
        bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);

        if (formatTag == 0xFFFE)
        {
            if (chunkSize < 40)
            {
                error = "WAVE_FORMAT_EXTENSIBLE fmt chunk is incomplete.";
                return false;
            }

            ushort cbSize = BinaryPrimitives.ReadUInt16LittleEndian(fmt[16..]);
            if (cbSize < 22)
            {
                error = "WAVE_FORMAT_EXTENSIBLE fmt chunk has an invalid extension size.";
                return false;
            }

            ReadOnlySpan<byte> subFormat = fmt[24..40];
            if (subFormat.SequenceEqual(PcmSubFormatGuid))
            {
                formatTag = 1;
            }
            else if (subFormat.SequenceEqual(IeeeFloatSubFormatGuid))
            {
                formatTag = 3;
            }
            else
            {
                error = "unsupported WAVE_FORMAT_EXTENSIBLE sub-format.";
                return false;
            }
        }

        if (channels <= 0)
        {
            error = "WAV file declares an invalid channel count.";
            return false;
        }

        if (sampleRate <= 0)
        {
            error = "WAV file declares an invalid sample rate.";
            return false;
        }

        if (formatTag == 1)
        {
            isFloat = false;
            codec = bitsPerSample switch
            {
                8 => "pcm_u8",
                16 => "pcm_s16le",
                24 => "pcm_s24le",
                32 => "pcm_s32le",
                _ => string.Empty,
            };

            if (codec.Length == 0)
            {
                error = $"unsupported PCM bit depth {bitsPerSample} (supported: 8, 16, 24, 32).";
                return false;
            }
        }
        else if (formatTag == 3)
        {
            isFloat = true;
            codec = bitsPerSample switch
            {
                32 => "pcm_f32le",
                64 => "pcm_f64le",
                _ => string.Empty,
            };

            if (codec.Length == 0)
            {
                error = $"unsupported IEEE float bit depth {bitsPerSample} (supported: 32, 64).";
                return false;
            }
        }
        else
        {
            error = $"unsupported WAV format tag 0x{formatTag:X4}; compressed or non-PCM WAV is handled by ffmpeg.";
            return false;
        }

        long expectedBlockAlign = (long)channels * (bitsPerSample / 8);
        if (expectedBlockAlign > ushort.MaxValue || blockAlign != expectedBlockAlign)
        {
            error = "WAV block alignment does not match the channel count and bit depth.";
            return false;
        }

        return true;
    }

    private static bool TryParseAiff(Stream stream, long length, bool isAifc, out PcmFormat? format, out string? error)
    {
        format = null;
        error = null;

        Span<byte> chunk = stackalloc byte[8];
        Span<byte> comm = stackalloc byte[22];
        Span<byte> ssnd = stackalloc byte[8];

        long pos = 12;
        bool hasComm = false;
        bool hasSsnd = false;
        int channels = 0;
        int bitsPerSample = 0;
        int sampleRate = 0;
        bool compressionSowt = false;
        long ssndOffset = 0;
        long ssndLength = 0;
        Dictionary<string, string> plainTags = AudioTags.CreateDictionary();
        Dictionary<string, string> id3Tags = AudioTags.CreateDictionary();

        while (pos + 8 <= length)
        {
            ReadAt(stream, pos, chunk);
            string chunkId = Encoding.ASCII.GetString(chunk[..4]);
            uint chunkSize = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
            long dataStart = pos + 8;

            if (chunkSize > (ulong)(length - dataStart))
            {
                if (hasSsnd)
                {
                    // Tolerate trailing garbage once the audio chunks have been found.
                    break;
                }

                return Fail(out format, out error, $"AIFF chunk '{chunkId}' is truncated.");
            }

            if (chunkId == "COMM" && !hasComm)
            {
                if (chunkSize < 18)
                {
                    return Fail(out format, out error, "AIFF COMM chunk is too small.");
                }

                int toRead = (int)Math.Min(chunkSize, 22);
                ReadAt(stream, dataStart, comm[..toRead]);

                short channelCount = BinaryPrimitives.ReadInt16BigEndian(comm);
                short sampleSize = BinaryPrimitives.ReadInt16BigEndian(comm[6..]);
                int rate = ReadExtended80(comm[8..18]);

                if (channelCount <= 0)
                {
                    return Fail(out format, out error, "AIFF file declares an invalid channel count.");
                }

                if (rate <= 0)
                {
                    return Fail(out format, out error, "AIFF file declares an invalid sample rate.");
                }

                if (sampleSize is not (8 or 16 or 24 or 32))
                {
                    return Fail(out format, out error, $"unsupported AIFF sample size {sampleSize} (supported: 8, 16, 24, 32).");
                }

                if (isAifc)
                {
                    if (chunkSize < 22)
                    {
                        return Fail(out format, out error, "AIFC COMM chunk is missing its compression type.");
                    }

                    string compression = Encoding.ASCII.GetString(comm[18..22]);
                    if (compression == "NONE")
                    {
                        compressionSowt = false;
                    }
                    else if (compression == "sowt")
                    {
                        compressionSowt = true;
                    }
                    else
                    {
                        return Fail(out format, out error, $"unsupported AIFC compression type '{compression}'; compressed AIFC is handled by ffmpeg.");
                    }
                }

                channels = channelCount;
                bitsPerSample = sampleSize;
                sampleRate = rate;
                hasComm = true;
            }
            else if (chunkId == "SSND" && !hasSsnd)
            {
                if (chunkSize < 8)
                {
                    return Fail(out format, out error, "AIFF SSND chunk is too small.");
                }

                ReadAt(stream, dataStart, ssnd);
                uint offset = BinaryPrimitives.ReadUInt32BigEndian(ssnd);

                if (offset > chunkSize - 8)
                {
                    return Fail(out format, out error, "AIFF SSND data offset is out of range.");
                }

                ssndOffset = dataStart + 8 + offset;
                ssndLength = (long)chunkSize - 8 - offset;
                hasSsnd = true;
            }
            else if (chunkId is "NAME" or "AUTH" or "ANNO")
            {
                string? text = ReadChunkText(stream, dataStart, chunkSize);
                if (text is not null)
                {
                    AudioTags.AddIfMissing(
                        plainTags,
                        chunkId == "NAME" ? AudioTags.Title : chunkId == "AUTH" ? AudioTags.Artist : AudioTags.Comment,
                        text);
                }
            }
            else if (chunkId.Equals("ID3 ", StringComparison.OrdinalIgnoreCase) && chunkSize > 0 && chunkSize <= MaxTagChunkSize)
            {
                byte[] payload = new byte[chunkSize];
                ReadAt(stream, dataStart, payload);
                Id3v2Tag.Parse(payload, id3Tags);
            }

            pos = dataStart + chunkSize + (chunkSize & 1);
        }

        if (!hasComm)
        {
            return Fail(out format, out error, "AIFF file has no COMM chunk.");
        }

        if (!hasSsnd)
        {
            return Fail(out format, out error, "AIFF file has no SSND chunk.");
        }

        int bytesPerSample = bitsPerSample / 8;
        long blockAlignLong = (long)channels * bytesPerSample;
        if (blockAlignLong > int.MaxValue)
        {
            return Fail(out format, out error, "AIFF block alignment is too large.");
        }

        bool littleEndian = isAifc && compressionSowt;
        string codec = bitsPerSample switch
        {
            8 => "pcm_s8",
            16 => littleEndian ? "pcm_s16le" : "pcm_s16be",
            24 => littleEndian ? "pcm_s24le" : "pcm_s24be",
            _ => littleEndian ? "pcm_s32le" : "pcm_s32be",
        };

        foreach ((string key, string value) in plainTags)
        {
            id3Tags.TryAdd(key, value);
        }

        format = new PcmFormat
        {
            Container = littleEndian ? PcmContainer.Aifc : PcmContainer.Aiff,
            Codec = codec,
            SampleRate = sampleRate,
            Channels = channels,
            BitsPerSample = bitsPerSample,
            BlockAlign = (int)blockAlignLong,
            IsFloat = false,
            DataOffset = ssndOffset,
            DataLength = ssndLength,
            Tags = id3Tags,
        };
        return true;
    }

    private static string? ReadChunkText(Stream stream, long dataStart, uint chunkSize)
    {
        if (chunkSize == 0 || chunkSize > MaxTagChunkSize)
        {
            return null;
        }

        byte[] bytes = new byte[chunkSize];
        ReadAt(stream, dataStart, bytes);
        int end = bytes.Length;
        while (end > 0 && bytes[end - 1] == 0)
        {
            end--;
        }

        return AudioTags.Clean(AudioTags.DecodeText(bytes.AsSpan(0, end)));
    }

    private static int ReadExtended80(ReadOnlySpan<byte> bytes)
    {
        int sign = (bytes[0] & 0x80) != 0 ? -1 : 1;
        int exponent = ((bytes[0] & 0x7F) << 8) | bytes[1];
        ulong mantissa = BinaryPrimitives.ReadUInt64BigEndian(bytes[2..]);

        if (exponent == 0x7FFF || (exponent == 0 && mantissa == 0))
        {
            return -1;
        }

        double value = sign * (double)mantissa * Math.Pow(2.0, exponent - 16383 - 63);
        if (!double.IsFinite(value) || value < 1.0 || value > int.MaxValue)
        {
            return -1;
        }

        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private static bool Fail(out PcmFormat? format, out string? error, string message)
    {
        format = null;
        error = message;
        return false;
    }

    private static void ReadAt(Stream stream, long offset, Span<byte> buffer)
    {
        stream.Position = offset;
        stream.ReadExactly(buffer);
    }
}
