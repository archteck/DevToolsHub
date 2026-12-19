using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>One node a JSONPath query selected: where it is (a normalized path) and its value.</summary>
public sealed record JsonPathHit(string Path, JsonNode? Value)
{
    public string Text => Value?.ToJsonString(JsonPath.Compact) ?? "null";
}

public sealed record JsonPathResult(IReadOnlyList<JsonPathHit> Hits, string? Error = null)
{
    public static JsonPathResult Fail(string error) => new([], error);
}

/// <summary>
/// JSONPath queries (RFC 9535): <c>$.store.book[*].author</c>, <c>$..price</c>, <c>$.a[0,2]</c>, <c>$.a[1:3]</c>,
/// <c>$.a[-1]</c>, and filters such as <c>$.book[?@.price &lt; 10 &amp;&amp; @.isbn]</c> with
/// <c>length()</c>, <c>count()</c>, <c>match()</c> and <c>search()</c>. The older <c>[?(...)]</c> form also works.
/// </summary>
public static class JsonPath
{
    internal static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonDocumentOptions s_json = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Runs <paramref name="path"/> on a JSON text.</summary>
    public static JsonPathResult Query(string json, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new([]);
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: s_json);
        }
        catch (JsonException ex)
        {
            return JsonPathResult.Fail("The JSON isn't valid: " + ex.Message);
        }

        return Query(root, path);
    }

    public static JsonPathResult Query(JsonNode? root, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new([]);
        }

        var text = path.Trim();
        if (text[0] != '$')
        {
            // Be kind: "store.book" and ".store.book" mean $.store.book, "[0]" means $[0].
            text = text[0] is '.' or '[' ? "$" + text : "$." + text;
        }

        try
        {
            var parser = new Parser(text);
            var query = parser.ParseQuery(root: true);
            parser.ExpectEnd();
            var hits = query.Run(new Node("$", root), new Node("$", root));
            return new([.. hits.Select(h => new JsonPathHit(h.Path, h.Value))]);
        }
        catch (JsonPathException ex)
        {
            return JsonPathResult.Fail(ex.Message);
        }
    }

    /// <summary>The selected values as one JSON array, indented.</summary>
    public static string ToJsonArray(IReadOnlyList<JsonPathHit> hits) =>
        new JsonArray([.. hits.Select(h => h.Value?.DeepClone())]).ToJsonString(new JsonSerializerOptions(Compact) { WriteIndented = true });

    private sealed class JsonPathException(string message) : Exception(message);

    private readonly record struct Node(string Path, JsonNode? Value);

    /// <summary>A value in a filter: nothing (a query that found nothing), a JSON value, or a node list.</summary>
    private readonly record struct Value(bool Nothing, JsonNode? Json, IReadOnlyList<Node>? Nodes = null)
    {
        public static readonly Value None = new(true, null);

        public static Value Of(JsonNode? json) => new(false, json);
    }

    private abstract class Segment
    {
        public abstract IEnumerable<Node> Select(Node node, Node root);
    }

    private sealed class PathQuery(bool absolute, List<Segment> segments)
    {
        public bool Absolute { get; } = absolute;

        public List<Segment> Segments { get; } = segments;

        /// <summary>A query of only names and indexes selects at most one node.</summary>
        public bool Singular => Segments.All(s => s is ChildSegment { Selectors: [NameSelector or IndexSelector] });

        public List<Node> Run(Node current, Node root)
        {
            IEnumerable<Node> nodes = [Absolute ? root : current];
            foreach (var segment in Segments)
            {
                var s = segment;
                nodes = nodes.SelectMany(n => s.Select(n, root)).ToList();
            }

            return nodes.ToList();
        }
    }

    private abstract class Selector
    {
        public abstract IEnumerable<Node> Select(Node node, Node root);
    }

    private sealed class ChildSegment(List<Selector> selectors) : Segment
    {
        public List<Selector> Selectors { get; } = selectors;

        public override IEnumerable<Node> Select(Node node, Node root) => Selectors.SelectMany(s => s.Select(node, root));
    }

    private sealed class DescendantSegment(List<Selector> selectors) : Segment
    {
        public override IEnumerable<Node> Select(Node node, Node root)
        {
            foreach (var n in Descendants(node))
            {
                foreach (var selector in selectors)
                {
                    foreach (var hit in selector.Select(n, root))
                    {
                        yield return hit;
                    }
                }
            }
        }

        private static IEnumerable<Node> Descendants(Node node)
        {
            yield return node;
            foreach (var child in Children(node))
            {
                foreach (var d in Descendants(child))
                {
                    yield return d;
                }
            }
        }
    }

    private static IEnumerable<Node> Children(Node node)
    {
        switch (node.Value)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    yield return new Node(node.Path + "[" + QuoteName(key) + "]", value);
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    yield return new Node(node.Path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", array[i]);
                }

                break;
        }
    }

    private static string QuoteName(string name)
    {
        var sb = new StringBuilder("'");
        foreach (var c in name)
        {
            switch (c)
            {
                case '\'': sb.Append("\\'"); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\r': sb.Append("\\r"); break;
                default:
                    if (c < ' ')
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        return sb.Append('\'').ToString();
    }

    private sealed class NameSelector(string name) : Selector
    {
        public override IEnumerable<Node> Select(Node node, Node root)
        {
            if (node.Value is JsonObject obj && obj.TryGetPropertyValue(name, out var value))
            {
                yield return new Node(node.Path + "[" + QuoteName(name) + "]", value);
            }
        }
    }

    private sealed class WildcardSelector : Selector
    {
        public override IEnumerable<Node> Select(Node node, Node root) => Children(node);
    }

    private sealed class IndexSelector(long index) : Selector
    {
        public override IEnumerable<Node> Select(Node node, Node root)
        {
            if (node.Value is JsonArray array)
            {
                var i = index < 0 ? array.Count + index : index;
                if (i >= 0 && i < array.Count)
                {
                    yield return new Node(node.Path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", array[(int)i]);
                }
            }
        }
    }

    private sealed class SliceSelector(long? start, long? end, long step) : Selector
    {
        public override IEnumerable<Node> Select(Node node, Node root)
        {
            if (node.Value is not JsonArray array || step == 0)
            {
                yield break;
            }

            long len = array.Count;
            static long Normalize(long i, long len) => i >= 0 ? i : len + i;
            if (step > 0)
            {
                var lower = Math.Min(Math.Max(Normalize(start ?? 0, len), 0), len);
                var upper = Math.Min(Math.Max(Normalize(end ?? len, len), 0), len);
                for (var i = lower; i < upper; i += step)
                {
                    yield return new Node(node.Path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", array[(int)i]);
                }
            }
            else
            {
                var upper = Math.Min(Math.Max(Normalize(start ?? (len - 1), len), -1), len - 1);
                var lower = Math.Min(Math.Max(end is null ? -1 : Normalize(end.Value, len), -1), len - 1);
                for (var i = upper; i > lower; i += step)
                {
                    yield return new Node(node.Path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", array[(int)i]);
                }
            }
        }
    }

    private sealed class FilterSelector(Expr filter) : Selector
    {
        public override IEnumerable<Node> Select(Node node, Node root) =>
            Children(node).Where(child => filter.Test(child, root));
    }

    private abstract class Expr
    {
        public virtual bool Test(Node current, Node root) => Eval(current, root) switch
        {
            { Nodes: { } nodes } => nodes.Count > 0,
            { Nothing: true } => false,
            { Json: JsonValue v } when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => v.GetValueKind() == JsonValueKind.True,
            _ => true,
        };

        public virtual Value Eval(Node current, Node root) => Value.Of(JsonValue.Create(Test(current, root)));
    }

    private sealed class Literal(JsonNode? json) : Expr
    {
        public override Value Eval(Node current, Node root) => Value.Of(json);
    }

    private sealed class PathExpr(PathQuery query) : Expr
    {
        public PathQuery Query { get; } = query;

        public override bool Test(Node current, Node root) => Query.Run(current, root).Count > 0;

        public override Value Eval(Node current, Node root)
        {
            var nodes = Query.Run(current, root);
            if (Query.Singular)
            {
                return nodes.Count == 1 ? Value.Of(nodes[0].Value) : Value.None;
            }

            return new Value(false, null, nodes);
        }
    }

    private sealed class Not(Expr inner) : Expr
    {
        public override bool Test(Node current, Node root) => !inner.Test(current, root);
    }

    private sealed class Logical(Expr left, Expr right, bool and) : Expr
    {
        public override bool Test(Node current, Node root) =>
            and ? left.Test(current, root) && right.Test(current, root) : left.Test(current, root) || right.Test(current, root);
    }

    private sealed class Comparison(Expr left, string op, Expr right) : Expr
    {
        public override bool Test(Node current, Node root)
        {
            var a = Single(left.Eval(current, root));
            var b = Single(right.Eval(current, root));
            return op switch
            {
                "==" => Equal(a, b),
                "!=" => !Equal(a, b),
                "<" => Less(a, b),
                ">" => Less(b, a),
                "<=" => Less(a, b) || Equal(a, b),
                ">=" => Less(b, a) || Equal(a, b),
                _ => false,
            };
        }

        private static Value Single(Value v) => v.Nodes is { } nodes ? (nodes.Count == 1 ? Value.Of(nodes[0].Value) : Value.None) : v;

        private static bool Equal(Value a, Value b)
        {
            if (a.Nothing || b.Nothing)
            {
                return a.Nothing && b.Nothing;
            }

            if (Number(a.Json) is { } x && Number(b.Json) is { } y)
            {
                return x == y;
            }

            return JsonNode.DeepEquals(a.Json, b.Json);
        }

        private static bool Less(Value a, Value b)
        {
            if (a.Nothing || b.Nothing)
            {
                return false;
            }

            if (Number(a.Json) is { } x && Number(b.Json) is { } y)
            {
                return x < y;
            }

            return a.Json is JsonValue va && b.Json is JsonValue vb
                   && va.GetValueKind() == JsonValueKind.String && vb.GetValueKind() == JsonValueKind.String
                   && string.CompareOrdinal(va.GetValue<string>(), vb.GetValue<string>()) < 0;
        }
    }

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number)
        {
            return null;
        }

        return v.TryGetValue<double>(out var d) ? d
            : v.TryGetValue<int>(out var i) ? i
            : v.TryGetValue<long>(out var l) ? l
            : v.TryGetValue<decimal>(out var m) ? (double)m
            : double.Parse(v.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    private sealed class Function(string name, List<Expr> args) : Expr
    {
        public override bool Test(Node current, Node root) => name switch
        {
            "match" or "search" => Regex(current, root, name == "match"),
            _ => base.Test(current, root),
        };

        public override Value Eval(Node current, Node root)
        {
            switch (name)
            {
                case "length":
                {
                    var v = args[0].Eval(current, root);
                    v = v.Nodes is { } nodes ? (nodes.Count == 1 ? Value.Of(nodes[0].Value) : Value.None) : v;
                    return v.Nothing ? Value.None : v.Json switch
                    {
                        JsonObject o => Value.Of(o.Count),
                        JsonArray a => Value.Of(a.Count),
                        _ when Text(v.Json) is { } s => Value.Of(new StringInfo(s).LengthInTextElements),
                        _ => Value.None,
                    };
                }

                case "count":
                {
                    var v = args[0].Eval(current, root);
                    return Value.Of(v.Nodes?.Count ?? (v.Nothing ? 0 : 1));
                }

                case "value":
                {
                    var v = args[0].Eval(current, root);
                    return v.Nodes is { } nodes ? (nodes.Count == 1 ? Value.Of(nodes[0].Value) : Value.None) : v;
                }

                default:
                    return base.Eval(current, root);
            }
        }

        private bool Regex(Node current, Node root, bool whole)
        {
            var input = args[0].Eval(current, root);
            var pattern = args[1].Eval(current, root);
            var s = input.Nodes is { Count: 1 } a ? Text(a[0].Value) : Text(input.Json);
            var p = pattern.Nodes is { Count: 1 } b ? Text(b[0].Value) : Text(pattern.Json);
            if (s is null || p is null)
            {
                return false;
            }

            try
            {
                return System.Text.RegularExpressions.Regex.IsMatch(s, whole ? "^(?:" + p + ")$" : p, RegexOptions.None, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }
    }

    private sealed class Parser(string text)
    {
        private int _i;

        public void ExpectEnd()
        {
            SkipSpaces();
            if (_i < text.Length)
            {
                throw Fail($"unexpected '{text[_i]}'");
            }
        }

        private JsonPathException Fail(string message) => new($"Position {_i + 1}: {message}.");

        private void SkipSpaces()
        {
            while (_i < text.Length && char.IsWhiteSpace(text[_i]))
            {
                _i++;
            }
        }

        private bool Take(string token)
        {
            if (string.CompareOrdinal(text, _i, token, 0, token.Length) == 0)
            {
                _i += token.Length;
                return true;
            }

            return false;
        }

        public PathQuery ParseQuery(bool root)
        {
            var absolute = true;
            if (Take("$"))
            {
                absolute = true;
            }
            else if (!root && Take("@"))
            {
                absolute = false;
            }
            else
            {
                throw Fail("a query starts with $ (or @ inside a filter)");
            }

            var segments = new List<Segment>();
            while (_i < text.Length)
            {
                var save = _i;
                SkipSpaces();
                if (_i < text.Length && text[_i] == '[')
                {
                    segments.Add(new ChildSegment(ParseBracket()));
                }
                else if (Take(".."))
                {
                    if (_i < text.Length && text[_i] == '[')
                    {
                        segments.Add(new DescendantSegment(ParseBracket()));
                    }
                    else
                    {
                        segments.Add(new DescendantSegment([ParseDotName()]));
                    }
                }
                else if (Take("."))
                {
                    segments.Add(new ChildSegment([ParseDotName()]));
                }
                else
                {
                    _i = save;
                    break;
                }
            }

            return new PathQuery(absolute, segments);
        }

        private Selector ParseDotName()
        {
            if (Take("*"))
            {
                return new WildcardSelector();
            }

            var start = _i;
            while (_i < text.Length && (char.IsLetterOrDigit(text[_i]) || text[_i] is '_' or '-' || text[_i] > 0x7f))
            {
                _i++;
            }

            if (_i == start)
            {
                throw Fail("a name or * is missing after the dot");
            }

            return new NameSelector(text[start.._i]);
        }

        private List<Selector> ParseBracket()
        {
            _i++; // [
            var selectors = new List<Selector>();
            while (true)
            {
                SkipSpaces();
                selectors.Add(ParseSelector());
                SkipSpaces();
                if (Take(","))
                {
                    continue;
                }

                if (Take("]"))
                {
                    return selectors;
                }

                throw Fail("expected , or ]");
            }
        }

        private Selector ParseSelector()
        {
            if (_i >= text.Length)
            {
                throw Fail("the [ is never closed");
            }

            var c = text[_i];
            if (c is '\'' or '"')
            {
                return new NameSelector(ParseString());
            }

            if (c == '*')
            {
                _i++;
                return new WildcardSelector();
            }

            if (c == '?')
            {
                _i++;
                SkipSpaces();
                var legacy = _i < text.Length && text[_i] == '(' && LegacyFilter();
                var expr = ParseOr();
                if (legacy)
                {
                    SkipSpaces();
                    if (!Take(")"))
                    {
                        throw Fail("expected ) to end the filter");
                    }
                }

                return new FilterSelector(expr);
            }

            // An index or a slice.
            long? start = ParseIntOrNull();
            SkipSpaces();
            if (!Take(":"))
            {
                return start is { } index ? new IndexSelector(index) : throw Fail("expected a name in quotes, a number, a slice, * or a ?filter");
            }

            SkipSpaces();
            var end = ParseIntOrNull();
            SkipSpaces();
            long step = 1;
            if (Take(":"))
            {
                SkipSpaces();
                step = ParseIntOrNull() ?? 1;
            }

            return new SliceSelector(start, end, step);
        }

        /// <summary>Is the "(" the old "?(...)" wrapper rather than a parenthesized part of the expression?</summary>
        private bool LegacyFilter()
        {
            var depth = 0;
            for (var j = _i; j < text.Length; j++)
            {
                if (text[j] is '\'' or '"')
                {
                    var quote = text[j];
                    for (j++; j < text.Length && text[j] != quote; j++)
                    {
                        if (text[j] == '\\')
                        {
                            j++;
                        }
                    }
                }
                else if (text[j] == '(')
                {
                    depth++;
                }
                else if (text[j] == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        // The wrapper closes right before the bracket ends.
                        var k = j + 1;
                        while (k < text.Length && char.IsWhiteSpace(text[k]))
                        {
                            k++;
                        }

                        if (k < text.Length && text[k] is ']' or ',')
                        {
                            _i++;
                            return true;
                        }

                        return false;
                    }
                }
            }

            return false;
        }

        private long? ParseIntOrNull()
        {
            var start = _i;
            if (_i < text.Length && text[_i] == '-')
            {
                _i++;
            }

            while (_i < text.Length && char.IsAsciiDigit(text[_i]))
            {
                _i++;
            }

            if (_i == start || (_i == start + 1 && text[start] == '-'))
            {
                _i = start;
                return null;
            }

            return long.TryParse(text.AsSpan(start, _i - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
                ? n
                : throw Fail("the number is too big");
        }

        private string ParseString()
        {
            var quote = text[_i++];
            var sb = new StringBuilder();
            while (_i < text.Length && text[_i] != quote)
            {
                if (text[_i] == '\\' && _i + 1 < text.Length)
                {
                    var e = text[_i + 1];
                    _i += 2;
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u' when _i + 4 <= text.Length && int.TryParse(text.AsSpan(_i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                            sb.Append((char)code);
                            _i += 4;
                            break;
                        default: sb.Append(e); break;
                    }

                    continue;
                }

                sb.Append(text[_i++]);
            }

            if (_i >= text.Length)
            {
                throw Fail("the quoted name never ends");
            }

            _i++;
            return sb.ToString();
        }

        private Expr ParseOr()
        {
            var left = ParseAnd();
            while (true)
            {
                SkipSpaces();
                if (!Take("||"))
                {
                    return left;
                }

                left = new Logical(left, ParseAnd(), and: false);
            }
        }

        private Expr ParseAnd()
        {
            var left = ParseUnary();
            while (true)
            {
                SkipSpaces();
                if (!Take("&&"))
                {
                    return left;
                }

                left = new Logical(left, ParseUnary(), and: true);
            }
        }

        private Expr ParseUnary()
        {
            SkipSpaces();
            if (_i < text.Length && text[_i] == '!' && !(_i + 1 < text.Length && text[_i + 1] == '='))
            {
                _i++;
                return new Not(ParseUnary());
            }

            var left = ParsePrimary();
            SkipSpaces();
            foreach (var op in (string[])["==", "!=", "<=", ">=", "<", ">"])
            {
                if (Take(op))
                {
                    var right = ParsePrimary();
                    return new Comparison(left, op, right);
                }
            }

            return left;
        }

        private Expr ParsePrimary()
        {
            SkipSpaces();
            if (_i >= text.Length)
            {
                throw Fail("the filter ends too early");
            }

            var c = text[_i];
            if (c == '(')
            {
                _i++;
                var inner = ParseOr();
                SkipSpaces();
                return Take(")") ? inner : throw Fail("expected )");
            }

            if (c is '$' or '@')
            {
                return new PathExpr(ParseQuery(root: false));
            }

            if (c is '\'' or '"')
            {
                return new Literal(JsonValue.Create(ParseString()));
            }

            if (c == '-' || char.IsAsciiDigit(c))
            {
                var start = _i;
                _i++;
                while (_i < text.Length && (char.IsAsciiDigit(text[_i]) || text[_i] is '.' or 'e' or 'E' or '+' or '-'))
                {
                    _i++;
                }

                var number = text[start.._i];
                return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    ? new Literal(JsonValue.Create(d))
                    : throw Fail($"'{number}' isn't a number");
            }

            if (Take("true"))
            {
                return new Literal(JsonValue.Create(true));
            }

            if (Take("false"))
            {
                return new Literal(JsonValue.Create(false));
            }

            if (Take("null"))
            {
                return new Literal(null);
            }

            var nameStart = _i;
            while (_i < text.Length && (char.IsAsciiLetterLower(text[_i]) || text[_i] == '_'))
            {
                _i++;
            }

            var name = text[nameStart.._i];
            SkipSpaces();
            if (name.Length > 0 && Take("("))
            {
                var args = new List<Expr>();
                SkipSpaces();
                if (!Take(")"))
                {
                    while (true)
                    {
                        args.Add(ParseOr());
                        SkipSpaces();
                        if (Take(","))
                        {
                            continue;
                        }

                        if (Take(")"))
                        {
                            break;
                        }

                        throw Fail("expected , or ) in the function call");
                    }
                }

                var expected = name switch
                {
                    "length" or "count" or "value" => 1,
                    "match" or "search" => 2,
                    _ => throw Fail($"unknown function {name}() (there are length, count, match, search and value)"),
                };
                return args.Count == expected ? new Function(name, args) : throw Fail($"{name}() takes {expected} argument{(expected == 1 ? string.Empty : "s")}");
            }

            _i = nameStart;
            throw Fail("expected @, $, a literal or a function in the filter");
        }
    }
}
