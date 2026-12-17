namespace DevToolsHub.Toolbox.Core;

public enum DiffKind
{
    Same,
    Removed,
    Added,
}

/// <summary>One line of a diff with its line numbers on each side (null where the line doesn't exist).</summary>
public sealed record DiffLine(DiffKind Kind, int? OldNumber, int? NewNumber, string Text);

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

        return new DiffResult(lines, added, removed);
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
