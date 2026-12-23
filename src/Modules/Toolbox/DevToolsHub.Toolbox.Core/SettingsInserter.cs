using System.Text;
using System.Text.Json;

namespace DevToolsHub.Toolbox.Core;

/// <param name="Text">The file with the keys in it.</param>
/// <param name="Added">The keys that went in.</param>
/// <param name="Skipped">The keys with no place in the file: it has a value, or a list, where they need a section.</param>
public sealed record InsertedSettings(string Text, IReadOnlyList<string> Added, IReadOnlyList<string> Skipped, string? Error = null);

/// <summary>
/// Puts keys without a value in an appsettings file, inside the sections it already has. Only adds text: comments, order,
/// indentation and line endings stay as they are.
/// </summary>
public static class SettingsInserter
{
    private sealed record Member(string Name, int Start, int End, Section? Section);

    /// <param name="Open">Where its { is.</param>
    /// <param name="Close">Where its } is.</param>
    private sealed record Section(int Open, List<Member> Members)
    {
        public int Close { get; set; }

        public Member? Find(string name) => Members.FindLast(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="text">The file; null or empty for a new one.</param>
    /// <param name="keys">Full keys, such as Section:Key.</param>
    public static InsertedSettings Add(string? text, IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (string.IsNullOrWhiteSpace(text))
        {
            text = "{" + Environment.NewLine + "}" + Environment.NewLine;
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        Section root;
        try
        {
            root = Read(bytes);
        }
        catch (JsonException ex)
        {
            return new InsertedSettings(text, [], [], ex.Message);
        }

        var added = new List<string>();
        var skipped = new List<string>();
        var bySection = new Dictionary<Section, List<string>>();
        foreach (var key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var parts = key.Split(':', StringSplitOptions.RemoveEmptyEntries);
            var section = root;
            var depth = 0;
            Member? member = null;
            while (depth < parts.Length && (member = section.Find(parts[depth])) is { Section: { } inner })
            {
                section = inner;
                depth++;
            }

            // Found to the end, or a value stands where a section is needed.
            if (depth == parts.Length || member is not null)
            {
                skipped.Add(key);
                continue;
            }

            added.Add(key);
            if (!bySection.TryGetValue(section, out var list))
            {
                bySection[section] = list = [];
            }

            list.Add(string.Join(':', parts[depth..]));
        }

        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var unit = IndentUnit(bytes, root);
        var result = new List<byte>(bytes);

        // From the end, so the places before stay right.
        foreach (var (section, missing) in bySection.OrderByDescending(s => s.Key.Close))
        {
            Insert(result, bytes, section, missing, unit, newLine);
        }

        return new InsertedSettings(Encoding.UTF8.GetString([.. result]), added, skipped);
    }

    private static void Insert(List<byte> result, byte[] bytes, Section section, List<string> missing, string unit, string newLine)
    {
        var last = section.Members.Count > 0 ? section.Members[^1] : null;
        var outer = LineIndent(bytes, section.Open, out _);
        var indent = last is not null && LineIndent(bytes, last.Start, out var alone) is { } own && alone ? own : outer + unit;
        var block = newLine + string.Join(newLine, Block(missing).Select(l => indent + Reindent(l, unit)));

        // After the last thing in the section, a comment included; what is left before the } stays.
        var end = section.Close;
        while (end > section.Open + 1 && IsSpace(bytes[end - 1]))
        {
            end--;
        }

        if (!bytes.AsSpan(end, section.Close - end).Contains((byte)'\n'))
        {
            result.RemoveRange(end, section.Close - end);
            block += newLine + outer;
        }

        result.InsertRange(end, Encoding.UTF8.GetBytes(block));
        if (last is not null && !HasComma(bytes, last.End, section.Close))
        {
            result.Insert(last.End, (byte)',');
        }
    }

    /// <summary>The keys as the lines inside a JSON object, two spaces for each level.</summary>
    private static IEnumerable<string> Block(List<string> keys)
    {
        var root = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            var parts = key.Split(':');
            var current = root;
            foreach (var part in parts[..^1])
            {
                if (current.GetValueOrDefault(part) is not Dictionary<string, object?> child)
                {
                    current[part] = child = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                }

                current = child;
            }

            // A section already there wins over a key that is only its name.
            current.TryAdd(parts[^1], null);
        }

        return Lines(root, 0);
    }

    private static IEnumerable<string> Lines(Dictionary<string, object?> section, int depth)
    {
        var pad = new string(' ', depth * 2);
        var left = section.Count;
        foreach (var (name, value) in section)
        {
            var comma = --left > 0 ? "," : string.Empty;
            var start = $"{pad}\"{JsonEncodedText.Encode(name, System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\": ";
            if (value is not Dictionary<string, object?> inner)
            {
                yield return start + "\"\"" + comma;
            }
            else if (IsList(inner))
            {
                yield return start + "[";
                var items = inner.OrderBy(i => int.Parse(i.Key, System.Globalization.CultureInfo.InvariantCulture)).ToList();
                for (var i = 0; i < items.Count; i++)
                {
                    var after = i < items.Count - 1 ? "," : string.Empty;
                    if (items[i].Value is Dictionary<string, object?> item)
                    {
                        yield return pad + "  {";
                        foreach (var line in Lines(item, depth + 2))
                        {
                            yield return line;
                        }

                        yield return pad + "  }" + after;
                    }
                    else
                    {
                        yield return pad + "  \"\"" + after;
                    }
                }

                yield return pad + "]" + comma;
            }
            else
            {
                yield return start + "{";
                foreach (var line in Lines(inner, depth + 1))
                {
                    yield return line;
                }

                yield return pad + "}" + comma;
            }
        }
    }

    private static bool IsList(Dictionary<string, object?> section) =>
        Enumerable.Range(0, section.Count).All(i => section.ContainsKey(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static string Reindent(string line, string unit)
    {
        var spaces = line.Length - line.TrimStart(' ').Length;
        return string.Concat(Enumerable.Repeat(unit, spaces / 2)) + line[spaces..];
    }

    private static Section Read(byte[] bytes)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("The file isn't a JSON object.");
        }

        var root = ReadSection(ref reader);

        // Anything after the } is an error, said here.
        while (reader.Read())
        {
        }

        return root;
    }

    private static Section ReadSection(ref Utf8JsonReader reader)
    {
        var section = new Section((int)reader.TokenStartIndex, []);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString()!;
            var start = (int)reader.TokenStartIndex;
            reader.Read();
            Section? inner = null;
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                inner = ReadSection(ref reader);
            }
            else
            {
                reader.Skip();
            }

            section.Members.Add(new Member(name, start, (int)reader.BytesConsumed, inner));
        }

        section.Close = (int)reader.TokenStartIndex;
        return section;
    }

    /// <summary>A comma between a value and the }, outside the comments.</summary>
    private static bool HasComma(byte[] bytes, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            if (bytes[i] == ',')
            {
                return true;
            }

            if (bytes[i] == '/' && i + 1 < to)
            {
                var rest = bytes.AsSpan(i + 2, to - i - 2);
                var length = bytes[i + 1] == '/' ? rest.IndexOf((byte)'\n') : rest.IndexOf("*/"u8) is var end and >= 0 ? end + 1 : -1;
                if (length < 0)
                {
                    return false;
                }

                i += length + 2;
            }
        }

        return false;
    }

    /// <summary>One level of indentation, as the file has it: from its first key on a line of its own.</summary>
    private static string IndentUnit(byte[] bytes, Section root)
    {
        foreach (var member in root.Members)
        {
            if (LineIndent(bytes, member.Start, out var alone) is { Length: > 0 } indent && alone)
            {
                return indent;
            }
        }

        return "  ";
    }

    /// <param name="alone">Nothing but spaces before it in its line.</param>
    private static string LineIndent(byte[] bytes, int position, out bool alone)
    {
        var start = position;
        while (start > 0 && bytes[start - 1] != '\n')
        {
            start--;
        }

        var end = start;
        while (end < position && bytes[end] is (byte)' ' or (byte)'\t')
        {
            end++;
        }

        alone = end >= position;
        return Encoding.UTF8.GetString(bytes, start, Math.Min(end, position) - start);
    }

    private static bool IsSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}
