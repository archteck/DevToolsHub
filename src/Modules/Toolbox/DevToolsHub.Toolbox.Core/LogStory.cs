using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>An event that was marked, and what was written about it.</summary>
/// <param name="Key">When it was; see <see cref="LogOrder.Keys"/>.</param>
public sealed record LogNote(LogEntry Entry, string Note, long Key);

/// <summary>Writes the events that were marked, one after the other, for a work item.</summary>
public static class LogStory
{
    // Never in a log, so what comes after it is the note.
    private const char NoteMark = '\u0001';

    /// <param name="notes">In the order to write them.</param>
    /// <param name="markdown">Titles in bold and the text of the log in blocks of code; if not, only text.</param>
    public static string Write(IReadOnlyList<LogNote> notes, bool markdown)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var onlySeconds = HasOnlySeconds(notes);
        var files = notes.Select(n => n.Entry.File).Distinct(StringComparer.Ordinal).Count() > 1;
        var text = new StringBuilder();
        for (var i = 0; i < notes.Count; i++)
        {
            var (entry, note, key) = notes[i];
            string?[] title =
            [
                entry.Time,
                entry.Level == LogLevel.Unknown ? null : entry.Level.ToString(),
                entry.ShortCategory,
                files ? entry.File : null,
                i > 0 ? WaitText(notes[i - 1].Key, key, onlySeconds) : null,
            ];
            var heading = $"{i + 1}. {string.Join(" · ", title.Where(t => !string.IsNullOrEmpty(t)))}";
            var said = entry.Message.TrimEnd() + (entry.Exception is { } exception ? "\n" + exception.TrimEnd() : string.Empty);
            text.Append(i > 0 ? "\n" : string.Empty);
            if (markdown)
            {
                // Not a list of Markdown: a block of code in the middle would start it again at 1.
                var fence = Fence(said);
                text.Append("**").Append(heading).Append("**\n\n");
                text.Append(note.Trim() is { Length: > 0 } written ? written + "\n\n" : string.Empty);
                text.Append(fence).Append('\n').Append(said).Append('\n').Append(fence).Append('\n');
            }
            else
            {
                text.Append(heading).Append('\n');
                text.Append(note.Trim() is { Length: > 0 } written ? Indent("Note: " + written) : string.Empty);
                text.Append(Indent(said));
            }
        }

        return text.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>The event and its note without what is private: what the event says is private is so in the note too.</summary>
    public static IReadOnlyList<LogNote> Scrub(IReadOnlyList<LogNote> notes, LogScrubber scrubber, ScrubReport? report = null)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(scrubber);
        var together = notes.Select(n => new LogEntry(n.Entry.Line, n.Entry.Timestamp, n.Entry.Level, n.Entry.Message + "\n" + NoteMark + "\n" + n.Note, n.Entry.Exception, n.Entry.Category, n.Entry.Properties, n.Entry.Raw)
        {
            File = n.Entry.File,
            IsText = n.Entry.IsText,
            IsTimeOnly = n.Entry.IsTimeOnly,
        }).ToList();

        // Twice: a value that only the last event has a name for is private in the first one too.
        together.ForEach(e => scrubber.Scrub(e));
        return [.. together.Select((e, i) =>
        {
            var scrubbed = scrubber.Scrub(e, report);
            var at = scrubbed.Message.LastIndexOf(NoteMark);
            return new LogNote(new LogEntry(e.Line, e.Timestamp, e.Level, scrubbed.Message[..at].TrimEnd(), scrubbed.Exception, scrubbed.Category, scrubbed.Properties, scrubbed.Raw)
            {
                File = scrubbed.File,
                IsText = e.IsText,
                IsTimeOnly = e.IsTimeOnly,
            }, scrubbed.Message[(at + 1)..].Trim(), notes[i].Key);
        })];
    }

    /// <summary>"+2 min 05 s".</summary>
    public static string WaitText(long before, long key, bool onlySeconds) => key < before ? string.Empty : "+" + LogRequests.Text(TimeSpan.FromTicks(key - before), onlySeconds);

    /// <summary>The log writes whole seconds, so a wait of milliseconds isn't known.</summary>
    public static bool HasOnlySeconds(IReadOnlyList<LogNote> notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        return notes.All(n => n.Key % TimeSpan.TicksPerSecond == 0);
    }

    private static string Indent(string text) => string.Concat(text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Length == 0 ? "\n" : "   " + l + "\n"));

    /// <summary>Longer than any in the text, so it doesn't end the block.</summary>
    private static string Fence(string text)
    {
        var fence = "```";
        while (text.Contains(fence, StringComparison.Ordinal))
        {
            fence += "`";
        }

        return fence;
    }
}
