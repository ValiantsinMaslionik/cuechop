using System.Globalization;

namespace CueSplit.Core;

/// <summary>
/// A position in the cue-sheet <c>mm:ss:ff</c> format. One second is split into
/// 75 CD frames, so the smallest unit is 1/75 s (588 samples at 44.1 kHz).
/// </summary>
public readonly record struct CueTime : IComparable<CueTime>
{
    public const int FramesPerSecond = 75;

    public CueTime(int minutes, int seconds, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minutes);
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(seconds, 60);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frames, FramesPerSecond);

        Minutes = minutes;
        Seconds = seconds;
        Frames = frames;
    }

    public int Minutes { get; }

    public int Seconds { get; }

    public int Frames { get; }

    /// <summary>Position expressed in CD frames (1/75 s).</summary>
    public long TotalFrames => (Minutes * 60L + Seconds) * FramesPerSecond + Frames;

    public TimeSpan ToTimeSpan() => TimeSpan.FromSeconds(TotalFrames / (double)FramesPerSecond);

    public static CueTime FromTotalFrames(long totalFrames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalFrames);

        long minutes = totalFrames / (60 * FramesPerSecond);
        int remainder = (int)(totalFrames % (60 * FramesPerSecond));

        return new CueTime((int)minutes, remainder / FramesPerSecond, remainder % FramesPerSecond);
    }

    public static bool TryParse(string? text, out CueTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string[] parts = text.Trim().Split(':');
        if (parts.Length != 3)
        {
            return false;
        }

        if (!TryParsePart(parts[0], out int minutes)
            || !TryParsePart(parts[1], out int seconds)
            || !TryParsePart(parts[2], out int frames))
        {
            return false;
        }

        if (seconds > 59 || frames >= FramesPerSecond)
        {
            return false;
        }

        result = new CueTime(minutes, seconds, frames);
        return true;
    }

    public static CueTime Parse(string text) =>
        TryParse(text, out CueTime result)
            ? result
            : throw new FormatException($"'{text}' is not a valid cue time (expected mm:ss:ff with seconds 0-59 and frames 0-74).");

    public int CompareTo(CueTime other) => TotalFrames.CompareTo(other.TotalFrames);

    public static bool operator <(CueTime left, CueTime right) => left.TotalFrames < right.TotalFrames;

    public static bool operator >(CueTime left, CueTime right) => left.TotalFrames > right.TotalFrames;

    public static bool operator <=(CueTime left, CueTime right) => left.TotalFrames <= right.TotalFrames;

    public static bool operator >=(CueTime left, CueTime right) => left.TotalFrames >= right.TotalFrames;

    /// <summary>Formats the time as <c>mm:ss:ff</c> (minutes are not wrapped at 60).</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Minutes:00}:{Seconds:00}:{Frames:00}");

    private static bool TryParsePart(string part, out int value)
    {
        value = 0;
        if (part.Length == 0)
        {
            return false;
        }

        foreach (char c in part)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
