using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>What a look at a followed file found.</summary>
public enum TailChange
{
    /// <summary>Nothing new.</summary>
    None,

    /// <summary>New lines in <see cref="TailRead.Text"/> (and maybe an unfinished one in <see cref="TailRead.Partial"/>).</summary>
    Appended,

    /// <summary>The file got shorter (log truncated or replaced): read it again from the start.</summary>
    Restarted,

    /// <summary>The file is gone (for now).</summary>
    Missing,
}

/// <param name="Change">What happened since the last read.</param>
/// <param name="Text">Complete lines, each ending with '\n'.</param>
/// <param name="FirstLine">The line number of the first line of <paramref name="Text"/>.</param>
/// <param name="Partial">The last line when it has no end yet (only when asked for): it comes again, whole, in the next read.</param>
public sealed record TailRead(TailChange Change, string Text, int FirstLine, string Partial = "")
{
    /// <summary>The line number of <see cref="Partial"/>.</summary>
    public int PartialLine => FirstLine + Text.Count(c => c == '\n');

    /// <summary>The file has more than was asked for: <see cref="Partial"/> is only where the read stopped.</summary>
    public bool HasMore { get; init; }
}

/// <summary>
/// Follows a file that another process keeps writing: each <see cref="ReadNew"/> returns the complete lines
/// added since the last one. Half-written lines wait for their end, so a JSON event is never read in two halves,
/// and the file is opened shared, so the writer is never locked out.
/// </summary>
public sealed class LogTail(string path)
{
    public const int MaxChunk = 16 * 1024 * 1024;

    private long _offset;
    private int _nextLine = 1;

    public string Path { get; } = path;

    /// <summary>Where the next read starts, in bytes: just after the last complete line read.</summary>
    public long Offset => _offset;

    /// <summary>The whole file (up to <paramref name="maxBytes"/>), with its last line even if it has no end.</summary>
    public TailRead ReadFromStart(long maxBytes = long.MaxValue)
    {
        _offset = 0;
        _nextLine = 1;
        return ReadNew(maxBytes, includePartial: true);
    }

    /// <summary>
    /// The last <paramref name="maxBytes"/> of a large file, from the first line that starts inside them:
    /// for a log too big to open whole, the part worth following. Line numbers then count from there.
    /// </summary>
    public TailRead ReadLast(long maxBytes)
    {
        GoToLast(maxBytes);
        return ReadNew(long.MaxValue, includePartial: true);
    }

    /// <summary>
    /// Makes the next read start at the first line inside the last <paramref name="maxBytes"/>, or at the start of a
    /// smaller file.
    /// </summary>
    public void GoToLast(long maxBytes)
    {
        long start;
        using (var stream = Open())
        {
            start = Math.Max(0, stream.Length - maxBytes);
            if (start > 0)
            {
                stream.Position = start - 1;
                int b;
                while ((b = stream.ReadByte()) >= 0 && b != '\n')
                {
                    start++;
                }
            }
        }

        _offset = start;
        _nextLine = 1;
    }

    /// <summary>The lines written since the last read.</summary>
    public TailRead ReadNew(long maxBytes = MaxChunk, bool includePartial = false)
    {
        if (!File.Exists(Path))
        {
            return new TailRead(TailChange.Missing, string.Empty, _nextLine);
        }

        using var stream = Open();
        if (stream.Length < _offset)
        {
            _offset = 0;
            _nextLine = 1;
            return new TailRead(TailChange.Restarted, string.Empty, 1);
        }

        var available = stream.Length - _offset;
        if (available <= 0)
        {
            return new TailRead(TailChange.None, string.Empty, _nextLine);
        }

        var length = (int)Math.Min(available, Math.Min(maxBytes, Array.MaxLength));
        var buffer = new byte[length];
        stream.Position = _offset;
        var read = 0;
        while (read < length)
        {
            var n = stream.Read(buffer, read, length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        // Only whole lines move the offset: a '\n' byte is never part of a multi-byte UTF-8 character, so the cut is safe.
        var end = read == 0 ? -1 : Array.LastIndexOf(buffer, (byte)'\n', read - 1);
        var skip = _offset == 0 && read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
        var partialStart = Math.Max(end + 1, skip);
        var partial = includePartial && partialStart < read ? Encoding.UTF8.GetString(buffer, partialStart, read - partialStart) : string.Empty;
        if (end < 0)
        {
            return new TailRead(partial.Length > 0 ? TailChange.Appended : TailChange.None, string.Empty, _nextLine, partial) { HasMore = available > length };
        }

        var text = Encoding.UTF8.GetString(buffer, skip, end + 1 - skip);
        var first = _nextLine;
        _offset += end + 1;
        _nextLine += text.Count(c => c == '\n');
        return new TailRead(TailChange.Appended, text, first, partial) { HasMore = available > length };
    }

    private FileStream Open() => new(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}
