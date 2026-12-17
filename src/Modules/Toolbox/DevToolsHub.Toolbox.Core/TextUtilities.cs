using System.Globalization;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public enum TextCase
{
    Camel,
    Pascal,
    Snake,
    Kebab,
    Constant,
    Title,
    Lower,
    Upper,
    Sentence,
}

public enum LineOperation
{
    SortAscending,
    SortDescending,
    Unique,
    RemoveEmpty,
    Trim,
    Reverse,
    Number,
}

public sealed record TextStats(int Characters, int Words, int Lines, int Bytes, int Paragraphs);

public sealed record ListComparison(IReadOnlyList<string> OnlyInFirst, IReadOnlyList<string> OnlyInSecond, IReadOnlyList<string> InBoth);

/// <summary>Case conversions, line operations, counts and list comparison for everyday text.</summary>
public static class TextUtilities
{
    /// <summary>Converts each line on its own: "OrderItem id" → "orderItemId" (camel), "order_item_id" (snake)...</summary>
    public static string ConvertCase(string text, TextCase textCase) =>
        string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => ConvertLine(line, textCase)));

    /// <summary>Splits an identifier or phrase into words: "XMLHttpRequest2_id" → XML, Http, Request2, id.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        void Flush()
        {
            if (current.Length > 0)
            {
                words.Add(current.ToString());
                current.Clear();
            }
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!char.IsLetterOrDigit(c))
            {
                Flush();
                continue;
            }

            if (current.Length > 0 && char.IsUpper(c))
            {
                var prev = text[i - 1];
                var next = i + 1 < text.Length ? text[i + 1] : '\0';
                if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && char.IsLower(next)))
                {
                    Flush();
                }
            }

            current.Append(c);
        }

        Flush();
        return words;
    }

    public static string ApplyToLines(string text, LineOperation operation, bool ignoreCase = false)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var comparer = ignoreCase ? StringComparer.CurrentCultureIgnoreCase : StringComparer.CurrentCulture;
        IEnumerable<string> result = operation switch
        {
            LineOperation.SortAscending => lines.Order(comparer),
            LineOperation.SortDescending => lines.OrderDescending(comparer),
            LineOperation.Unique => lines.Distinct(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal),
            LineOperation.RemoveEmpty => lines.Where(l => !string.IsNullOrWhiteSpace(l)),
            LineOperation.Trim => lines.Select(l => l.Trim()),
            LineOperation.Reverse => Enumerable.Reverse(lines),
            LineOperation.Number => lines.Select((l, i) => $"{(i + 1).ToString(CultureInfo.InvariantCulture)}. {l}"),
            _ => lines,
        };
        return string.Join('\n', result);
    }

    public static TextStats Stats(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Length == 0 ? 0 : normalized.TrimEnd('\n').Split('\n').Length;
        var words = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var paragraphs = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Count(p => !string.IsNullOrWhiteSpace(p));
        var characters = new StringInfo(normalized).LengthInTextElements;
        return new TextStats(characters, words, lines, Encoding.UTF8.GetByteCount(text), paragraphs);
    }

    /// <summary>Compares two lists, one item per line (blank lines and surrounding spaces ignored).</summary>
    public static ListComparison CompareLists(string first, string second, bool ignoreCase = false)
    {
        var comparer = ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        static List<string> Items(string text) =>
            [.. text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
        var a = Items(first);
        var b = Items(second);
        var setA = new HashSet<string>(a, comparer);
        var setB = new HashSet<string>(b, comparer);
        return new ListComparison(
            [.. a.Where(x => !setB.Contains(x)).Distinct(comparer)],
            [.. b.Where(x => !setA.Contains(x)).Distinct(comparer)],
            [.. a.Where(setB.Contains).Distinct(comparer)]);
    }

    private static string ConvertLine(string line, TextCase textCase)
    {
        if (textCase is TextCase.Lower)
        {
            return line.ToLowerInvariant();
        }

        if (textCase is TextCase.Upper)
        {
            return line.ToUpperInvariant();
        }

        if (textCase is TextCase.Sentence)
        {
            var lower = line.ToLowerInvariant();
            var first = lower.TakeWhile(c => !char.IsLetter(c)).Count();
            return first < lower.Length ? lower[..first] + char.ToUpperInvariant(lower[first]) + lower[(first + 1)..] : lower;
        }

        var words = Words(line);
        if (words.Count == 0)
        {
            return line;
        }

        static string Cap(string w) => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant();
        return textCase switch
        {
            TextCase.Camel => words[0].ToLowerInvariant() + string.Concat(words.Skip(1).Select(Cap)),
            TextCase.Pascal => string.Concat(words.Select(Cap)),
            TextCase.Snake => string.Join('_', words.Select(w => w.ToLowerInvariant())),
            TextCase.Kebab => string.Join('-', words.Select(w => w.ToLowerInvariant())),
            TextCase.Constant => string.Join('_', words.Select(w => w.ToUpperInvariant())),
            TextCase.Title => string.Join(' ', words.Select(Cap)),
            _ => line,
        };
    }
}
