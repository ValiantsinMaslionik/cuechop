using System.Buffers.Binary;

namespace CueSplit.Core.Audio;

/// <summary>
/// Reads the compression level from a Monkey's Audio file header. ffprobe does not expose it as a
/// separate field (it only appears inside the 6-byte APE extradata), so the fixed header offset is read directly.
/// </summary>
internal static class ApeHeader
{
    private const int DefaultCompressionLevel = 2000;
    private const int DescriptorCompressionOffset = 52;
    private const int LegacyCompressionOffset = 6;

    /// <summary>
    /// Returns the APE compression type (1000 fast, 2000 normal, 3000 high, 4000 extra high, 5000 insane),
    /// or 2000 when the file is not a readable APE file or reports an unknown level.
    /// </summary>
    public static int ReadCompressionLevel(string filePath)
    {
        try
        {
            byte[] header = new byte[DescriptorCompressionOffset + 2];
            int read;
            using (FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            }

            if (read < LegacyCompressionOffset
                || header[0] != 'M' || header[1] != 'A' || header[2] != 'C' || header[3] != ' ')
            {
                return DefaultCompressionLevel;
            }

            int version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4));
            int offset = version >= 3980 ? DescriptorCompressionOffset : LegacyCompressionOffset;
            if (read < offset + 2)
            {
                return DefaultCompressionLevel;
            }

            int level = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(offset));
            return level is 1000 or 2000 or 3000 or 4000 or 5000 ? level : DefaultCompressionLevel;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DefaultCompressionLevel;
        }
    }
}
