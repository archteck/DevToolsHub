namespace DevToolsHub.Abstractions;

public enum DiffKind
{
    Same,
    Removed,
    Added,
}

/// <summary>A piece of a changed line; <see cref="Changed"/> marks the words that differ from the other side.</summary>
public sealed record DiffSegment(string Text, bool Changed);

/// <summary>One line of a diff with its line numbers on each side (null where the line doesn't exist).</summary>
public sealed record DiffLine(DiffKind Kind, int? OldNumber, int? NewNumber, string Text)
{
    /// <summary>For a changed line paired with its new version: the line cut where the words differ.</summary>
    public IReadOnlyList<DiffSegment>? Segments { get; init; }
}

public sealed record DiffResult(IReadOnlyList<DiffLine> Lines, int Added, int Removed)
{
    public bool Identical => Added == 0 && Removed == 0;
}

public sealed record DiffOptions(bool IgnoreCase = false, bool IgnoreWhitespace = false);

/// <summary>Line diff with Myers' algorithm (the one git uses by default).</summary>
public static class TextDiff
{
    private const long MaxTraceCells = 30_000_000;

    public static DiffResult Compare(string oldText, string newText, DiffOptions? options = null)
    {
        options ??= new DiffOptions();
        var a = SplitLines(oldText);
        var b = SplitLines(newText);
        var ka = a.Select(l => Key(l, options)).ToArray();
        var kb = b.Select(l => Key(l, options)).ToArray();

        // Common prefix and suffix first: most real diffs are small changes in long texts.
        var start = 0;
        while (start < ka.Length && start < kb.Length && ka[start] == kb[start])
        {
            start++;
        }

        int endA = ka.Length, endB = kb.Length;
        while (endA > start && endB > start && ka[endA - 1] == kb[endB - 1])
        {
            endA--;
            endB--;
        }

        var lines = new List<DiffLine>(Math.Max(a.Length, b.Length));
        for (var i = 0; i < start; i++)
        {
            lines.Add(new DiffLine(DiffKind.Same, i + 1, i + 1, b[i]));
        }

        var middle = Myers(ka[start..endA], kb[start..endB]);
        int x = start, y = start, added = 0, removed = 0;
        foreach (var op in middle)
        {
            switch (op)
            {
                case DiffKind.Same:
                    lines.Add(new DiffLine(DiffKind.Same, x + 1, y + 1, b[y]));
                    x++;
                    y++;
                    break;
                case DiffKind.Removed:
                    lines.Add(new DiffLine(DiffKind.Removed, x + 1, null, a[x]));
                    x++;
                    removed++;
                    break;
                default:
                    lines.Add(new DiffLine(DiffKind.Added, null, y + 1, b[y]));
                    y++;
                    added++;
                    break;
            }
        }

        for (int i = endA, j = endB; i < a.Length; i++, j++)
        {
            lines.Add(new DiffLine(DiffKind.Same, i + 1, j + 1, b[j]));
        }

        MarkWords(lines);
        return new DiffResult(lines, added, removed);
    }

    /// <summary>The changed lines with <paramref name="context"/> lines around them, and ⋯ where lines were left out.</summary>
    public static IReadOnlyList<DiffLine> OnlyChanges(IReadOnlyList<DiffLine> lines, int context = 2)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Kind != DiffKind.Same)
            {
                for (var j = Math.Max(0, i - context); j <= Math.Min(lines.Count - 1, i + context); j++)
                {
                    keep[j] = true;
                }
            }
        }

        var list = new List<DiffLine>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (keep[i])
            {
                list.Add(lines[i]);
            }
            else if (i > 0 && keep[i - 1])
            {
                list.Add(new DiffLine(DiffKind.Same, null, null, "⋯"));
            }
        }

        return list;
    }

    private const int MaxWordLine = 2000;
    private const int MaxLookAhead = 20;

    /// <summary>
    /// Pairs each block of removed lines with the added lines right after it, line by line, and marks
    /// the words that changed, so a changed value in a long line stands out.
    /// </summary>
    public static void MarkWords(IList<DiffLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var i = 0;
        while (i < lines.Count)
        {
            if (lines[i].Kind != DiffKind.Removed)
            {
                i++;
                continue;
            }

            var removedStart = i;
            while (i < lines.Count && lines[i].Kind == DiffKind.Removed)
            {
                i++;
            }

            var addedStart = i;
            while (i < lines.Count && lines[i].Kind == DiffKind.Added)
            {
                i++;
            }

            // Each removed line goes with the next added line like it, in order; a removed line with
            // no look-alike (a deleted setting) stays whole.
            var next = addedStart;
            for (var r = removedStart; r < addedStart && next < i; r++)
            {
                var best = -1;
                var bestScore = 0.0;
                IReadOnlyList<DiffSegment>? bestBefore = null, bestAfter = null;
                for (var c = next; c < i && c < next + MaxLookAhead; c++)
                {
                    var (before, after, score) = Words(lines[r].Text, lines[c].Text);
                    if (before is not null && score > bestScore)
                    {
                        (best, bestScore, bestBefore, bestAfter) = (c, score, before, after);
                    }
                }

                if (best >= 0)
                {
                    lines[r] = lines[r] with { Segments = bestBefore };
                    lines[best] = lines[best] with { Segments = bestAfter };
                    next = best + 1;
                }
            }
        }
    }

    /// <summary>The two lines cut into words, marking what differs; nulls when they have too little in common.</summary>
    public static (IReadOnlyList<DiffSegment>? Before, IReadOnlyList<DiffSegment>? After) WordSegments(string before, string after)
    {
        var (a, b, _) = Words(before, after);
        return (a, b);
    }

    private static (IReadOnlyList<DiffSegment>? Before, IReadOnlyList<DiffSegment>? After, double Score) Words(string before, string after)
    {
        if (before.Length > MaxWordLine || after.Length > MaxWordLine)
        {
            return (null, null, 0);
        }

        var a = Tokens(before);
        var b = Tokens(after);
        var steps = Myers(a, b);
        var same = steps.Count(s => s == DiffKind.Same);
        var sameChars = 0;
        var oldSegments = new List<DiffSegment>();
        var newSegments = new List<DiffSegment>();
        int x = 0, y = 0;
        foreach (var step in steps)
        {
            switch (step)
            {
                case DiffKind.Same:
                    sameChars += WordChars(a[x]);
                    Append(oldSegments, a[x++], false);
                    Append(newSegments, b[y++], false);
                    break;
                case DiffKind.Removed:
                    Append(oldSegments, a[x++], true);
                    break;
                default:
                    Append(newSegments, b[y++], true);
                    break;
            }
        }

        // Lines that share only spaces and punctuation are different lines, not an edit of one.
        var longest = Math.Max(WordChars(before), WordChars(after));
        var score = longest == 0 ? 0 : (double)sameChars / longest;
        if (same == 0 || score < 0.4)
        {
            return (null, null, 0);
        }

        return (oldSegments, newSegments, score);
    }

    private static int WordChars(string text) => text.Count(c => char.IsLetterOrDigit(c) || c == '_');

    private static void Append(List<DiffSegment> segments, string text, bool changed)
    {
        // Spaces between two changed words belong to the change: one highlight, not two.
        if (changed && segments.Count >= 2 && !segments[^1].Changed && segments[^2].Changed && string.IsNullOrWhiteSpace(segments[^1].Text))
        {
            var space = segments[^1].Text;
            segments.RemoveAt(segments.Count - 1);
            segments[^1] = segments[^1] with { Text = segments[^1].Text + space + text };
        }
        else if (segments.Count > 0 && segments[^1].Changed == changed)
        {
            segments[^1] = segments[^1] with { Text = segments[^1].Text + text };
        }
        else
        {
            segments.Add(new DiffSegment(text, changed));
        }
    }

    // Words (letters, digits, _), runs of spaces, and each other character on its own.
    private static string[] Tokens(string line)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < line.Length)
        {
            var start = i;
            if (char.IsLetterOrDigit(line[i]) || line[i] == '_')
            {
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '_'))
                {
                    i++;
                }
            }
            else if (char.IsWhiteSpace(line[i]))
            {
                while (i < line.Length && char.IsWhiteSpace(line[i]))
                {
                    i++;
                }
            }
            else
            {
                i++;
            }

            tokens.Add(line[start..i]);
        }

        return [.. tokens];
    }

    private static string[] SplitLines(string text) =>
        text.Length == 0 ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    private static string Key(string line, DiffOptions options)
    {
        if (options.IgnoreWhitespace)
        {
            line = string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        return options.IgnoreCase ? line.ToUpperInvariant() : line;
    }

    /// <summary>The shortest edit script from a to b, as Same/Removed/Added steps.</summary>
    private static List<DiffKind> Myers(string[] a, string[] b)
    {
        int n = a.Length, m = b.Length, max = n + m;
        var result = new List<DiffKind>(max);
        if (n == 0 || m == 0)
        {
            result.AddRange(Enumerable.Repeat(DiffKind.Removed, n));
            result.AddRange(Enumerable.Repeat(DiffKind.Added, m));
            return result;
        }

        var v = new int[2 * max + 2];
        var trace = new List<int[]>();
        var found = false;
        for (var d = 0; d <= max && !found; d++)
        {
            if ((long)(d + 1) * v.Length > MaxTraceCells)
            {
                // Too different to align cheaply: show it as replaced.
                result.Clear();
                result.AddRange(Enumerable.Repeat(DiffKind.Removed, n));
                result.AddRange(Enumerable.Repeat(DiffKind.Added, m));
                return result;
            }

            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[max + k - 1] < v[max + k + 1]) ? v[max + k + 1] : v[max + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[x] == b[y])
                {
                    x++;
                    y++;
                }

                v[max + k] = x;
                if (x >= n && y >= m)
                {
                    found = true;
                    break;
                }
            }
        }

        // Walk back through the saved states to recover the path.
        int px = n, py = m;
        for (var d = trace.Count - 1; d >= 0; d--)
        {
            var vd = trace[d];
            var k = px - py;
            var prevK = k == -d || (k != d && vd[max + k - 1] < vd[max + k + 1]) ? k + 1 : k - 1;
            var prevX = vd[max + prevK];
            var prevY = prevX - prevK;
            while (px > prevX && py > prevY)
            {
                result.Add(DiffKind.Same);
                px--;
                py--;
            }

            if (d > 0)
            {
                result.Add(px == prevX ? DiffKind.Added : DiffKind.Removed);
            }

            px = prevX;
            py = prevY;
        }

        result.Reverse();
        return result;
    }
}
