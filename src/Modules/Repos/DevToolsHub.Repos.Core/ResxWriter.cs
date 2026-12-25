using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace DevToolsHub.Repos.Core;

/// <param name="Text">The file with the texts in it.</param>
public sealed record WrittenResx(string Text, int Added, int Changed, string? Error = null);

/// <summary>
/// Puts texts in a .resx file: new ones at the end, the others in their place. Only those characters change, so the comments,
/// the order and the layout of the file stay.
/// </summary>
public static partial class ResxWriter
{
    private const string Assembly = "System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

    /// <summary>The headers the build and Visual Studio look for in a new file.</summary>
    private const string NewFile = $"""
        <?xml version="1.0" encoding="utf-8"?>
        <root>
          <resheader name="resmimetype">
            <value>text/microsoft-resx</value>
          </resheader>
          <resheader name="version">
            <value>2.0</value>
          </resheader>
          <resheader name="reader">
            <value>System.Resources.ResXResourceReader, {Assembly}</value>
          </resheader>
          <resheader name="writer">
            <value>System.Resources.ResXResourceWriter, {Assembly}</value>
          </resheader>
        </root>

        """;

    /// <param name="text">The file; null for a new one.</param>
    public static WrittenResx Write(string? text, IReadOnlyList<KeyValuePair<string, string>> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        text ??= NewFile.ReplaceLineEndings();
        if (Declared().Match(text) is { Success: true } declared && !declared.Groups[1].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            return Failed(text, $"it is in {declared.Groups[1].Value}, and only UTF-8 files are written.");
        }

        if (texts.FirstOrDefault(t => !t.Value.EnumerateRunes().All(IsXml) || t.Value.Contains('\uFFFD', StringComparison.Ordinal)) is { Key: { } broken })
        {
            return Failed(text, $"the text of {broken} has a character that a .resx file can't have.");
        }

        try
        {
            var parsed = ResxFiles.ParseText(text);
            if (parsed.End is not { } end)
            {
                return Failed(text, "it is empty.");
            }

            var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = LineStarts(text);
            var items = parsed.Items.Where(i => i.IsText).DistinctBy(i => i.Key).ToDictionary(i => i.Key, StringComparer.Ordinal);
            var edits = new List<(int Start, int End, string Text)>();
            var added = new StringBuilder();
            var (indent, unit) = Indents(text, lines, parsed);
            int more = 0, changed = 0;
            foreach (var (key, value) in texts)
            {
                var written = Escape(value, newLine);
                if (!items.TryGetValue(key, out var item))
                {
                    added.Append(indent).Append("<data name=\"").Append(Escape(key, newLine).Replace("\"", "&quot;", StringComparison.Ordinal)).Append("\" xml:space=\"preserve\">").Append(newLine)
                        .Append(indent).Append(unit).Append("<value>").Append(written).Append("</value>").Append(newLine)
                        .Append(indent).Append("</data>").Append(newLine);
                    more++;
                    continue;
                }

                if (item.Value == value.ReplaceLineEndings("\n"))
                {
                    continue;
                }

                if (item.ValueStart is not { } start)
                {
                    return Failed(text, $"{key} is there without a <value>.");
                }

                var open = Offset(lines, start) - 1;
                var close = CloseOfTag(text, open);
                edits.Add(item.ValueEnd is { } last ? (close, Offset(lines, last) - 2, written) : (open, close, $"<value>{written}</value>"));
                changed++;
            }

            if (more > 0)
            {
                // On the lines before </root>, or right before it when something shares its line.
                var at = Offset(lines, end) - 2;
                var lineStart = lines[end.Line - 1];
                var isAlone = string.IsNullOrWhiteSpace(text[lineStart..at]);
                edits.Add(isAlone ? (lineStart, lineStart, added.ToString()) : (at, at, newLine + added));
            }

            var result = new StringBuilder(text);
            foreach (var (start, stop, edit) in edits.OrderByDescending(e => e.Start))
            {
                result.Remove(start, stop - start).Insert(start, edit);
            }

            var after = result.ToString();
            return IsRight(text, after, texts) ? new WrittenResx(after, more, changed) : Failed(text, "its layout isn't one this tool can edit.");
        }
        catch (XmlException ex)
        {
            return Failed(text, ex.Message);
        }
    }

    /// <summary>Reads the result again: the new texts are there, and every other one is as it was.</summary>
    private static bool IsRight(string before, string after, IReadOnlyList<KeyValuePair<string, string>> texts)
    {
        var expected = Values(before);
        foreach (var (key, value) in texts)
        {
            expected[key] = value.ReplaceLineEndings("\n");
        }

        var now = Values(after);
        return now.Count == expected.Count && expected.All(e => now.TryGetValue(e.Key, out var value) && value == e.Value);

        static Dictionary<string, string> Values(string text) =>
            ResxFiles.ParseText(text).Items.Where(i => i.IsText).DistinctBy(i => i.Key).ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal);
    }

    private static WrittenResx Failed(string text, string error) => new(text, 0, 0, error);

    private static bool IsXml(Rune rune) => rune.Value is '\t' or '\n' or '\r' or (>= 0x20 and not (0xFFFE or 0xFFFF));

    private static string Escape(string text, string newLine) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).ReplaceLineEndings(newLine);

    /// <summary>How the last text of the file is indented, and its value inside it.</summary>
    private static (string Indent, string Unit) Indents(string text, List<int> lines, ResxFiles.Parsed parsed)
    {
        if (parsed.Items.FindLast(i => i.ValueStart is not null) is { } last && Before(last.Start) is { } outer
            && Before(last.ValueStart!.Value) is { } inner && inner.Length > outer.Length && inner.StartsWith(outer, StringComparison.Ordinal))
        {
            return (outer, inner[outer.Length..]);
        }

        return ("  ", "  ");

        string? Before(ResxFiles.Place place) => text[lines[place.Line - 1]..(Offset(lines, place) - 1)] is var start && string.IsNullOrWhiteSpace(start) ? start : null;
    }

    /// <summary>After the > of the tag that starts at <paramref name="open"/>; one inside quotes doesn't count.</summary>
    private static int CloseOfTag(string text, int open)
    {
        var quote = '\0';
        for (var i = open; i < text.Length; i++)
        {
            if (quote != '\0')
            {
                quote = text[i] == quote ? '\0' : quote;
            }
            else if (text[i] is '"' or '\'')
            {
                quote = text[i];
            }
            else if (text[i] == '>')
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private static int Offset(List<int> lines, ResxFiles.Place place) => lines[place.Line - 1] + place.Column - 1;

    /// <summary>Where each line starts, with the line breaks the XML reader counts.</summary>
    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }

    [GeneratedRegex(@"^\s*<\?xml[^>]*?\bencoding\s*=\s*[""']([^""']+)[""']")]
    private static partial Regex Declared();
}
