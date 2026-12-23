using System.Text;

namespace DevToolsHub.Repos.Core;

/// <summary>A group of files written together: all of them, or none. Keeps what they had, byte for byte, to undo it.</summary>
public sealed class FileBatch
{
    private sealed record Entry(string Path, byte[]? Before, byte[] After);

    private readonly List<Entry> _entries;

    private FileBatch(List<Entry> entries) => _entries = entries;

    public int Count => _entries.Count;

    /// <summary>
    /// Writes the files. A file that is no longer what the plan was made from stops it before anything is written;
    /// one that can't be written puts back those already written, and the exception goes on.
    /// </summary>
    public static async Task<FileBatch> WriteAsync(IReadOnlyList<FileChange> changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var entries = new List<Entry>(changes.Count);
        foreach (var change in changes)
        {
            var before = File.Exists(change.Path) ? await File.ReadAllBytesAsync(change.Path, cancellationToken).ConfigureAwait(false) : null;
            if ((before is null) != change.IsNew || (before is not null && Decode(before) != change.Before))
            {
                throw new IOException($"{Path.GetFileName(change.Path)} changed since the scan: scan again. Nothing was written.");
            }

            var after = new UTF8Encoding(false).GetBytes(change.After);
            entries.Add(new Entry(change.Path, before, before is not null && before.AsSpan().StartsWith(Encoding.UTF8.Preamble)
                ? [.. Encoding.UTF8.Preamble, .. after]
                : after));
        }

        var written = 0;
        try
        {
            foreach (var entry in entries)
            {
                // Counted before the write: a file left half written goes back too.
                written++;
                await File.WriteAllBytesAsync(entry.Path, entry.After, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            var stuck = Restore(entries.Take(written));
            if (stuck.Count > 0)
            {
                throw new IOException($"{ex.Message} These files couldn't be put back: {string.Join(", ", stuck)}.", ex);
            }

            throw;
        }

        return new FileBatch(entries);
    }

    /// <summary>
    /// The files another program changed, from what they had before it ran: the ones it left alone aren't in the batch.
    /// Null when it changed none.
    /// </summary>
    public static FileBatch? FromChanged(IReadOnlyDictionary<string, byte[]> before)
    {
        ArgumentNullException.ThrowIfNull(before);
        var entries = new List<Entry>();
        foreach (var (path, bytes) in before.OrderBy(b => b.Key, StringComparer.Ordinal))
        {
            if (File.Exists(path) && File.ReadAllBytes(path) is { } after && !after.AsSpan().SequenceEqual(bytes))
            {
                entries.Add(new Entry(path, bytes, after));
            }
        }

        return entries.Count == 0 ? null : new FileBatch(entries);
    }

    /// <summary>
    /// Puts the files back as they were (new ones are deleted). Nothing is touched when one was edited since:
    /// the result then has the names of those files.
    /// </summary>
    public IReadOnlyList<string> Undo()
    {
        var edited = _entries.Where(e => !File.Exists(e.Path) || !File.ReadAllBytes(e.Path).AsSpan().SequenceEqual(e.After))
            .Select(e => Path.GetFileName(e.Path)).ToList();
        if (edited.Count > 0)
        {
            return edited;
        }

        var stuck = Restore(_entries);
        return stuck.Count == 0 ? [] : throw new IOException($"These files couldn't be put back: {string.Join(", ", stuck)}.");
    }

    private static List<string> Restore(IEnumerable<Entry> entries)
    {
        var stuck = new List<string>();
        foreach (var entry in entries)
        {
            try
            {
                if (entry.Before is null)
                {
                    File.Delete(entry.Path);
                }
                else if (!File.ReadAllBytes(entry.Path).AsSpan().SequenceEqual(entry.Before))
                {
                    File.WriteAllBytes(entry.Path, entry.Before);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                stuck.Add(Path.GetFileName(entry.Path));
            }
        }

        return stuck;
    }

    // As File.ReadAllText reads it, which is how the plan got its text.
    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
