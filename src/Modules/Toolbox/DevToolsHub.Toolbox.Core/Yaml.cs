using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>
/// YAML to JSON and back, written here so the hub needs no YAML package. It reads what config files,
/// pipelines and OpenAPI documents use: block and flow collections, the quoting styles, literal and
/// folded block scalars, comments, anchors and aliases (with &lt;&lt; merges) and several documents.
/// Plain values follow the YAML 1.2 core schema: <c>yes</c> and <c>no</c> stay text.
/// </summary>
public static partial class Yaml
{
    private static readonly JsonDocumentOptions s_json = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions s_write = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The YAML as JSON. Several documents become a JSON array of them.</summary>
    public static TextResult ToJson(string yaml, int indent = 2)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return new(string.Empty);
        }

        try
        {
            var docs = ParseDocuments(yaml);
            if (docs.Count == 0)
            {
                return new("null");
            }

            var node = docs.Count == 1 ? docs[0] : new JsonArray([.. docs]);
            if (node is null)
            {
                return new("null");
            }

            var options = new JsonSerializerOptions(s_write) { WriteIndented = indent > 0, IndentSize = Math.Max(1, indent) };
            return new(node.ToJsonString(options));
        }
        catch (YamlException ex)
        {
            return TextResult.Fail(ex.Message);
        }
    }

    /// <summary>The documents of a YAML text, each as a JSON node (null for an empty document).</summary>
    public static IReadOnlyList<JsonNode?> ParseDocuments(string yaml) => new Parser(yaml).Documents();

    /// <summary>The first document of a YAML text as a JSON node.</summary>
    public static JsonNode? Parse(string yaml)
    {
        var docs = ParseDocuments(yaml);
        return docs.Count == 0 ? null : docs[0];
    }

    /// <summary>JSON (comments and trailing commas allowed) as YAML.</summary>
    public static TextResult FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new(string.Empty);
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json, documentOptions: s_json);
        }
        catch (JsonException ex)
        {
            return TextResult.Fail("Not valid JSON: " + ex.Message);
        }

        return new(Write(node));
    }

    /// <summary>A JSON node written as block YAML, ending with a new line.</summary>
    public static string Write(JsonNode? node)
    {
        var sb = new StringBuilder();
        switch (node)
        {
            case JsonObject { Count: > 0 } obj:
                WriteObject(sb, obj, 0);
                break;
            case JsonArray { Count: > 0 } array:
                WriteArray(sb, array, 0);
                break;
            default:
                sb.Append(Scalar(node, 0)).Append('\n');
                break;
        }

        return sb.ToString();
    }

    private static void WriteObject(StringBuilder sb, JsonObject obj, int indent)
    {
        var first = true;
        foreach (var (key, value) in obj)
        {
            if (!first)
            {
                sb.Append(' ', indent);
            }

            first = false;
            sb.Append(Key(key)).Append(':');
            WriteValue(sb, value, indent, inSequence: false);
        }
    }

    private static void WriteArray(StringBuilder sb, JsonArray array, int indent)
    {
        var first = true;
        foreach (var item in array)
        {
            if (!first)
            {
                sb.Append(' ', indent);
            }

            first = false;
            sb.Append('-');
            WriteValue(sb, item, indent, inSequence: true);
        }
    }

    /// <summary>Writes what follows "key:" or "-": nested blocks start on the next line, or on the same one in a sequence.</summary>
    private static void WriteValue(StringBuilder sb, JsonNode? value, int indent, bool inSequence)
    {
        switch (value)
        {
            case JsonObject { Count: > 0 } child when inSequence:
                sb.Append(' ');
                WriteObject(sb, child, indent + 2);
                break;
            case JsonObject { Count: > 0 } child:
                sb.Append('\n').Append(' ', indent + 2);
                WriteObject(sb, child, indent + 2);
                break;
            case JsonArray { Count: > 0 } child when inSequence:
                sb.Append(' ');
                WriteArray(sb, child, indent + 2);
                break;
            case JsonArray { Count: > 0 } child:
                // A sequence may sit at the key's own indentation; indent it anyway, it reads better.
                sb.Append('\n').Append(' ', indent + 2);
                WriteArray(sb, child, indent + 2);
                break;
            default:
                sb.Append(' ').Append(Scalar(value, indent + 2)).Append('\n');
                break;
        }
    }

    private static string Key(string key) => NeedsQuotes(key) ? Quote(key) : key;

    private static string Scalar(JsonNode? node, int indent)
    {
        switch (node)
        {
            case null:
                return "null";
            case JsonObject:
                return "{}";
            case JsonArray:
                return "[]";
        }

        var value = node.AsValue();
        if (value.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
        {
            return value.ToJsonString();
        }

        var text = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
        if (text.Contains('\n', StringComparison.Ordinal) && CanBeLiteral(text))
        {
            return Literal(text, indent);
        }

        return NeedsQuotes(text) ? Quote(text) : text;
    }

    /// <summary>A literal block keeps every line as it is, when no line would confuse it.</summary>
    private static bool CanBeLiteral(string text) =>
        !text.Any(c => char.IsControl(c) && c is not '\n')
        && !text.Split('\n').Any(l => l.EndsWith(' ') || l.EndsWith('\t'))
        && text.TrimEnd('\n').Length > 0
        && text[0] is not ' ' and not '\n';

    private static string Literal(string text, int indent)
    {
        var chomp = text.EndsWith("\n\n", StringComparison.Ordinal) ? "+" : text.EndsWith('\n') ? string.Empty : "-";
        var body = text.EndsWith('\n') ? text[..^1] : text;
        if (chomp == "+")
        {
            body = text[..^1];
        }

        var sb = new StringBuilder("|").Append(chomp);
        foreach (var line in body.Split('\n'))
        {
            sb.Append('\n');
            if (line.Length > 0)
            {
                sb.Append(' ', indent).Append(line);
            }
        }

        return sb.ToString();
    }

    private static bool NeedsQuotes(string text)
    {
        if (text.Length == 0 || text != text.Trim() || ResolvesToNonString(text))
        {
            return true;
        }

        if ("-?:,[]{}#&*!|>'\"%@`".Contains(text[0], StringComparison.Ordinal) && !(text.Length > 1 && text[0] is '-' or '?' or ':' && text[1] != ' ' && !"-?:".Contains(text, StringComparison.Ordinal)))
        {
            return true;
        }

        return text.Contains(": ", StringComparison.Ordinal) || text.Contains(" #", StringComparison.Ordinal) || text.EndsWith(':')
               || text.Any(c => char.IsControl(c)) || text is "---" or "...";
    }

    private static bool ResolvesToNonString(string text)
    {
        var resolved = Resolve(text);
        return resolved is not JsonValue v || v.GetValueKind() != JsonValueKind.String
               || text is ".inf" or "-.inf" or "+.inf" or ".Inf" or ".INF" or ".nan" or ".NaN" or ".NAN" or "y" or "n" or "yes" or "no" or "on" or "off"
                   or "Yes" or "No" or "On" or "Off" or "YES" or "NO" or "ON" or "OFF";
    }

    private static string Quote(string text)
    {
        if (!text.Any(c => char.IsControl(c)) && !text.Contains('\\', StringComparison.Ordinal) && !text.Contains('\'', StringComparison.Ordinal))
        {
            return "'" + text + "'";
        }

        var sb = new StringBuilder("\"");
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (char.IsControl(c))
                    {
                        sb.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.Append('"').ToString();
    }

    /// <summary>A plain (unquoted) scalar resolved by the YAML 1.2 core schema.</summary>
    internal static JsonNode? Resolve(string text)
    {
        switch (text)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return null;
            case "true" or "True" or "TRUE":
                return JsonValue.Create(true);
            case "false" or "False" or "FALSE":
                return JsonValue.Create(false);
        }

        if (JsonNumber().IsMatch(text))
        {
            return JsonNode.Parse(text);
        }

        if (IntNumber().IsMatch(text) && decimal.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole))
        {
            return JsonValue.Create(whole);
        }

        if (text.StartsWith("0x", StringComparison.Ordinal) && long.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
        {
            return JsonValue.Create(hex);
        }

        if (text.StartsWith("0o", StringComparison.Ordinal) && text.Length > 2 && text[2..].All(c => c is >= '0' and <= '7'))
        {
            return JsonValue.Create(text[2..].Aggregate(0L, (n, c) => (n * 8) + (c - '0')));
        }

        if (FloatNumber().IsMatch(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
        {
            return JsonValue.Create(real);
        }

        return JsonValue.Create(text);
    }

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][-+]?[0-9]+)?$")]
    private static partial Regex JsonNumber();

    [GeneratedRegex(@"^[-+]?[0-9]+$")]
    private static partial Regex IntNumber();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$")]
    private static partial Regex FloatNumber();

    /// <summary>A YAML text that can't be read, with the line it stopped at.</summary>
    public sealed class YamlException(string message) : Exception(message);

    private sealed class Parser
    {
        private readonly List<Line> _lines = [];
        private readonly Dictionary<string, JsonNode?> _anchors = new(StringComparer.Ordinal);
        private int _pos;

        public Parser(string yaml)
        {
            var raw = yaml.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimStart('\uFEFF').Split('\n');
            for (var i = 0; i < raw.Length; i++)
            {
                var text = raw[i];
                var indent = 0;
                while (indent < text.Length && text[indent] == ' ')
                {
                    indent++;
                }

                _lines.Add(new Line(i + 1, indent, text[indent..], text));
            }
        }

        public List<JsonNode?> Documents()
        {
            var docs = new List<JsonNode?>();
            var started = false;
            while (true)
            {
                SkipBlank();
                while (_pos < _lines.Count && _lines[_pos].Text.StartsWith('%'))
                {
                    _pos++;
                    SkipBlank();
                }

                if (_pos >= _lines.Count)
                {
                    break;
                }

                var line = _lines[_pos];
                var explicitStart = false;
                if (line.Indent == 0 && IsMarker(line.Text, "---"))
                {
                    explicitStart = true;
                    var rest = StripComment(line.Text[3..]).Trim();
                    if (rest.Length == 0)
                    {
                        _pos++;
                    }
                    else
                    {
                        _lines[_pos] = line with { Indent = line.Raw.IndexOf(rest, 3, StringComparison.Ordinal), Text = rest };
                    }
                }
                else if (line.Indent == 0 && IsMarker(line.Text, "..."))
                {
                    _pos++;
                    continue;
                }

                _anchors.Clear();
                var node = ParseBlock(-1, allowSequenceAtParent: false);
                SkipBlank();
                if (_pos < _lines.Count && !AtDocumentMarker())
                {
                    throw Error(_lines[_pos], "unexpected content (check the indentation)");
                }

                if (node is not null || explicitStart || !started)
                {
                    docs.Add(node);
                }

                started = true;
            }

            return docs;
        }

        private static bool IsMarker(string text, string marker) =>
            text.StartsWith(marker, StringComparison.Ordinal) && (text.Length == 3 || text[3] is ' ' or '\t');

        private bool AtDocumentMarker() =>
            _pos < _lines.Count && _lines[_pos].Indent == 0 && (IsMarker(_lines[_pos].Text, "---") || IsMarker(_lines[_pos].Text, "..."));

        private static bool IsBlank(Line line)
        {
            var t = line.Text.TrimStart('\t');
            return t.Length == 0 || t[0] == '#';
        }

        private void SkipBlank()
        {
            while (_pos < _lines.Count && IsBlank(_lines[_pos]))
            {
                _pos++;
            }
        }

        private static YamlException Error(Line line, string message) => new($"Line {line.Number}: {message}.");

        /// <summary>The node that starts at the next line indented more than <paramref name="parent"/>.</summary>
        private JsonNode? ParseBlock(int parent, bool allowSequenceAtParent)
        {
            SkipBlank();
            if (_pos >= _lines.Count || AtDocumentMarker())
            {
                return null;
            }

            var line = _lines[_pos];
            if (line.Text.StartsWith('\t'))
            {
                throw Error(line, "tabs can't be used for indentation");
            }

            if (line.Indent <= parent && !(allowSequenceAtParent && line.Indent == parent && IsSequenceItem(line.Text)))
            {
                return null;
            }

            if (IsSequenceItem(line.Text))
            {
                return ParseSequence(line.Indent);
            }

            if (FindMappingColon(line.Text) >= 0 || line.Text.StartsWith("? ", StringComparison.Ordinal))
            {
                return ParseMapping(line.Indent);
            }

            // A scalar or a flow collection on its own.
            return ParseInline(line.Text, line.Indent - 1, line);
        }

        private static bool IsSequenceItem(string text) => text.Length > 0 && text[0] == '-' && (text.Length == 1 || text[1] is ' ' or '\t');

        private JsonArray ParseSequence(int indent)
        {
            var array = new JsonArray();
            while (true)
            {
                SkipBlank();
                if (_pos >= _lines.Count || AtDocumentMarker())
                {
                    break;
                }

                var line = _lines[_pos];
                if (line.Indent < indent)
                {
                    break;
                }

                if (line.Indent > indent)
                {
                    throw Error(line, "this line is indented more than the list items around it");
                }

                if (!IsSequenceItem(line.Text))
                {
                    if (FindMappingColon(line.Text) >= 0)
                    {
                        break; // "key:" followed by a list at the key's own indentation, then the next key.
                    }

                    throw Error(line, "expected a list item (- ...)");
                }

                var rest = line.Text[1..].TrimStart(' ', '\t');
                var commentless = StripComment(rest).Trim();
                if (commentless.Length == 0)
                {
                    _pos++;
                    array.Add(ParseBlock(indent, allowSequenceAtParent: false));
                    continue;
                }

                // "- key: value" or "- - item": read the rest as if it were its own line at that column.
                var column = indent + (line.Text.Length - rest.Length);
                _lines[_pos] = line with { Indent = column, Text = rest };
                array.Add(ParseItem(indent, column));
            }

            return array;
        }

        /// <summary>The value of a list item whose content starts on the dash's line, at <paramref name="column"/>.</summary>
        private JsonNode? ParseItem(int indent, int column)
        {
            var line = _lines[_pos];
            var (props, body) = SplitProperties(line.Text);
            if ((props.Anchor is not null || props.Tag is not null) && StripComment(body).Trim().Length == 0)
            {
                // "- &anchor" with the item's content on the next lines.
                _pos++;
                var nested = ParseBlock(indent, allowSequenceAtParent: false);
                if (props.Anchor is not null)
                {
                    _anchors[props.Anchor] = nested;
                }

                return nested;
            }

            if (props.Anchor is not null && body.Length > 0 && (IsSequenceItem(body) || FindMappingColon(body) >= 0))
            {
                // "- &a key: value": the anchor belongs to the mapping.
                var bodyColumn = column + (line.Text.Length - body.Length);
                _lines[_pos] = line with { Indent = bodyColumn, Text = body };
                JsonNode node = IsSequenceItem(body) ? ParseSequence(bodyColumn) : ParseMapping(bodyColumn);
                _anchors[props.Anchor] = node;
                return node;
            }

            if (IsSequenceItem(line.Text))
            {
                return ParseSequence(column);
            }

            if (FindMappingColon(line.Text) >= 0 || line.Text.StartsWith("? ", StringComparison.Ordinal))
            {
                return ParseMapping(column);
            }

            return ParseInline(line.Text, indent, line);
        }

        private JsonObject ParseMapping(int indent)
        {
            var obj = new JsonObject();
            while (true)
            {
                SkipBlank();
                if (_pos >= _lines.Count || AtDocumentMarker())
                {
                    break;
                }

                var line = _lines[_pos];
                if (line.Indent < indent)
                {
                    break;
                }

                if (line.Indent > indent)
                {
                    throw Error(line, "this line is indented more than the keys around it");
                }

                if (line.Text.StartsWith("? ", StringComparison.Ordinal))
                {
                    throw Error(line, "complex keys (? ...) aren't supported");
                }

                var colon = FindMappingColon(line.Text);
                if (colon < 0)
                {
                    throw Error(line, IsSequenceItem(line.Text) ? "a list item where a key was expected" : "expected key: value");
                }

                var key = KeyText(line.Text[..colon].TrimEnd(), line);
                var rest = line.Text[(colon + 1)..].TrimStart(' ', '\t');
                JsonNode? value;
                if (StripComment(rest).Trim().Length == 0)
                {
                    _pos++;
                    value = ParseBlock(indent, allowSequenceAtParent: true);
                }
                else
                {
                    value = ParseValueAfterKey(rest, indent, line);
                }

                if (key == "<<")
                {
                    Merge(obj, value, line);
                }
                else
                {
                    obj[key] = value;
                }
            }

            return obj;
        }

        private JsonNode? ParseValueAfterKey(string rest, int indent, Line line)
        {
            var (props, body) = SplitProperties(rest);
            if ((props.Anchor is not null || props.Tag is not null) && StripComment(body).Trim().Length == 0)
            {
                // "key: &anchor" with the mapping or list on the next lines.
                _pos++;
                var nested = ParseBlock(indent, allowSequenceAtParent: true);
                if (props.Anchor is not null)
                {
                    _anchors[props.Anchor] = nested;
                }

                return nested;
            }

            return ParseInline(rest, indent, line);
        }

        private static void Merge(JsonObject target, JsonNode? source, Line line)
        {
            switch (source)
            {
                case JsonObject map:
                    foreach (var (k, v) in map)
                    {
                        if (!target.ContainsKey(k))
                        {
                            target[k] = v?.DeepClone();
                        }
                    }

                    break;
                case JsonArray list:
                    foreach (var item in list)
                    {
                        Merge(target, item, line);
                    }

                    break;
                default:
                    throw Error(line, "<< needs a mapping or a list of mappings");
            }
        }

        private string KeyText(string key, Line line)
        {
            var (props, body) = SplitProperties(key);
            if (body.StartsWith('"') || body.StartsWith('\''))
            {
                var end = 0;
                var text = ReadQuoted(body, ref end, line);
                return text;
            }

            if (body.StartsWith('*') && _anchors.TryGetValue(body[1..], out var alias))
            {
                return alias is JsonValue v ? v.ToString() : body;
            }

            _ = props;
            return body;
        }

        /// <summary>
        /// The colon that ends the key of a "key: value" line, or -1. It must be followed by a space or
        /// the end of the line, and be outside quotes and brackets.
        /// </summary>
        private static int FindMappingColon(string text)
        {
            if (text.Length == 0 || text[0] is '#' or '[' or '{' || IsSequenceItem(text))
            {
                return -1;
            }

            var i = 0;
            if (text[0] is '"' or '\'')
            {
                var quote = text[0];
                i = 1;
                while (i < text.Length)
                {
                    if (text[i] == quote)
                    {
                        if (quote == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }

                        break;
                    }

                    i += text[i] == '\\' && quote == '"' ? 2 : 1;
                }

                i++;
                while (i < text.Length && text[i] is ' ' or '\t')
                {
                    i++;
                }

                return i < text.Length && text[i] == ':' && (i + 1 == text.Length || text[i + 1] is ' ' or '\t') ? i : -1;
            }

            for (; i < text.Length; i++)
            {
                if (text[i] == '#' && i > 0 && text[i - 1] is ' ' or '\t')
                {
                    return -1;
                }

                if (text[i] == ':' && (i + 1 == text.Length || text[i + 1] is ' ' or '\t'))
                {
                    return i;
                }
            }

            return -1;
        }

        private static (Properties Props, string Body) SplitProperties(string text)
        {
            string? anchor = null;
            string? tag = null;
            var body = text;
            while (body.Length > 0 && body[0] is '&' or '!')
            {
                var end = body.IndexOfAny([' ', '\t']);
                var token = end < 0 ? body : body[..end];
                if (body[0] == '&')
                {
                    anchor = token[1..];
                }
                else
                {
                    tag = token;
                }

                body = end < 0 ? string.Empty : body[end..].TrimStart(' ', '\t');
            }

            return (new Properties(anchor, tag), body);
        }

        /// <summary>
        /// A value that starts on <paramref name="line"/> (after "key:" or "-"): a scalar, a block scalar,
        /// a quoted string or a flow collection, any of which may continue on more indented lines.
        /// </summary>
        private JsonNode? ParseInline(string text, int parent, Line line)
        {
            var (props, body) = SplitProperties(text);
            JsonNode? node;
            if (body.StartsWith('*'))
            {
                var name = StripComment(body[1..]).Trim();
                if (!_anchors.TryGetValue(name, out var target))
                {
                    throw Error(line, $"unknown alias *{name}");
                }

                _pos++;
                node = target?.DeepClone();
            }
            else if (body.StartsWith('|') || body.StartsWith('>'))
            {
                node = JsonValue.Create(ReadBlockScalar(body, parent, line));
            }
            else if (body.StartsWith('[') || body.StartsWith('{'))
            {
                node = ReadFlow(body, line);
            }
            else if (body.StartsWith('"') || body.StartsWith('\''))
            {
                node = JsonValue.Create(ReadQuotedLines(body, line));
            }
            else
            {
                var plain = ReadPlain(body, parent);
                node = props.Tag is "!!str" or "!str" ? JsonValue.Create(plain) : Resolve(plain);
            }

            if (props.Tag is "!!str" && node is JsonValue v && v.GetValueKind() != JsonValueKind.String)
            {
                node = JsonValue.Create(v.ToJsonString());
            }

            if (props.Anchor is not null)
            {
                _anchors[props.Anchor] = node;
            }

            return node;
        }

        private string ReadPlain(string first, int parent)
        {
            var sb = new StringBuilder(StripComment(first).Trim());
            _pos++;
            if (first.Contains(" #", StringComparison.Ordinal))
            {
                return sb.ToString();
            }

            // Continuation lines are indented more than the parent; blank lines in between become new lines.
            var blanks = 0;
            while (_pos < _lines.Count)
            {
                var line = _lines[_pos];
                if (line.Text.Trim().Length == 0)
                {
                    blanks++;
                    _pos++;
                    continue;
                }

                if (line.Indent <= parent || line.Text.StartsWith('#') || AtDocumentMarker() || FindMappingColon(line.Text) >= 0)
                {
                    break;
                }

                sb.Append(blanks > 0 ? new string('\n', blanks) : " ").Append(StripComment(line.Text).Trim());
                blanks = 0;
                _pos++;
                if (line.Text.Contains(" #", StringComparison.Ordinal))
                {
                    break;
                }
            }

            _pos -= blanks; // Trailing blank lines are left for the caller.

            return sb.ToString();
        }

        private string ReadBlockScalar(string header, int parent, Line line)
        {
            var folded = header[0] == '>';
            var chomp = ' ';
            var explicitIndent = 0;
            foreach (var c in StripComment(header[1..]).Trim())
            {
                if (c is '-' or '+')
                {
                    chomp = c;
                }
                else if (c is >= '1' and <= '9')
                {
                    explicitIndent = c - '0';
                }
                else
                {
                    throw Error(line, $"unexpected '{c}' after {header[0]}");
                }
            }

            _pos++;
            var baseIndent = Math.Max(parent, 0);
            var contentIndent = explicitIndent > 0 ? baseIndent + explicitIndent : -1;
            var lines = new List<string>();
            while (_pos < _lines.Count)
            {
                var raw = _lines[_pos].Raw;
                var indent = _lines[_pos].Indent;
                var blank = raw.Trim().Length == 0;
                if (!blank)
                {
                    if (contentIndent < 0)
                    {
                        if (indent <= parent)
                        {
                            break;
                        }

                        contentIndent = indent;
                    }

                    if (indent < contentIndent)
                    {
                        break;
                    }
                }

                lines.Add(blank ? (raw.Length > contentIndent && contentIndent >= 0 ? raw[contentIndent..] : string.Empty) : raw[contentIndent..]);
                _pos++;
            }

            // Trailing blank lines are kept only with "+".
            var trailing = 0;
            while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
                trailing++;
            }

            string text;
            if (!folded)
            {
                text = string.Join('\n', lines);
            }
            else
            {
                var sb = new StringBuilder();
                for (var i = 0; i < lines.Count; i++)
                {
                    var current = lines[i];
                    if (current.Length == 0)
                    {
                        sb.Append('\n');
                        continue;
                    }

                    if (i > 0)
                    {
                        var previous = lines[i - 1];
                        if (previous.Length > 0)
                        {
                            sb.Append(current.StartsWith(' ') || previous.StartsWith(' ') ? '\n' : ' ');
                        }
                    }

                    sb.Append(current);
                }

                text = sb.ToString();
            }

            if (lines.Count == 0)
            {
                return chomp == '+' ? new string('\n', trailing) : string.Empty;
            }

            return chomp switch
            {
                '-' => text,
                '+' => text + new string('\n', trailing + 1),
                _ => text + "\n",
            };
        }

        /// <summary>A quoted scalar that may go on over several lines; the line breaks fold into spaces.</summary>
        private string ReadQuotedLines(string first, Line line)
        {
            var quote = first[0];
            var buffer = new StringBuilder(first);
            var start = _pos;
            while (!IsClosed(buffer.ToString(), quote))
            {
                _pos++;
                if (_pos >= _lines.Count)
                {
                    throw Error(line, "this quoted text never ends");
                }

                buffer.Append('\n').Append(_lines[_pos].Text.Trim());
            }

            _pos++;
            var text = FoldQuotedNewLines(buffer.ToString(), quote);
            var end = 0;
            var value = ReadQuoted(text, ref end, _lines[start]);
            var after = StripComment(text[end..]).Trim();
            if (after.Length > 0)
            {
                throw Error(line, $"unexpected text after the quoted value: {after}");
            }

            return value;
        }

        private static string FoldQuotedNewLines(string text, char quote)
        {
            if (!text.Contains('\n', StringComparison.Ordinal))
            {
                return text;
            }

            // One line break is a space; each empty line is a line break. "\" before a break joins lines in "...".
            var parts = text.Split('\n');
            var sb = new StringBuilder(parts[0].TrimEnd());
            var pendingBreaks = 0;
            for (var i = 1; i < parts.Length; i++)
            {
                if (parts[i].Length == 0)
                {
                    pendingBreaks++;
                    continue;
                }

                if (quote == '"' && sb.Length > 0 && sb[^1] == '\\' && (sb.Length < 2 || sb[^2] != '\\'))
                {
                    sb.Length--;
                }
                else
                {
                    sb.Append(pendingBreaks > 0 ? (quote == '"' ? string.Concat(Enumerable.Repeat("\\n", pendingBreaks)) : new string('\n', pendingBreaks)) : " ");
                }

                pendingBreaks = 0;
                sb.Append(parts[i]);
            }

            return sb.ToString();
        }

        private static bool IsClosed(string text, char quote)
        {
            for (var i = 1; i < text.Length; i++)
            {
                if (quote == '"' && text[i] == '\\')
                {
                    i++;
                    continue;
                }

                if (text[i] == quote)
                {
                    if (quote == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
                    {
                        i++;
                        continue;
                    }

                    return true;
                }
            }

            return false;
        }

        private static string ReadQuoted(string text, ref int index, Line line)
        {
            var quote = text[index];
            var sb = new StringBuilder();
            var i = index + 1;
            while (true)
            {
                if (i >= text.Length)
                {
                    throw Error(line, "this quoted text never ends");
                }

                var c = text[i];
                if (c == quote)
                {
                    if (quote == '\'' && i + 1 < text.Length && text[i + 1] == '\'')
                    {
                        sb.Append('\'');
                        i += 2;
                        continue;
                    }

                    index = i + 1;
                    return sb.ToString();
                }

                if (quote == '"' && c == '\\')
                {
                    if (i + 1 >= text.Length)
                    {
                        throw Error(line, "a \\ at the end of the text");
                    }

                    var e = text[i + 1];
                    i += 2;
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't' or '\t': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case '0': sb.Append('\0'); break;
                        case 'a': sb.Append('\a'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'e': sb.Append('\u001b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'v': sb.Append('\v'); break;
                        case ' ': sb.Append(' '); break;
                        case '/': sb.Append('/'); break;
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case 'N': sb.Append('\u0085'); break;
                        case '_': sb.Append('\u00a0'); break;
                        case 'L': sb.Append('\u2028'); break;
                        case 'P': sb.Append('\u2029'); break;
                        case 'x': sb.Append(Hex(text, ref i, 2, line)); break;
                        case 'u': sb.Append(Hex(text, ref i, 4, line)); break;
                        case 'U': sb.Append(Hex(text, ref i, 8, line)); break;
                        default: throw Error(line, $"unknown escape \\{e}");
                    }

                    continue;
                }

                sb.Append(c);
                i++;
            }
        }

        private static string Hex(string text, ref int i, int digits, Line line)
        {
            if (i + digits > text.Length || !int.TryParse(text.AsSpan(i, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                throw Error(line, "a broken \\x, \\u or \\U escape");
            }

            i += digits;
            return char.ConvertFromUtf32(code);
        }

        /// <summary>A flow collection ([...] or {...}), which may span lines until its brackets close.</summary>
        private JsonNode? ReadFlow(string first, Line line)
        {
            var buffer = new StringBuilder(StripComment(first));
            while (!FlowClosed(buffer.ToString()))
            {
                _pos++;
                if (_pos >= _lines.Count)
                {
                    throw Error(line, "this [ or { is never closed");
                }

                buffer.Append(' ').Append(StripComment(_lines[_pos].Text).Trim());
            }

            _pos++;
            var text = buffer.ToString();
            var index = 0;
            var node = ParseFlowValue(text, ref index, line);
            SkipSpaces(text, ref index);
            if (index < text.Length)
            {
                throw Error(line, $"unexpected text after the closing bracket: {text[index..]}");
            }

            return node;
        }

        private static bool FlowClosed(string text)
        {
            var depth = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is '"' or '\'')
                {
                    var quote = c;
                    for (i++; i < text.Length && text[i] != quote; i++)
                    {
                        if (quote == '"' && text[i] == '\\')
                        {
                            i++;
                        }
                    }
                }
                else if (c is '[' or '{')
                {
                    depth++;
                }
                else if (c is ']' or '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private JsonNode? ParseFlowValue(string text, ref int i, Line line)
        {
            SkipSpaces(text, ref i);
            if (i >= text.Length)
            {
                throw Error(line, "a value is missing");
            }

            var start = i;
            while (i < text.Length && text[i] is '&' or '!')
            {
                while (i < text.Length && text[i] is not ' ' and not ',' and not ']' and not '}')
                {
                    i++;
                }

                SkipSpaces(text, ref i);
            }

            var (props, _) = SplitProperties(text[start..i]);
            JsonNode? node;
            switch (text[i])
            {
                case '[':
                {
                    var array = new JsonArray();
                    i++;
                    while (true)
                    {
                        SkipSpaces(text, ref i);
                        if (i < text.Length && text[i] == ']')
                        {
                            i++;
                            break;
                        }

                        var item = ParseFlowValue(text, ref i, line);
                        SkipSpaces(text, ref i);
                        if (i < text.Length && text[i] == ':')
                        {
                            // [a: b] is a list holding one single-pair mapping.
                            i++;
                            var value = ParseFlowValue(text, ref i, line);
                            item = new JsonObject { [item?.ToString() ?? "null"] = value };
                            SkipSpaces(text, ref i);
                        }

                        array.Add(item);
                        if (i < text.Length && text[i] == ',')
                        {
                            i++;
                            continue;
                        }

                        if (i < text.Length && text[i] == ']')
                        {
                            i++;
                            break;
                        }

                        throw Error(line, "expected , or ] in a [...] list");
                    }

                    node = array;
                    break;
                }

                case '{':
                {
                    var obj = new JsonObject();
                    i++;
                    while (true)
                    {
                        SkipSpaces(text, ref i);
                        if (i < text.Length && text[i] == '}')
                        {
                            i++;
                            break;
                        }

                        var key = FlowKey(text, ref i, line);
                        SkipSpaces(text, ref i);
                        JsonNode? value = null;
                        if (i < text.Length && text[i] == ':')
                        {
                            i++;
                            SkipSpaces(text, ref i);
                            if (i < text.Length && text[i] is not ',' and not '}')
                            {
                                value = ParseFlowValue(text, ref i, line);
                            }
                        }

                        if (key == "<<")
                        {
                            Merge(obj, value, line);
                        }
                        else
                        {
                            obj[key] = value;
                        }

                        SkipSpaces(text, ref i);
                        if (i < text.Length && text[i] == ',')
                        {
                            i++;
                            continue;
                        }

                        if (i < text.Length && text[i] == '}')
                        {
                            i++;
                            break;
                        }

                        throw Error(line, "expected , or } in a {...} mapping");
                    }

                    node = obj;
                    break;
                }

                case '"' or '\'':
                    node = JsonValue.Create(ReadQuoted(text, ref i, line));
                    break;
                case '*':
                {
                    var end = i + 1;
                    while (end < text.Length && text[end] is not ',' and not ']' and not '}' and not ' ')
                    {
                        end++;
                    }

                    var name = text[(i + 1)..end];
                    i = end;
                    node = _anchors.TryGetValue(name, out var target) ? target?.DeepClone() : throw Error(line, $"unknown alias *{name}");
                    break;
                }

                default:
                {
                    var end = i;
                    while (end < text.Length && text[end] is not ',' and not ']' and not '}'
                           && !(text[end] == ':' && (end + 1 == text.Length || text[end + 1] is ' ' or ',' or ']' or '}')))
                    {
                        end++;
                    }

                    var plain = text[i..end].Trim();
                    i = end;
                    node = props.Tag is "!!str" ? JsonValue.Create(plain) : Resolve(plain);
                    break;
                }
            }

            if (props.Anchor is not null)
            {
                _anchors[props.Anchor] = node;
            }

            return node;
        }

        private static string FlowKey(string text, ref int i, Line line)
        {
            if (text[i] is '"' or '\'')
            {
                return ReadQuoted(text, ref i, line);
            }

            var end = i;
            while (end < text.Length && text[end] is not ',' and not '}' && !(text[end] == ':' && (end + 1 == text.Length || text[end + 1] is ' ' or ',' or '}' or '"')))
            {
                end++;
            }

            var key = text[i..end].Trim();
            i = end;
            return key;
        }

        private static void SkipSpaces(string text, ref int i)
        {
            while (i < text.Length && text[i] is ' ' or '\t')
            {
                i++;
            }
        }

        /// <summary>The text without a trailing "# comment" (a # after a space, outside quotes).</summary>
        private static string StripComment(string text)
        {
            char quote = '\0';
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

                    continue;
                }

                if (c is '"' or '\'' && (i == 0 || text[i - 1] is ' ' or '\t' or '[' or '{' or ',' or ':'))
                {
                    quote = c;
                }
                else if (c == '#' && (i == 0 || text[i - 1] is ' ' or '\t'))
                {
                    return text[..i].TrimEnd();
                }
            }

            return text;
        }

        private readonly record struct Line(int Number, int Indent, string Text, string Raw);

        private readonly record struct Properties(string? Anchor, string? Tag);
    }

    /// <summary>The kind of the root of a parsed document, for summaries ("a mapping of 4 keys").</summary>
    public static string Describe(JsonNode? node) => node switch
    {
        JsonObject o => $"a mapping of {o.Count} key{(o.Count == 1 ? string.Empty : "s")}",
        JsonArray a => $"a list of {a.Count} item{(a.Count == 1 ? string.Empty : "s")}",
        null => "null",
        _ => "a single value",
    };

    /// <summary>Formats a node for JSON output, like the JSON formatter does.</summary>
    internal static string ToJsonText(JsonNode? node) => node?.ToJsonString(s_write) ?? "null";
}
