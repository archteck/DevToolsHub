using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public enum TableCellKind
{
    /// <summary>The row doesn't have the property.</summary>
    Missing,
    Null,
    Text,
    Number,
    Boolean,

    /// <summary>A list, kept as JSON.</summary>
    Json,
}

public readonly record struct TableCell(TableCellKind Kind, string Text)
{
    public static TableCell Missing { get; } = new(TableCellKind.Missing, string.Empty);
}

/// <summary>Rows and columns, whatever they were read from.</summary>
public sealed record TableData(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<TableCell>> Rows);

/// <summary>A list inside a JSON text that can be a table: its path and how many items it has.</summary>
public sealed record JsonTableList(string Path, int Count)
{
    public override string ToString() => $"{(Path.Length == 0 ? "(root)" : Path)} · {Count:N0}";
}

public sealed record JsonTableResult(TableData? Table, IReadOnlyList<JsonTableList> Lists, string? Error = null);

/// <summary>How a table becomes JSON.</summary>
public sealed record TableToJsonOptions(bool HasHeader = true, bool ReadValues = true, bool Nest = true);

public sealed record TableToJsonResult(string Json, TableData? Table, char Delimiter, string? Error = null);

/// <summary>
/// A JSON list as a table and back. Objects inside a row become columns with dots in the name
/// (<c>customer.name</c>), and columns with dots become objects again.
/// </summary>
public static partial class JsonTable
{
    private const int MaxDepth = 32;

    private static readonly JsonDocumentOptions s_read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions s_write = new(JsonPath.Compact) { WriteIndented = true };

    public static bool LooksLikeJson(string? text) => (text ?? string.Empty).AsSpan().TrimStart() is ['{' or '[', ..];

    /// <summary>The text of a file: UTF-8 or what its first bytes say; otherwise Windows-1252, which Excel still writes in a CSV.</summary>
    public static string Decode(byte[] file)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(file), new UTF8Encoding(false, throwOnInvalidBytes: true));
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return (CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1).GetString(file);
        }
    }

    // ---------------------------------------------------------------- JSON to table

    /// <summary>Reads the list at <paramref name="path"/>, or the longest one when there is no path.</summary>
    public static JsonTableResult FromJson(string json, string? path = null)
    {
        try
        {
            var root = JsonNode.Parse(json, documentOptions: s_read);
            var found = new List<(string Path, JsonArray List)>();
            FindLists(root, string.Empty, 0, found);
            var lists = found.Select(f => new JsonTableList(f.Path, f.List.Count)).ToList();
            var picked = found.Find(f => f.Path == path).List ?? (found.Count > 0 ? found.MaxBy(f => f.List.Count).List : null);
            IReadOnlyList<JsonNode?> items = picked is not null ? [.. picked] : [root];
            return items.Count == 0 ? new(null, lists, "The list is empty.") : new(ToTable(items), lists);
        }
        catch (JsonException)
        {
            return new(null, [], JsonTool.Format(json).Error ?? "The JSON isn't valid.");
        }
        catch (ArgumentException)
        {
            return new(null, [], "An object has the same property twice.");
        }
    }

    /// <summary>The lists a table can show: the root, or the ones in the objects of the root (never a list inside a list).</summary>
    private static void FindLists(JsonNode? node, string path, int depth, List<(string Path, JsonArray List)> found)
    {
        if (node is JsonArray array)
        {
            found.Add((path, array));
        }
        else if (node is JsonObject obj && depth < MaxDepth)
        {
            foreach (var (name, value) in obj)
            {
                FindLists(value, Join(path, name), depth + 1, found);
            }
        }
    }

    private static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;

    private static TableData ToTable(IReadOnlyList<JsonNode?> items)
    {
        var columns = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var read = new List<Dictionary<int, TableCell>>(items.Count);
        foreach (var item in items)
        {
            var row = new Dictionary<int, TableCell>();
            switch (item)
            {
                case JsonObject obj:
                    AddObject(obj, string.Empty, 0, row);
                    break;
                case JsonArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        Add(row, $"column{i + 1}", array[i], 0);
                    }

                    break;
                default:
                    Add(row, "value", item, 0);
                    break;
            }

            read.Add(row);
        }

        return new(columns, [.. read.Select(row => (IReadOnlyList<TableCell>)[.. columns.Select((_, i) => row.GetValueOrDefault(i, TableCell.Missing))])]);

        void AddObject(JsonObject obj, string path, int depth, Dictionary<int, TableCell> row)
        {
            foreach (var (name, value) in obj)
            {
                Add(row, Join(path, name), value, depth);
            }
        }

        void Add(Dictionary<int, TableCell> row, string name, JsonNode? value, int depth)
        {
            if (value is JsonObject { Count: > 0 } inside && depth < MaxDepth)
            {
                AddObject(inside, name, depth + 1, row);
                return;
            }

            if (!index.TryGetValue(name, out var column))
            {
                index[name] = column = columns.Count;
                columns.Add(name);
            }

            row[column] = CellOf(value);
        }
    }

    private static TableCell CellOf(JsonNode? value) => value?.GetValueKind() switch
    {
        null or JsonValueKind.Null => new(TableCellKind.Null, string.Empty),
        JsonValueKind.String => new(TableCellKind.Text, value.GetValue<string>()),
        JsonValueKind.Number => new(TableCellKind.Number, value.ToJsonString()),
        JsonValueKind.True => new(TableCellKind.Boolean, "true"),
        JsonValueKind.False => new(TableCellKind.Boolean, "false"),
        _ => new(TableCellKind.Json, value.ToJsonString(JsonPath.Compact)),
    };

    // ---------------------------------------------------------------- table to CSV and Excel

    /// <summary>CSV as RFC 4180 has it: commas, and numbers with a dot.</summary>
    public static string ToCsv(TableData table) => Write(table, ',', null);

    /// <summary>
    /// What Excel takes from the clipboard: tabs, and numbers as this computer writes them. With a Portuguese Windows,
    /// 12.5 would be read as the 12th of May.
    /// </summary>
    public static string ToExcel(TableData table, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return Write(table, '\t', culture);
    }

    /// <summary>A CSV that Excel opens in columns with a double click on this computer: its own separators.</summary>
    public static string ToLocalCsv(TableData table, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return Write(table, LocalDelimiter(culture), culture);
    }

    /// <summary>The separator Excel expects in a CSV: a semicolon where the comma is for decimals.</summary>
    public static char LocalDelimiter(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return culture.NumberFormat.NumberDecimalSeparator == "," ? ';' : ',';
    }

    private static string Write(TableData table, char delimiter, CultureInfo? excel)
    {
        ArgumentNullException.ThrowIfNull(table);
        var sb = new StringBuilder();
        Line(table.Columns.Select(c => new TableCell(TableCellKind.Text, c)));
        foreach (var row in table.Rows)
        {
            Line(row);
        }

        return sb.ToString();

        void Line(IEnumerable<TableCell> cells)
        {
            var first = true;
            foreach (var cell in cells)
            {
                if (!first)
                {
                    sb.Append(delimiter);
                }

                first = false;
                var text = cell.Text;
                if (excel is not null)
                {
                    text = cell.Kind == TableCellKind.Number ? text.Replace(".", excel.NumberFormat.NumberDecimalSeparator, StringComparison.Ordinal)
                        : cell.Kind == TableCellKind.Text && IsFormula(text) ? "'" + text
                        : text;
                }

                sb.Append(text.AsSpan().ContainsAny(delimiter, '"', '\n') || text.Contains('\r', StringComparison.Ordinal)
                    ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
                    : text);
            }

            sb.Append("\r\n");
        }
    }

    /// <summary>Text from an API that Excel would run as a formula; a phone (+351...) or a negative number isn't one.</summary>
    private static bool IsFormula(string text) =>
        text.Length > 1 && text[0] is '=' or '@' or '+' or '-' && !PhoneOrNumber().IsMatch(text);

    // ---------------------------------------------------------------- table to JSON

    /// <summary>The separator of a table in text, or null when it doesn't look like one.</summary>
    public static char? FindDelimiter(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // The one that cuts the first rows in the same number of cells, the most cells first.
        var best = (Delimiter: (char?)null, Cells: 1, Same: false);
        foreach (var delimiter in (char[])['\t', ';', ',', '|'])
        {
            var rows = Parse(text, delimiter, 20).Rows;
            if (rows.Count == 0 || rows[0].Count < 2)
            {
                continue;
            }

            var same = rows.TrueForAll(r => r.Count == rows[0].Count);
            if ((same && !best.Same) || (same == best.Same && rows[0].Count > best.Cells))
            {
                best = (delimiter, rows[0].Count, same);
            }
        }

        return best.Delimiter;
    }

    /// <summary>True for lines that are clearly a table, for "paste anything": cells copied from Excel, or a CSV with a header.</summary>
    public static bool Looks(string text)
    {
        if (FindDelimiter(text) is not { } delimiter || delimiter == '|')
        {
            return false;
        }

        var rows = Parse(text, delimiter, 20).Rows;
        return rows.Count > 1 && rows[0].Count >= (delimiter == '\t' ? 2 : 3)
               && rows.TrueForAll(r => r.Count == rows[0].Count)
               && rows[0].TrueForAll(c => c.Trim().Length is > 0 and <= 60)
               && rows[0].Distinct(StringComparer.OrdinalIgnoreCase).Count() == rows[0].Count
               && (delimiter == '\t' || rows[0].TrueForAll(c => !c.StartsWith(' ')));
    }

    /// <summary>Turns cells copied from Excel, or a CSV, into a JSON list.</summary>
    public static TableToJsonResult ToJson(string text, TableToJsonOptions options, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(culture);
        var delimiter = FindDelimiter(text) ?? '\t'; // One column has no separator.
        var (rows, unclosed) = Parse(text, delimiter, int.MaxValue);
        if (unclosed is { } line)
        {
            return new(string.Empty, null, delimiter, $"Line {line}: a quote opens there and never closes.");
        }

        if (rows.Count == 0)
        {
            return new(string.Empty, null, delimiter);
        }

        var width = rows.Max(r => r.Count);
        var names = Names(options.HasHeader ? rows[0] : [], width);
        var body = rows.Skip(options.HasHeader ? 1 : 0).Where(r => r.Exists(c => !string.IsNullOrWhiteSpace(c))).ToList();

        // 12,50 is a number where the comma is for decimals, unless commas are what separates the cells.
        var comma = delimiter != ',' && culture.NumberFormat.NumberDecimalSeparator == "," && body.Exists(r => r.Exists(c => CommaDecimal().IsMatch(c)));
        var nest = options.Nest && CanNest(names);
        var array = new JsonArray();
        var cells = new List<IReadOnlyList<TableCell>>(body.Count);
        foreach (var row in body)
        {
            var obj = new JsonObject();
            var shown = new TableCell[width];
            for (var i = 0; i < width; i++)
            {
                var value = i < row.Count ? ValueOf(row[i], options.ReadValues, comma) : null;
                shown[i] = CellOf(value);
                Put(obj, names[i], value, nest);
            }

            array.Add(obj);
            cells.Add(shown);
        }

        return new(array.ToJsonString(s_write), new TableData(names, cells), delimiter);
    }

    private static void Put(JsonObject obj, string name, JsonNode? value, bool nest)
    {
        if (nest)
        {
            var parts = name.Split('.');
            foreach (var part in parts[..^1])
            {
                if (obj[part] is not JsonObject inside)
                {
                    obj[part] = inside = [];
                }

                obj = inside;
            }

            name = parts[^1];
        }

        obj[name] = value;
    }

    /// <summary>False when a name with dots goes through one that is a value (<c>author</c> and <c>author.name</c>), or has nothing between two.</summary>
    private static bool CanNest(IReadOnlyList<string> names)
    {
        var all = names.ToHashSet(StringComparer.Ordinal);
        foreach (var name in names.Where(n => n.Contains('.', StringComparison.Ordinal)))
        {
            if (name.Split('.').Any(string.IsNullOrWhiteSpace))
            {
                return false;
            }

            for (var dot = name.IndexOf('.', StringComparison.Ordinal); dot > 0; dot = name.IndexOf('.', dot + 1))
            {
                if (all.Contains(name[..dot]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static List<string> Names(List<string> header, int width)
    {
        var names = new List<string>(width);
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < width; i++)
        {
            var name = i < header.Count ? header[i].Trim() : string.Empty;
            name = name.Length == 0 ? $"column{i + 1}" : name;
            var unique = name;
            for (var n = 2; !used.Add(unique); n++)
            {
                unique = name + n.ToString(CultureInfo.InvariantCulture);
            }

            names.Add(unique);
        }

        return names;
    }

    private static JsonNode? ValueOf(string text, bool readValues, bool comma)
    {
        if (!readValues)
        {
            return text;
        }

        var value = text.Trim();
        if (value.Length == 0)
        {
            return null;
        }

        if (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return value.Length == 4;
        }

        // 007, +351..., codes like 12E4 and numbers too long to keep every digit stay text.
        var number = comma ? value.Replace(',', '.') : value;
        if ((!comma || !value.Contains('.', StringComparison.Ordinal)) && Number().IsMatch(number) && number.Count(char.IsAsciiDigit) <= 18)
        {
            return JsonNode.Parse(number);
        }

        if (value[0] is '[' or '{')
        {
            try
            {
                var json = JsonNode.Parse(value);
                _ = (json as JsonObject)?.Count; // A name twice only shows when the object is used.
                return json;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                // Text that starts like JSON.
            }
        }

        return text;
    }

    /// <summary>Every row of a table in text, as its cells were written.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> ReadCells(string text, char delimiter)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Parse(text, delimiter, int.MaxValue).Rows;
    }

    /// <summary>Reads cells with RFC 4180 quotes, which Excel uses in the clipboard too. Empty lines are left out.</summary>
    private static (List<List<string>> Rows, int? Unclosed) Parse(string text, char delimiter, int max)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var wasQuoted = false;
        int line = 1, opened = 0;
        for (var i = 0; i < text.Length && rows.Count < max; i++)
        {
            var c = text[i];
            if (c == '\n')
            {
                line++;
            }

            if (quoted)
            {
                if (c != '"')
                {
                    cell.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"' && cell.Length == 0 && !wasQuoted)
            {
                quoted = wasQuoted = true;
                opened = line;
            }
            else if (c == delimiter)
            {
                EndCell();
            }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    continue;
                }

                EndRow();
            }
            else
            {
                cell.Append(c);
            }
        }

        if (rows.Count < max && (cell.Length > 0 || row.Count > 0 || wasQuoted))
        {
            EndRow();
        }

        return (rows, quoted && rows.Count < max ? opened : null);

        void EndCell()
        {
            row.Add(cell.ToString());
            cell.Clear();
            wasQuoted = false;
        }

        void EndRow()
        {
            var isEmpty = row.Count == 0 && cell.Length == 0 && !wasQuoted;
            EndCell();
            if (!isEmpty)
            {
                rows.Add(row);
            }

            row = [];
        }
    }

    [GeneratedRegex(@"^-?(0|[1-9]\d*)(\.\d+)?([eE][+-]\d+)?$")]
    private static partial Regex Number();

    [GeneratedRegex(@"^\s*-?\d+,\d+\s*$")]
    private static partial Regex CommaDecimal();

    [GeneratedRegex(@"^[+-][\d\s().,-]+$")]
    private static partial Regex PhoneOrNumber();
}
