using System.Buffers;

namespace CueSplit.Core.Audio.Pcm;

/// <summary>
/// Compares PCM payload byte ranges across files in chunks, without loading the payloads into memory.
/// </summary>
internal static class PcmPayloadComparer
{
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// Verifies that the byte ranges <c>[firstOffset, firstOffset + firstLength)</c> of
    /// <paramref name="firstPath"/> and <c>[secondOffset, secondOffset + secondLength)</c> of
    /// <paramref name="secondPath"/> contain identical bytes. Throws <see cref="AudioSplitException"/>
    /// with <paramref name="mismatchMessage"/> when the ranges differ.
    /// </summary>
    public static void VerifyMatch(
        string firstPath,
        long firstOffset,
        long firstLength,
        string secondPath,
        long secondOffset,
        long secondLength,
        string mismatchMessage,
        CancellationToken cancellationToken = default)
    {
        if (firstLength != secondLength)
        {
            throw new AudioSplitException(mismatchMessage);
        }

        using FileStream first = new(
            firstPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan);
        using FileStream second = new(
            secondPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.SequentialScan);

        first.Position = firstOffset;
        second.Position = secondOffset;

        byte[] firstBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        byte[] secondBuffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long remaining = firstLength;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int toRead = (int)Math.Min(BufferSize, remaining);
                first.ReadExactly(firstBuffer, 0, toRead);
                second.ReadExactly(secondBuffer, 0, toRead);
                if (!firstBuffer.AsSpan(0, toRead).SequenceEqual(secondBuffer.AsSpan(0, toRead)))
                {
                    throw new AudioSplitException(mismatchMessage);
                }

                remaining -= toRead;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(firstBuffer);
            ArrayPool<byte>.Shared.Return(secondBuffer);
        }
    }
}
