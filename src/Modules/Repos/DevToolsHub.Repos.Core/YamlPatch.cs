using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <summary>A change that can't be made without risking the rest of the file.</summary>
public sealed class YamlPatchException(string message) : Exception(message);

/// <summary>
/// Changes one value of a YAML text and leaves every other line as it is: comments, blank lines, quotes and order.
/// A path is made of keys (string) and list positions (int). Each change is read back and compared with what it
/// should give, so a file written in a way this doesn't follow is refused instead of damaged.
/// </summary>
public static partial class YamlPatch
{
    /// <summary>Sets the value at <paramref name="path"/>, creating the keys on the way; null removes it.</summary>
    public static string Set(string yaml, IReadOnlyList<object> path, JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        ArgumentNullException.ThrowIfNull(path);
        var before = Read(yaml);
        var after = Applied(before, path, 0, value);
        return JsonNode.DeepEquals(before, after) ? yaml : Checked(yaml, after, lines => lines.Set(before, path, value));
    }

    /// <summary>Adds an item at the end of the list at <paramref name="path"/>, creating the list when it isn't there.</summary>
    public static string Append(string yaml, IReadOnlyList<object> path, JsonNode item)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(item);
        var before = Read(yaml);
        var list = At(before, path) is JsonArray existing ? existing.DeepClone().AsArray() : [];
        list.Add(item.DeepClone());
        var after = Applied(before, path, 0, list);
        return Checked(yaml, after, lines =>
        {
            if (!lines.TryAppend(path, item))
            {
                lines.Set(before, path, list);
            }
        });
    }

    /// <summary>The value at a path, or null.</summary>
    public static JsonNode? At(JsonNode? node, IReadOnlyList<object> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var step in path)
        {
            node = (node, step) switch
            {
                (JsonObject map, string key) => map[key],
                (JsonArray list, int index) when index >= 0 && index < list.Count => list[index],
                _ => null,
            };
        }

        return node;
    }

    /// <summary>A mapping or list as YAML lines, with every text in double quotes ("06:00" and "*" need them).</summary>
    public static string Write(JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return string.Concat(Block(node, 0).Select(l => l + "\n"));
    }

    private static JsonNode? Read(string yaml)
    {
        try
        {
            return Yaml.Parse(yaml);
        }
        catch (Yaml.YamlException ex)
        {
            throw new YamlPatchException(ex.Message);
        }
    }

    private static string Checked(string yaml, JsonNode? expected, Action<Editor> change)
    {
        var editor = new Editor(yaml);
        change(editor);
        var result = editor.ToString();
        JsonNode? read;
        try
        {
            read = Yaml.Parse(result);
        }
        catch (Yaml.YamlException)
        {
            read = null;
        }

        return JsonNode.DeepEquals(read, expected)
            ? result
            : throw new YamlPatchException("This part of the file is written in a way that can't be changed safely here: edit the text instead.");
    }

    private static JsonNode? Applied(JsonNode? node, IReadOnlyList<object> path, int depth, JsonNode? value)
    {
        if (depth == path.Count)
        {
            return value?.DeepClone();
        }

        if (path[depth] is int index)
        {
            var list = node is JsonArray a ? a.DeepClone().AsArray() : throw new YamlPatchException("There is no list there.");
            var changed = Applied(list[index], path, depth + 1, value);
            list.RemoveAt(index);
            if (changed is not null)
            {
                list.Insert(index, changed);
            }

            return list;
        }

        var key = (string)path[depth];
        var map = node is JsonObject o ? o.DeepClone().AsObject() : [];
        var child = Applied(map[key], path, depth + 1, value);
        if (child is null || (value is null && child is JsonObject { Count: 0 }))
        {
            map.Remove(key);
        }
        else
        {
            map[key] = child;
        }

        return map;
    }

    private static string Scalar(JsonNode? node) => node switch
    {
        null => "null",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => Quoted(v.GetValue<string>()),
        JsonObject => "{}",
        JsonArray => "[]",
        _ => node.ToJsonString(),
    };

    private static string Quoted(string text)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in text)
        {
            _ = c switch
            {
                '"' => sb.Append("\\\""),
                '\\' => sb.Append("\\\\"),
                '\n' => sb.Append("\\n"),
                '\t' => sb.Append("\\t"),
                _ when char.IsControl(c) => sb.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture)),
                _ => sb.Append(c),
            };
        }

        return sb.Append('"').ToString();
    }

    private static bool IsBlock(JsonNode? node) => node is JsonObject { Count: > 0 } or JsonArray { Count: > 0 };

    private static List<string> Block(JsonNode? node, int indent)
    {
        var lines = new List<string>();
        switch (node)
        {
            case JsonObject { Count: > 0 } map:
                foreach (var (key, value) in map)
                {
                    lines.AddRange(Entry(key, value, indent));
                }

                break;
            case JsonArray { Count: > 0 } list:
                foreach (var item in list)
                {
                    lines.AddRange(Item(item, indent));
                }

                break;
            default:
                lines.Add(new string(' ', indent) + Scalar(node));
                break;
        }

        return lines;
    }

    private static List<string> Entry(string key, JsonNode? value, int indent)
    {
        var head = new string(' ', indent) + (PlainKey().IsMatch(key) ? key : Quoted(key)) + ":";
        return IsBlock(value) ? [head, .. Block(value, indent + 2)] : [head + " " + Scalar(value)];
    }

    private static List<string> Item(JsonNode? item, int indent)
    {
        var lines = Block(item, indent + 2);
        lines[0] = new string(' ', indent) + "- " + lines[0][(indent + 2)..];
        return lines;
    }

    [GeneratedRegex(@"^[A-Za-z_][\w.-]*$")]
    private static partial Regex PlainKey();

    [GeneratedRegex("""^("(?:[^"\\]|\\.)*"|'(?:[^']|'')*'|[^\s#\[\]{}&*!|>'"%@`,-][^#]*?|-[^\s#][^#]*?)\s*:(?=\s|$)""")]
    private static partial Regex KeyPattern();

    // A plain word that no YAML version reads as something else.
    [GeneratedRegex("^(?!(?:y|n|yes|no|on|off|true|false|null)$)[A-Za-z][A-Za-z-]*$", RegexOptions.IgnoreCase)]
    private static partial Regex PlainWord();

    /// <summary>The lines of the file; a <see cref="Region"/> is a mapping or list inside it.</summary>
    private sealed class Editor
    {
        private readonly List<string> _lines;
        private readonly string _newLine;

        public Editor(string yaml)
        {
            _newLine = yaml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            _lines = [.. yaml.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')];
        }

        /// <summary>Lines [Start, End) whose keys sit at column Indent; the first line may have "- " before its key.</summary>
        private readonly record struct Region(int Start, int End, int Indent);

        private readonly record struct Pair(string Key, int Start, int End, int Colon);

        public override string ToString() => string.Join(_newLine, _lines);

        public void Set(JsonNode? before, IReadOnlyList<object> path, JsonNode? value) => SetIn(Root(), before, path, 0, value);

        public bool TryAppend(IReadOnlyList<object> path, JsonNode item)
        {
            var region = Root();
            for (var i = 0; i < path.Count; i++)
            {
                Region? next;
                if (path[i] is string key)
                {
                    next = Pairs(region).FirstOrDefault(p => p.Key == key) is { Key: not null } pair ? Child(pair) : null;
                }
                else
                {
                    next = Items(region).ElementAtOrDefault((int)path[i]) is { End: > 0 } found ? found : null;
                }

                if (next is null)
                {
                    return false;
                }

                region = next.Value;
            }

            if (!IsItem(region.Start))
            {
                return false;
            }

            var lines = Item(item, region.Indent);

            // Items that have a blank line between them get one here too.
            var items = Items(region);
            if (items.Count > 1 && string.IsNullOrWhiteSpace(_lines[ItemStart(items[1], region) - 1]))
            {
                lines.Insert(0, string.Empty);
            }

            _lines.InsertRange(items[^1].End, lines);
            return true;
        }

        private void SetIn(Region region, JsonNode? node, IReadOnlyList<object> path, int depth, JsonNode? value)
        {
            var last = depth == path.Count - 1;
            if (path[depth] is int index)
            {
                var items = Items(region);
                if (index >= items.Count)
                {
                    throw new YamlPatchException("That list is written in a way that can't be changed here: edit the text instead.");
                }

                if (!last)
                {
                    SetIn(items[index], (node as JsonArray)?[index], path, depth + 1, value);
                    return;
                }

                if (value is not null)
                {
                    throw new YamlPatchException("Items are added and removed, not replaced.");
                }

                // The comment right above an item is about it, and goes with it.
                var start = ItemStart(items[index], region);
                _lines.RemoveRange(start, items[index].End - start);
                while (start < _lines.Count - 1 && start > 0 && _lines[start].Trim().Length == 0 && _lines[start - 1].Trim().Length == 0)
                {
                    _lines.RemoveAt(start);
                }

                return;
            }

            var key = (string)path[depth];
            var pairs = Pairs(region);
            var pair = pairs.FirstOrDefault(p => p.Key == key);
            var child = (node as JsonObject)?[key];
            var target = Applied(child, path, depth + 1, value);
            if (target is null || (value is null && target is JsonObject { Count: 0 }))
            {
                if (pair.Key is not null)
                {
                    Remove(pair, region, pairs);
                }

                return;
            }

            if (pair.Key is null)
            {
                Insert(region, pairs, key, target);
                return;
            }

            // An emptied list ([]) can't be written as a block: the key is written again.
            if (!last && target is not JsonArray { Count: 0 } && Child(pair) is { } inner && IsItem(inner.Start) == path[depth + 1] is int)
            {
                SetIn(inner, child, path, depth + 1, value);
                return;
            }

            Replace(pair, region, target);
        }

        private void Insert(Region region, List<Pair> pairs, string key, JsonNode value)
        {
            if (pairs.Count == 0)
            {
                // An empty file, or one with only comments: after them.
                var end = _lines.Count;
                while (end > 0 && _lines[end - 1].Trim().Length == 0)
                {
                    end--;
                }

                _lines.InsertRange(end, Entry(key, value, region.Indent));
                return;
            }

            _lines.InsertRange(pairs[^1].End, Entry(key, value, region.Indent));
        }

        private void Remove(Pair pair, Region region, List<Pair> pairs)
        {
            if (pair.Start == region.Start && region.Indent > IndentOf(pair.Start))
            {
                // The first key of a list item: the dash moves to the next one.
                var dash = _lines[pair.Start][..region.Indent];
                var next = pairs.FindIndex(p => p.Start > pair.Start);
                if (next < 0)
                {
                    throw new YamlPatchException("The item would be left empty.");
                }

                _lines[pairs[next].Start] = dash + _lines[pairs[next].Start][region.Indent..];
            }

            _lines.RemoveRange(pair.Start, pair.End - pair.Start);
        }

        private void Replace(Pair pair, Region region, JsonNode value)
        {
            var line = _lines[pair.Start];
            var head = line[..(pair.Colon + 1)];
            var rest = line[(pair.Colon + 1)..];
            if (!IsBlock(value))
            {
                var comment = CommentStart(rest);
                var old = rest[..comment].Trim();
                var text = Scalar(value);
                if (value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                {
                    var plain = v.GetValue<string>();
                    if (old.StartsWith('\'') && !plain.Contains('\'', StringComparison.Ordinal))
                    {
                        text = "'" + plain + "'";
                    }
                    else if (old.Length > 0 && !old.StartsWith('"') && PlainWord().IsMatch(plain))
                    {
                        text = plain;
                    }
                }

                _lines.RemoveRange(pair.Start + 1, pair.End - pair.Start - 1);
                _lines[pair.Start] = head + " " + text + (comment < rest.Length ? "  " + rest[comment..] : string.Empty);
                return;
            }

            var block = Entry(pair.Key, value, region.Indent);
            var remark = CommentStart(rest);
            block[0] = head + (remark < rest.Length ? "  " + rest[remark..] : string.Empty);
            _lines.RemoveRange(pair.Start, pair.End - pair.Start);
            _lines.InsertRange(pair.Start, block);
        }

        private Region Root()
        {
            var first = _lines.FindIndex(l => !IsBlankOrComment(l) && !l.StartsWith("---", StringComparison.Ordinal) && !l.StartsWith('%'));
            return first < 0 ? new Region(_lines.Count, _lines.Count, 0) : new Region(first, _lines.Count, IndentOf(first));
        }

        private List<Pair> Pairs(Region region)
        {
            var found = new List<(string Key, int Start, int Colon)>();
            for (var i = region.Start; i < region.End; i++)
            {
                var line = _lines[i];
                if (line.Length <= region.Indent || (i > region.Start && (IsBlankOrComment(line) || IndentOf(i) != region.Indent)))
                {
                    continue;
                }

                if (KeyPattern().Match(line[region.Indent..]) is { Success: true } match)
                {
                    var key = match.Groups[1].Value;
                    found.Add((key[0] is '"' or '\'' ? key[1..^1] : key, i, region.Indent + match.Length - 1));
                }
            }

            return [.. found.Select((f, n) => new Pair(f.Key, f.Start, TrimEnd(f.Start, n + 1 < found.Count ? found[n + 1].Start : region.End, region.Indent), f.Colon))];
        }

        /// <summary>The block on the lines after "key:", or null when the value is on the same line.</summary>
        private Region? Child(Pair pair)
        {
            var rest = _lines[pair.Start][(pair.Colon + 1)..];
            if (rest[..CommentStart(rest)].Trim() is { Length: > 0 } text && !(text.StartsWith('&') && !text.Contains(' ', StringComparison.Ordinal)))
            {
                return null;
            }

            for (var i = pair.Start + 1; i < pair.End; i++)
            {
                if (!IsBlankOrComment(_lines[i]))
                {
                    return new Region(i, pair.End, IndentOf(i));
                }
            }

            return null;
        }

        /// <summary>The items of a list; each region's Indent is the column of the item's content.</summary>
        private List<Region> Items(Region region)
        {
            var starts = new List<int>();
            for (var i = region.Start; i < region.End; i++)
            {
                if (IndentOf(i) == region.Indent && IsItem(i))
                {
                    starts.Add(i);
                }
            }

            var items = new List<Region>();
            for (var n = 0; n < starts.Count; n++)
            {
                var line = _lines[starts[n]];
                var column = region.Indent + 1;
                while (column < line.Length && line[column] == ' ')
                {
                    column++;
                }

                items.Add(new Region(starts[n], TrimEnd(starts[n], n + 1 < starts.Count ? starts[n + 1] : region.End, region.Indent), column));
            }

            return items;
        }

        private int ItemStart(Region item, Region list)
        {
            var start = item.Start;
            while (start > 0 && IndentOf(start - 1) == list.Indent && _lines[start - 1].TrimStart().StartsWith('#'))
            {
                start--;
            }

            return start;
        }

        // Blank lines and comments at the end belong to what comes next, unless the comment is indented inside.
        private int TrimEnd(int start, int end, int indent)
        {
            while (end > start + 1 && (_lines[end - 1].Trim().Length == 0 || (_lines[end - 1].TrimStart().StartsWith('#') && IndentOf(end - 1) <= indent)))
            {
                end--;
            }

            return end;
        }

        private bool IsItem(int line)
        {
            var text = _lines[line].TrimStart(' ');
            return text.StartsWith("- ", StringComparison.Ordinal) || text == "-";
        }

        private int IndentOf(int line) => _lines[line].Length - _lines[line].TrimStart(' ').Length;

        private static bool IsBlankOrComment(string line) => line.Trim().Length == 0 || line.TrimStart().StartsWith('#');

        /// <summary>Where the comment of a value starts (its length when there is none), quotes minded.</summary>
        private static int CommentStart(string text)
        {
            var quote = '\0';
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quote != '\0')
                {
                    if (c == '\\' && quote == '"')
                    {
                        i++;
                    }
                    else if (c == quote)
                    {
                        quote = '\0';
                    }
                }
                else if (c is '"' or '\'' && (i == 0 || text[i - 1] is ' ' or '[' or ',' or '{'))
                {
                    quote = c;
                }
                else if (c == '#' && i > 0 && text[i - 1] is ' ' or '\t')
                {
                    return i;
                }
            }

            return text.Length;
        }
    }
}
