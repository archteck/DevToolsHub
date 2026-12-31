using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public static partial class JsonTable
{
    private const NumberStyles PlainNumber = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent
                                             | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    /// <summary>
    /// The rows ordered by a column, as their positions in <paramref name="table"/>. As in Excel: numbers, then text, then
    /// true and false, and cells without a value at the end both ways. A column of texts that are all numbers, or all
    /// dates, goes by their value. Rows with the same value stay as they were.
    /// </summary>
    public static IReadOnlyList<int> Order(TableData table, int column, bool descending, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(culture);
        var cells = table.Rows.Select(r => r[column]).ToList();
        var readText = ReaderFor([.. cells.Where(c => c.Kind == TableCellKind.Text && !IsBlank(c)).Select(c => c.Text)], culture);
        var keys = cells.ConvertAll(c => IsBlank(c) ? default : KeyOf(c, readText));
        var comparer = new CellComparer(culture);
        var valuesFirst = Enumerable.Range(0, cells.Count).OrderBy(i => IsBlank(cells[i]));
        return [.. descending ? valuesFirst.ThenByDescending(i => keys[i], comparer) : valuesFirst.ThenBy(i => keys[i], comparer)];
    }

    /// <summary>The table with its rows in another order.</summary>
    public static TableData Reorder(TableData table, IReadOnlyList<int> order)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table with { Rows = [.. order.Select(i => table.Rows[i])] };
    }

    /// <summary>The JSON that <see cref="ToJson"/> wrote, with its rows in another order.</summary>
    public static string Reorder(string json, IReadOnlyList<int> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        var rows = JsonNode.Parse(json)!.AsArray().ToList();
        return new JsonArray([.. order.Select(i => rows[i]?.DeepClone())]).ToJsonString(s_write);
    }

    private static bool IsBlank(TableCell cell) =>
        cell.Kind is TableCellKind.Missing or TableCellKind.Null || string.IsNullOrWhiteSpace(cell.Text);

    private static CellKey KeyOf(TableCell cell, Func<string, CellKey?> readText) => cell.Kind switch
    {
        TableCellKind.Number => NumberKey(cell.Text, CultureInfo.InvariantCulture) ?? new(0, 0, 0, cell.Text),
        TableCellKind.Text => readText(cell.Text) ?? new(1, 0, 0, cell.Text),
        TableCellKind.Boolean => new(2, 0, 0, cell.Text),
        _ => new(3, 0, 0, cell.Text),
    };

    /// <summary>How to read the texts of a column: as numbers or dates only when every one of them is.</summary>
    private static Func<string, CellKey?> ReaderFor(List<string> texts, CultureInfo culture)
    {
        foreach (var read in (Func<string, CellKey?>[])[t => NumberKey(t, CultureInfo.InvariantCulture), t => NumberKey(t, culture), t => DateKey(t, culture)])
        {
            if (texts.TrueForAll(t => read(t) is not null))
            {
                return read;
            }
        }

        return _ => null;
    }

    /// <summary>The decimal tells apart long ids that are the same double.</summary>
    private static CellKey? NumberKey(string text, CultureInfo culture) =>
        double.TryParse(text, PlainNumber, culture, out var number)
            ? new(0, number, decimal.TryParse(text, PlainNumber, culture, out var exact) ? exact : 0, string.Empty)
            : null;

    private static CellKey? DateKey(string text, CultureInfo culture) =>
        DateStart().IsMatch(text) && DateTimeOffset.TryParse(text, culture, DateTimeStyles.AssumeUniversal, out var date)
            ? new(1, 0, date.UtcTicks, string.Empty)
            : null;

    /// <summary>What a cell is ordered by: its kind, then its value.</summary>
    private readonly record struct CellKey(int Kind, double Number, decimal Exact, string Text);

    private sealed class CellComparer(CultureInfo culture) : IComparer<CellKey>
    {
        /// <summary>"Item 9" comes before "item 10".</summary>
        private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.NumericOrdering;

        public int Compare(CellKey x, CellKey y)
        {
            var order = x.Kind.CompareTo(y.Kind);
            order = order != 0 ? order : x.Number.CompareTo(y.Number);
            order = order != 0 ? order : x.Exact.CompareTo(y.Exact);
            return order != 0 ? order : culture.CompareInfo.Compare(x.Text, y.Text, Options);
        }
    }

    [GeneratedRegex(@"^\s*(\d{4}-\d{2}-\d{2}|\d{1,2}[/.-]\d{1,2}[/.-]\d{4})(?!\d)")]
    private static partial Regex DateStart();
}
