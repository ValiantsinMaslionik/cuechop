using System.Globalization;

namespace CueSplit.Core.Audio;

/// <summary>
/// Extracts the APE compression level from the 6-byte stream extradata reported by ffprobe
/// (file version, compression type, format flags). ffprobe prints extradata as a hex dump when
/// <c>-show_data</c> is requested, so this parses ffprobe's output instead of reading the file directly.
/// </summary>
internal static class ApeExtradata
{
    public static bool TryParseCompressionLevel(string? extradata, out int compressionLevel)
    {
        compressionLevel = 0;
        if (!TryParseHexDump(extradata, out byte[] bytes) || bytes.Length < 4)
        {
            return false;
        }

        int level = bytes[2] | (bytes[3] << 8);
        if (level is not (1000 or 2000 or 3000 or 4000 or 5000))
        {
            return false;
        }

        compressionLevel = level;
        return true;
    }

    private static bool TryParseHexDump(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parsed = new List<byte>();
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            int colon = line.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            string rest = line[(colon + 1)..];
            int asciiColumn = rest.IndexOf("  ", StringComparison.Ordinal);
            string hex = (asciiColumn >= 0 ? rest[..asciiColumn] : rest).Replace(" ", string.Empty, StringComparison.Ordinal);
            if (hex.Length == 0)
            {
                continue;
            }

            if ((hex.Length & 1) != 0)
            {
                return false;
            }

            for (int i = 0; i < hex.Length; i += 2)
            {
                if (!byte.TryParse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte value))
                {
                    return false;
                }

                parsed.Add(value);
            }
        }

        if (parsed.Count == 0)
        {
            return false;
        }

        bytes = [.. parsed];
        return true;
    }
}
