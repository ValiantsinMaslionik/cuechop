using System.Globalization;
using System.Text;

namespace CueSplit.Core;

/// <summary>Formats and sanitizes output track names.</summary>
public static class TrackFileNameBuilder
{
    /// <summary>Default template: <c>{track:00} - {title}</c>.</summary>
    public const string DefaultTemplate = "{track:00} - {title}";

    private const int MaxLength = 150;

    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    /// <summary>
    /// Expands a name template (without extension) for one track. Supported tokens:
    /// <c>{track}</c>, <c>{track:00}</c> (zero-padded to the given number of digits),
    /// <c>{title}</c>, <c>{performer}</c>, <c>{album}</c>.
    /// The result is sanitized so it is a valid file name on Windows.
    /// </summary>
    public static string FormatBaseName(
        string template,
        int trackNumber,
        string? title,
        string? performer,
        string? album)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            template = DefaultTemplate;
        }

        string resolvedTitle = string.IsNullOrWhiteSpace(title) ? TrackFallback(trackNumber) : title.Trim();
        string resolvedPerformer = performer?.Trim() ?? string.Empty;
        string resolvedAlbum = album?.Trim() ?? string.Empty;

        var builder = new StringBuilder(template.Length + 32);
        int position = 0;
        while (position < template.Length)
        {
            char current = template[position];
            if (current != '{')
            {
                builder.Append(current);
                position++;
                continue;
            }

            int close = template.IndexOf('}', position + 1);
            if (close < 0)
            {
                builder.Append(template, position, template.Length - position);
                break;
            }

            string token = template.Substring(position + 1, close - position - 1);
            if (TryExpandToken(token, trackNumber, resolvedTitle, resolvedPerformer, resolvedAlbum, out string? expansion))
            {
                builder.Append(expansion);
            }
            else
            {
                builder.Append(template, position, close - position + 1);
            }

            position = close + 1;
        }

        string result = Sanitize(builder.ToString());
        return result.Length == 0 ? TrackFallback(trackNumber) : result;
    }

    /// <summary>Replaces characters that are invalid in Windows file names and trims trailing dots/spaces.</summary>
    public static string Sanitize(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        if (fileName.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(fileName.Length);
        foreach (char c in fileName)
        {
            if (c < '\u0020' || Array.IndexOf(InvalidChars, c) >= 0)
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(c);
            }
        }

        string result = builder.ToString().Trim().TrimEnd('.', ' ');

        int dotIndex = result.IndexOf('.');
        string stem = dotIndex >= 0 ? result[..dotIndex] : result;
        if (IsReservedName(stem))
        {
            result = "_" + result;
        }

        if (result.Length > MaxLength)
        {
            int cut = MaxLength;
            if (char.IsHighSurrogate(result[cut - 1]))
            {
                cut--;
            }

            result = result[..cut];
        }

        return result.TrimEnd('.', ' ');
    }

    private static string TrackFallback(int trackNumber) =>
        "Track " + trackNumber.ToString("00", CultureInfo.InvariantCulture);

    private static bool TryExpandToken(
        string token,
        int trackNumber,
        string title,
        string performer,
        string album,
        out string expansion)
    {
        if (token.Equals("track", StringComparison.OrdinalIgnoreCase))
        {
            expansion = trackNumber.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (token.StartsWith("track:", StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> width = token.AsSpan("track:".Length);
            if (width.Length > 0 && IsAllZeros(width))
            {
                string sign = trackNumber < 0 ? "-" : string.Empty;
                string digits = Math.Abs((long)trackNumber).ToString(CultureInfo.InvariantCulture);
                if (digits.Length < width.Length)
                {
                    digits = digits.PadLeft(width.Length, '0');
                }

                expansion = sign + digits;
                return true;
            }

            expansion = string.Empty;
            return false;
        }

        if (token.Equals("title", StringComparison.OrdinalIgnoreCase))
        {
            expansion = title;
            return true;
        }

        if (token.Equals("performer", StringComparison.OrdinalIgnoreCase))
        {
            expansion = performer;
            return true;
        }

        if (token.Equals("album", StringComparison.OrdinalIgnoreCase))
        {
            expansion = album;
            return true;
        }

        expansion = string.Empty;
        return false;
    }

    private static bool IsAllZeros(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (c != '0')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsReservedName(string stem)
    {
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (stem.Length == 4
            && stem[3] is >= '1' and <= '9'
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }
}
