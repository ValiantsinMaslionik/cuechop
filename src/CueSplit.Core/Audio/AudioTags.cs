using System.Globalization;
using System.Text;

namespace CueSplit.Core.Audio;

/// <summary>
/// Canonical tag names used on <see cref="AudioSourceInfo.Tags"/> plus helpers to normalize tag
/// keys from WAV INFO chunks, ID3 frames, and ffprobe output.
/// </summary>
internal static class AudioTags
{
    public const string Title = "title";
    public const string Artist = "artist";
    public const string Album = "album";
    public const string AlbumArtist = "album_artist";
    public const string Genre = "genre";
    public const string Date = "date";
    public const string Track = "track";
    public const string Comment = "comment";

    public static Dictionary<string, string> CreateDictionary() => new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Maps a raw tag name (from a container or ffprobe) to a canonical tag key, or <see langword="null"/>.</summary>
    public static string? NormalizeKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return null;
        }

        Span<char> compact = stackalloc char[rawKey.Length];
        int length = 0;
        foreach (char c in rawKey)
        {
            if (char.IsWhiteSpace(c) || c is '_' or '-')
            {
                continue;
            }

            compact[length++] = char.ToLowerInvariant(c);
        }

        return new string(compact[..length]) switch
        {
            "title" => Title,
            "artist" or "author" or "performer" => Artist,
            "album" => Album,
            "albumartist" => AlbumArtist,
            "genre" => Genre,
            "date" or "year" => Date,
            "track" or "tracknumber" => Track,
            "comment" or "description" => Comment,
            _ => null,
        };
    }

    /// <summary>Normalizes <paramref name="rawKey"/> and adds the trimmed value when the tag is not present yet.</summary>
    public static void AddIfMissing(Dictionary<string, string> tags, string? rawKey, string? value)
    {
        string? key = NormalizeKey(rawKey);
        if (key is null)
        {
            return;
        }

        string? cleaned = Clean(value);
        if (cleaned is not null)
        {
            tags.TryAdd(key, cleaned);
        }
    }

    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string cleaned = value.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>Decodes tag text as UTF-8, falling back to Latin-1 for legacy non-UTF-8 values.</summary>
    public static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    public static string? FormatTrackNumber(TrackMetadata metadata)
    {
        if (metadata.TrackNumber <= 0)
        {
            return null;
        }

        return metadata.TrackTotal > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{metadata.TrackNumber:00}/{metadata.TrackTotal:00}")
            : metadata.TrackNumber.ToString("00", CultureInfo.InvariantCulture);
    }
}
