namespace DevToolsHub.Toolbox.Core;

/// <summary>What a read of a log changes in the events that were read before.</summary>
/// <param name="Change"><see cref="TailChange.Restarted"/> when none of the old ones are in the log any more.</param>
/// <param name="Removed">Events at the end of the ones read before that are now others: they got more lines, or were half written.</param>
/// <param name="Added">The new events, and what took the place of the removed ones.</param>
/// <param name="Skipped">Lines that belong to no event.</param>
public sealed record LogUpdate(TailChange Change, IReadOnlyList<LogEntry> Removed, IReadOnlyList<LogEntry> Added, int Skipped);

/// <summary>
/// The events of a log file, and then the ones that are written to it. The last line shows before it has an end, and
/// the last event grows with the lines that go with it (a stack trace). For one reader at a time.
/// </summary>
public sealed class FollowedLog(string path, TextLogFormat? template)
{
    /// <summary>A big file is read in pieces: all of its text at once would take three times its size.</summary>
    private const int Piece = 4 * 1024 * 1024;

    private static readonly TimeSpan s_halfDay = TimeSpan.FromHours(12);

    private readonly LogTail _tail = new(path);

    // The last event whose lines all have an end; what was given to the caller from it on; and the line with no end.
    private LogEntry? _whole;
    private List<LogEntry> _shown = [];
    private string _partial = string.Empty;
    private bool _isFormatKnown;
    private LogPack _pack = new();
    private (long Length, DateTime Written)? _array;

    public string Path => _tail.Path;

    /// <summary>What the events say their file is; null for a log read alone.</summary>
    public string? Name { get; init; }

    /// <summary>The day in the name of the file, for a log that only has the time of day.</summary>
    public DateOnly? Day { get; init; }

    /// <summary>How the text log is read; null for JSON, or when there were no events to tell.</summary>
    public TextLogFormat? Format { get; private set; }

    /// <summary>All the events, or the ones in the last <paramref name="maxBytes"/> of the file.</summary>
    public LogUpdate Read(long maxBytes = long.MaxValue, CancellationToken cancel = default)
    {
        while (true)
        {
            _whole = null;
            _shown = [];
            _partial = string.Empty;
            _isFormatKnown = false;
            Format = null;
            _array = null;
            _tail.GoToLast(maxBytes);
            if (_tail.Offset == 0 && ReadArray() is { } array)
            {
                return array;
            }

            var entries = new List<LogEntry>();
            _pack = new LogPack((int)Math.Min(new FileInfo(Path).Length, int.MaxValue));
            if (ReadLines(entries, out var skipped, cancel) != TailChange.Restarted)
            {
                return new(TailChange.Appended, [], entries, skipped);
            }
        }
    }

    /// <summary>What was written since the last read.</summary>
    /// <param name="maxBytes">How much to read of a file that started over.</param>
    public LogUpdate Poll(long maxBytes = long.MaxValue, CancellationToken cancel = default)
    {
        TailChange change;
        var before = _shown;
        List<LogEntry> entries = _whole is null ? [] : [_whole];
        var skipped = 0;
        if (_array is { } array)
        {
            // An array is written again whole.
            var file = new FileInfo(Path);
            change = !file.Exists ? TailChange.Missing : (file.Length, file.LastWriteTimeUtc) == array ? TailChange.None : TailChange.Restarted;
        }
        else
        {
            _pack.Seal(); // The last event is on screen as it was.
            change = ReadLines(entries, out skipped, cancel);
        }

        switch (change)
        {
            case TailChange.Restarted:
                return Read(maxBytes, cancel) with { Change = change };
            case TailChange.Appended:
                var same = 0;
                while (same < before.Count && same < entries.Count && ReferenceEquals(before[same], entries[same]))
                {
                    same++;
                }

                return new(change, before[same..], entries[same..], skipped);
            default:
                return new(change, [], [], 0);
        }
    }

    /// <summary>The events of a file that is one JSON array; null for any other.</summary>
    private LogUpdate? ReadArray()
    {
        using (var start = new StreamReader(new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
        {
            // A text log may start with [ too: [14:30:02 INF].
            if (Next() != '[' || Next() is not ('{' or ']'))
            {
                return null;
            }

            int Next()
            {
                int c;
                do
                {
                    c = start.Read();
                }
                while (c is ' ' or '\t' or '\r' or '\n');
                return c;
            }
        }

        var file = new FileInfo(Path);
        _array = (file.Length, file.LastWriteTimeUtc);
        var read = _tail.ReadFromStart();
        var (parsed, skipped, _) = JsonLogs.Parse(read.Text + read.Partial);
        List<LogEntry> entries = [.. parsed];
        Mark(entries, 0);
        return new(TailChange.Appended, [], entries, skipped);
    }

    /// <summary>Reads the lines that are there now into the list, which starts with the last whole event.</summary>
    private TailChange ReadLines(List<LogEntry> entries, out int skipped, CancellationToken cancel)
    {
        skipped = 0;
        var change = TailChange.None;
        for (long piece = Piece; ;)
        {
            cancel.ThrowIfCancellationRequested();
            var read = _tail.ReadNew(piece, includePartial: true);
            if (read.Change is TailChange.Restarted or TailChange.Missing)
            {
                return read.Change;
            }

            if (change == TailChange.None && !read.HasMore && read.Text.Length == 0 && read.Partial == _partial)
            {
                return TailChange.None;
            }

            change = TailChange.Appended;
            skipped += Parse(read.Text, read.FirstLine, entries, _pack);
            if (read.HasMore)
            {
                piece = read.Text.Length == 0 ? piece * 2 : Piece; // One line may be longer than a piece.
                continue;
            }

            // What the line with no end says may change, and it may be part of the last event: that one is kept as it was,
            // to go back to.
            var last = Math.Max(0, entries.Count - 1);
            _whole = entries.Count > 0 ? entries[^1] : null;
            _partial = read.Partial;
            if (!string.IsNullOrWhiteSpace(_partial))
            {
                _ = Parse(_partial, read.PartialLine, entries, new LogPack(_partial.Length));
            }

            _shown = entries[last..];
            return change;
        }
    }

    private int Parse(string text, int firstLine, List<LogEntry> entries, LogPack pack)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        if (!_isFormatKnown)
        {
            Format = TextLogFormat.Choose(text, template);
        }

        var first = entries.Count;
        var skipped = Format is null ? JsonLogs.ParseLines(text, firstLine, entries, pack) : TextLogs.ParseLines(text, firstLine, entries, Format, pack);
        _isFormatKnown |= entries.Count > 0;
        Mark(entries, first);
        return skipped;
    }

    /// <summary>
    /// Says which file the events are of. A log with only the time of day, in a file with the day in its name, has whole
    /// dates after all: 00:01 after 23:59 is the next day, and 23:59 after that one was written late.
    /// </summary>
    private void Mark(List<LogEntry> entries, int first)
    {
        if (Name is null && Day is null)
        {
            return;
        }

        var previous = Day is null ? null : entries.Take(first).LastOrDefault(e => e.Timestamp is not null)?.Timestamp?.LocalDateTime;
        for (var i = first; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (Day is { } day && entry is { IsTimeOnly: true, Timestamp: { } time })
            {
                var date = (previous?.Date ?? day.ToDateTime(TimeOnly.MinValue)) + time.LocalDateTime.TimeOfDay;
                date = date < previous - s_halfDay ? date.AddDays(1) : date > previous + s_halfDay && DateOnly.FromDateTime(date) > day ? date.AddDays(-1) : date;
                previous = date;
                entries[i] = entry with { File = Name, IsTimeOnly = false, Timestamp = new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Local)) };
            }
            else
            {
                entries[i] = entry with { File = Name };
            }
        }
    }
}
