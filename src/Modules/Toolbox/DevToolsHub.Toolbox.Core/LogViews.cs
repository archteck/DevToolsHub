using System.Globalization;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public enum LogSort
{
    Time,
    Level,
    Source,
}

/// <summary>The events of a log in order, by time, level or source.</summary>
public static class LogOrder
{
    private static readonly long s_halfDay = TimeSpan.FromHours(12).Ticks;

    /// <summary>
    /// When each event was, as local ticks. An event without a time goes with the one before it, and in a log that has
    /// only the time of day, 00:01 after 23:59 is the next day.
    /// </summary>
    public static long[] Keys(IReadOnlyList<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var keys = new long[entries.Count];
        long key = 0;
        long previous = -1;
        long days = 0;
        for (var i = 0; i < keys.Length; i++)
        {
            var entry = entries[i];
            if (entry.Timestamp is { } time)
            {
                key = time.ToLocalTime().Ticks;
                if (entry.IsTimeOnly)
                {
                    if (previous >= 0 && key < previous - s_halfDay)
                    {
                        days++;
                        previous = key;
                    }
                    else if (days > 0 && key > previous + s_halfDay)
                    {
                        // Written late: a line from before midnight after one from after it.
                        keys[i] = key + ((days - 1) * TimeSpan.TicksPerDay);
                        continue;
                    }
                    else
                    {
                        previous = key;
                    }

                    key += days * TimeSpan.TicksPerDay;
                }
            }

            keys[i] = key;
        }

        return keys;
    }

    /// <summary>
    /// The events in order. Those that are equal stay as the log has them; by level the worst come first, and then
    /// they go by time.
    /// </summary>
    public static IReadOnlyList<LogEntry> Sort(IReadOnlyList<LogEntry> entries, LogSort by, bool descending)
    {
        var byTime = ByTime(entries, Keys(entries));
        IReadOnlyList<LogEntry> sorted = by switch
        {
            LogSort.Level => [.. byTime.OrderBy(e => e.Level == LogLevel.Unknown ? int.MaxValue : -(int)e.Level)],
            LogSort.Source => [.. byTime.OrderBy(e => e.ShortCategory, StringComparer.OrdinalIgnoreCase)],
            _ => byTime,
        };
        return descending ? [.. sorted.Reverse()] : sorted;
    }

    /// <summary>The events oldest first, by the <see cref="Keys"/> of each.</summary>
    public static IReadOnlyList<LogEntry> ByTime(IReadOnlyList<LogEntry> entries, IReadOnlyList<long> keys)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(keys);
        for (var i = 1; i < keys.Count; i++)
        {
            if (keys[i] < keys[i - 1])
            {
                return [.. Enumerable.Range(0, keys.Count).OrderBy(n => keys[n]).Select(n => entries[n])];
            }
        }

        return entries; // Almost every log is in order already.
    }

    /// <summary>
    /// Puts events that were just written into a list that is in order by time: in place of
    /// <paramref name="removed"/>, and among those of other files that are newer. Returns where the list starts to be
    /// another one, and what it had from there on.
    /// </summary>
    public static (int From, IReadOnlyList<LogEntry> Old) Merge(List<LogEntry> entries, IReadOnlySet<LogEntry> removed, IReadOnlyList<LogEntry> added)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(added);
        var oldest = added.Where(e => e.Timestamp is not null).Select(e => (LogEntry?)e).MinBy(e => e!.Timestamp);
        var from = entries.Count;
        var toFind = removed.Count;
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (toFind > 0 && removed.Contains(entry))
            {
                toFind--;
                from = i;
            }
            else if (entry.Timestamp is { } time && oldest?.Timestamp is { } first && IsAfter(time, first, entry.IsTimeOnly && oldest.IsTimeOnly))
            {
                from = i;
            }
            else if (toFind == 0 && entry.Timestamp is not null)
            {
                break;
            }
        }

        var old = entries[from..];
        List<LogEntry> end = [.. old.Where(e => !removed.Contains(e)), .. added];
        entries.RemoveRange(from, entries.Count - from);
        entries.AddRange(ByTime(end, Keys(end)));
        return (from, old);
    }

    /// <summary>With no date, 23:59 is before 00:01.</summary>
    private static bool IsAfter(DateTimeOffset time, DateTimeOffset other, bool timeOnly) => time > other && !(timeOnly && time - other > TimeSpan.FromTicks(s_halfDay));
}

/// <summary>How many events there were in a piece of time.</summary>
public sealed record LogBucket(DateTime Start, int Total, int Errors, int Warnings);

/// <summary>The events over time, in up to <see cref="MaxBuckets"/> equal pieces.</summary>
public sealed record LogTimeline(IReadOnlyList<LogBucket> Buckets, TimeSpan Width, bool IsTimeOnly)
{
    public const int MaxBuckets = 120;

    private static readonly int[] s_seconds = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400];

    /// <summary>The time of the last piece's end.</summary>
    public DateTime End => Buckets[^1].Start + Width;

    /// <summary>"5 min", for the legend.</summary>
    public string WidthText => Width.TotalDays >= 1 ? Count(Width.TotalDays, "day")
        : Width.TotalHours >= 1 ? Count(Width.TotalHours, "hour")
        : Width.TotalMinutes >= 1 ? $"{Width.TotalMinutes:0} min" : $"{Width.TotalSeconds:0} s";

    /// <summary>What a piece says when pointed at.</summary>
    public string Describe(LogBucket bucket)
    {
        ArgumentNullException.ThrowIfNull(bucket);
        var format = Width.TotalDays >= 1 ? "yyyy-MM-dd" : Width.TotalMinutes >= 1 ? "HH:mm" : "HH:mm:ss";
        var day = IsTimeOnly || Width.TotalDays >= 1 ? string.Empty : bucket.Start.ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture);
        var end = Width.TotalDays == 1 ? string.Empty : " to " + (bucket.Start + Width).ToString(format, CultureInfo.InvariantCulture);
        return $"{day}{bucket.Start.ToString(format, CultureInfo.InvariantCulture)}{end}\n{Count(bucket.Total, "event")}"
            + (bucket.Errors > 0 ? ", " + Count(bucket.Errors, "error") : string.Empty)
            + (bucket.Warnings > 0 ? ", " + Count(bucket.Warnings, "warning") : string.Empty);
    }

    /// <summary>Null when no event has a time.</summary>
    public static LogTimeline? Of(IReadOnlyList<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var keys = LogOrder.Keys(entries);
        long first = long.MaxValue;
        long last = long.MinValue;
        for (var i = 0; i < keys.Length; i++)
        {
            if (entries[i].Timestamp is not null)
            {
                first = Math.Min(first, keys[i]);
                last = Math.Max(last, keys[i]);
            }
        }

        if (first > last)
        {
            return null;
        }

        long width = 0;
        foreach (var seconds in s_seconds)
        {
            width = seconds * TimeSpan.TicksPerSecond;
            if (Pieces(width) <= MaxBuckets)
            {
                break;
            }
        }

        while (Pieces(width) > MaxBuckets)
        {
            width *= 2;
        }

        var start = first / width * width;
        var counts = new (int Total, int Errors, int Warnings)[Pieces(width)];
        for (var i = 0; i < keys.Length; i++)
        {
            if (entries[i].Timestamp is null)
            {
                continue;
            }

            ref var count = ref counts[(keys[i] - start) / width];
            count.Total++;
            count.Errors += entries[i].IsBad ? 1 : 0;
            count.Warnings += entries[i].IsWarning ? 1 : 0;
        }

        return new([.. counts.Select((c, i) => new LogBucket(new DateTime(start + (i * width)), c.Total, c.Errors, c.Warnings))],
            TimeSpan.FromTicks(width), entries[0].IsTimeOnly);

        long Pieces(long size) => (last / size) - (first / size) + 1;
    }

    private static string Count(double n, string what) => $"{n:N0} {what}{(n == 1 ? string.Empty : "s")}";
}

/// <summary>Events that say the same but for their numbers, ids and dates.</summary>
/// <param name="Key">What they have in common; see <see cref="LogGroups.KeyOf"/>.</param>
/// <param name="First">The oldest of them.</param>
/// <param name="Last">The newest of them.</param>
public sealed record LogGroup(string Key, int Count, LogEntry First, LogEntry Last)
{
    public string CountText => Count.ToString("N0", CultureInfo.InvariantCulture);

    public string When => (First.Time, Last.Time) is var (first, last) && first == last ? first : $"{first} → {last}";
}

public static class LogGroups
{
    /// <summary>The groups of the events, the largest first.</summary>
    public static IReadOnlyList<LogGroup> Of(IReadOnlyList<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var groups = new Dictionary<string, (int Count, LogEntry First, LogEntry Last)>(StringComparer.Ordinal);
        foreach (var entry in LogOrder.Sort(entries, LogSort.Time, descending: false))
        {
            var key = KeyOf(entry);
            groups[key] = groups.TryGetValue(key, out var group) ? (group.Count + 1, group.First, entry) : (1, entry, entry);
        }

        return [.. groups.Select(g => new LogGroup(g.Key, g.Value.Count, g.Value.First, g.Value.Last)).OrderByDescending(g => g.Count)];
    }

    /// <summary>The level, the source and the first line of the message and of the exception, without what changes between events.</summary>
    public static string KeyOf(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var key = new StringBuilder().Append(entry.LevelText).Append('|').Append(entry.Category).Append('|');
        AppendShape(key, entry.Message);
        key.Append('|');
        AppendShape(key, entry.Exception);
        return key.ToString();
    }

    /// <summary>The first line, with each word that has a digit (a number, a GUID, a date, a request id) as "#".</summary>
    private static void AppendShape(StringBuilder to, string? text)
    {
        var line = text.AsSpan();
        var end = line.IndexOfAny('\r', '\n');
        line = end < 0 ? line : line[..end];
        for (var i = 0; i < line.Length;)
        {
            var start = i;
            var digit = false;
            while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] is '-' or '_'))
            {
                digit |= char.IsDigit(line[i]);
                i++;
            }

            if (i == start)
            {
                to.Append(line[i++]);
            }
            else if (digit)
            {
                to.Append('#');
            }
            else
            {
                to.Append(line[start..i]);
            }
        }
    }
}
