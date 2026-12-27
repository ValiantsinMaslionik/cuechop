using System.Text;

namespace CueSplit.Core;

/// <summary>
/// Ordered, de-duplicated list of recently opened cue sheet paths, persisted as one path per line.
/// Entries whose files no longer exist are dropped on load and on <see cref="Add"/>.
/// </summary>
public sealed class RecentFiles
{
    /// <summary>Default number of recent paths kept.</summary>
    public const int DefaultMaxCount = 8;

    private readonly List<string> _items = [];
    private readonly int _maxCount;

    public RecentFiles(int maxCount = DefaultMaxCount)
    {
        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), maxCount, "Maximum count must be at least 1.");
        }

        _maxCount = maxCount;
    }

    /// <summary>Recent cue sheet paths, most recent first.</summary>
    public IReadOnlyList<string> Items => _items;

    /// <summary>
    /// Loads recent paths from <paramref name="storePath"/>. A missing or unreadable store yields an
    /// empty list; blank lines, nonexistent files, and repeated entries are skipped.
    /// </summary>
    public static RecentFiles Load(string storePath, int maxCount = DefaultMaxCount)
    {
        ArgumentNullException.ThrowIfNull(storePath);
        RecentFiles recent = new(maxCount);

        try
        {
            if (File.Exists(storePath))
            {
                foreach (string line in File.ReadLines(storePath, Encoding.UTF8))
                {
                    if (recent._items.Count >= recent._maxCount)
                    {
                        break;
                    }

                    if (TryNormalizeExisting(line, out string normalized)
                        && !recent._items.Any(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)))
                    {
                        recent._items.Add(normalized);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Recent files are a convenience; a broken store must not stop the app from starting.
            recent._items.Clear();
        }

        return recent;
    }

    /// <summary>
    /// Moves <paramref name="path"/> to the front of the list (or inserts it) and trims the list to
    /// the configured maximum. Blank, invalid, or nonexistent paths are ignored.
    /// </summary>
    public bool Add(string? path)
    {
        if (!TryNormalizeExisting(path, out string normalized))
        {
            return false;
        }

        int existingIndex = _items.FindIndex(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase));
        string entry = existingIndex >= 0 ? _items[existingIndex] : normalized;
        if (existingIndex >= 0)
        {
            _items.RemoveAt(existingIndex);
        }

        _items.Insert(0, entry);
        if (_items.Count > _maxCount)
        {
            _items.RemoveRange(_maxCount, _items.Count - _maxCount);
        }

        return true;
    }

    /// <summary>Removes <paramref name="path"/> from the list (case-insensitively). Returns whether an entry was removed.</summary>
    public bool Remove(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !TryNormalize(path, out string normalized))
        {
            return false;
        }

        return _items.RemoveAll(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>Removes every entry.</summary>
    public void Clear() => _items.Clear();

    /// <summary>Writes the list to <paramref name="storePath"/>, creating its directory if needed.</summary>
    public void Save(string storePath)
    {
        ArgumentNullException.ThrowIfNull(storePath);
        string fullPath = Path.GetFullPath(storePath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = fullPath + ".tmp";
        File.WriteAllLines(tempPath, _items, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, fullPath, overwrite: true);
    }

    private static bool TryNormalizeExisting(string? path, out string normalized)
    {
        if (!TryNormalize(path, out normalized) || !File.Exists(normalized))
        {
            normalized = string.Empty;
            return false;
        }

        return true;
    }

    private static bool TryNormalize(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            normalized = Path.GetFullPath(path.Trim());
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
