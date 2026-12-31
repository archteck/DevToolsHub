using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>A cell as the table shows it: one line, and quiet when there is no value.</summary>
public sealed class TableCellView
{
    private const int MaxShown = 500;

    public TableCellView(TableCell cell)
    {
        IsQuiet = cell.Kind is TableCellKind.Missing or TableCellKind.Null;
        Text = cell.Kind switch
        {
            TableCellKind.Missing => "–",
            TableCellKind.Null => "null",
            _ => (cell.Text.Length > MaxShown ? cell.Text[..MaxShown] + "…" : cell.Text).ReplaceLineEndings(" "),
        };
    }

    public string Text { get; }

    public bool IsQuiet { get; }
}

/// <summary>A row, with its place in what was pasted; its cells are only made when it comes into view.</summary>
public sealed class TableRowView(int number, IReadOnlyList<TableCell> cells)
{
    public int Number { get; } = number;

    public IReadOnlyList<TableCellView> Cells => [.. cells.Take(JsonTableViewModel.MaxColumns).Select(c => new TableCellView(c))];
}

/// <summary>A JSON list as a table for Excel, and cells from Excel or a CSV as JSON; the direction follows what was pasted.</summary>
public sealed partial class JsonTableViewModel : SmallToolViewModel, IAcceptsFiles
{
    /// <summary>The columns the table shows; the copies have them all.</summary>
    public const int MaxColumns = 60;

    private readonly CultureInfo _culture;

    /// <summary>What was read, in the order it came: a third click on a title goes back to it.</summary>
    private (TableData? Table, string Json, string Summary) _read = (null, string.Empty, string.Empty);

    /// <summary>The table as it shows, which is what the copies take.</summary>
    private TableData? _table;
    private bool _picking;

    public JsonTableViewModel(IToolHost host, CultureInfo? culture = null)
        : base(host)
    {
        _culture = culture ?? CultureInfo.CurrentCulture;
        Sort = new TableSort(ShowRows);
    }

    /// <summary>The column that orders the rows, in the table, the JSON and the copies.</summary>
    public TableSort Sort { get; }

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>True when the input is a table, and the result JSON.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FromJson), nameof(ShowsJson), nameof(ShowsTable), nameof(InputLabel))]
    private bool _fromTable;

    /// <summary>With a table in: show how it was read instead of the JSON.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsJson), nameof(ShowsTable))]
    private bool _previewTable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsJson), nameof(ShowsTable), nameof(IsEmpty))]
    private bool _hasResult;

    [ObservableProperty]
    private string _json = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _columns = [];

    [ObservableProperty]
    private IReadOnlyList<TableRowView> _rows = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLists))]
    private IReadOnlyList<JsonTableList> _lists = [];

    [ObservableProperty]
    private JsonTableList? _selectedList;

    [ObservableProperty]
    private bool _hasHeader = true;

    [ObservableProperty]
    private bool _readValues = true;

    [ObservableProperty]
    private bool _nest = true;

    public bool HasError => Error is not null;

    public bool FromJson => !FromTable;

    public bool ShowsJson => HasResult && FromTable && !PreviewTable;

    public bool ShowsTable => HasResult && !ShowsJson;

    public bool IsEmpty => !HasResult;

    public bool HasLists => Lists.Count > 1;

    public string InputLabel => Input.Length == 0 ? "JSON OR TABLE" : FromTable ? "TABLE" : "JSON";

    /// <summary>True where Excel wants semicolons in a CSV, and a plain one opens in a single column.</summary>
    public bool HasLocalCsv => JsonTable.LocalDelimiter(_culture) != ',';

    partial void OnInputChanged(string value) => Convert();

    partial void OnHasHeaderChanged(bool value) => Convert();

    partial void OnReadValuesChanged(bool value) => Convert();

    partial void OnNestChanged(bool value) => Convert();

    partial void OnSelectedListChanged(JsonTableList? value)
    {
        if (!_picking && value is not null)
        {
            Convert();
        }
    }

    [RelayCommand]
    private void Clear() => Input = string.Empty;

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Open a JSON or CSV file",
            [new FileFilter("JSON, CSV and TSV", ["*.json", "*.csv", "*.tsv", "*.txt"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (path is not null)
        {
            await OpenFilesAsync([path]).ConfigureAwait(true);
        }
    }

    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            Input = JsonTable.Decode(await File.ReadAllBytesAsync(paths[0]).ConfigureAwait(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    [RelayCommand]
    private async Task CopyExcelAsync()
    {
        if (_table is { } table)
        {
            await Host.Clipboard.SetTextAsync(JsonTable.ToExcel(table, _culture)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Copied {Count(table.Rows.Count, "row")}: paste them into Excel.");
        }
    }

    [RelayCommand]
    private async Task CopyCsvAsync()
    {
        if (_table is { } table)
        {
            await Host.Clipboard.SetTextAsync(JsonTable.ToCsv(table)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Copied {Count(table.Rows.Count, "row")} as CSV.");
        }
    }

    [RelayCommand]
    private Task SaveCsvAsync() => _table is { } table ? SaveAsync("table.csv", "CSV", JsonTable.ToCsv(table), bom: true) : Task.CompletedTask;

    [RelayCommand]
    private Task SaveLocalCsvAsync() => _table is { } table ? SaveAsync("table.csv", "CSV", JsonTable.ToLocalCsv(table, _culture), bom: true) : Task.CompletedTask;

    [RelayCommand]
    private Task SaveJsonAsync() => Json.Length > 0 ? SaveAsync("table.json", "JSON", Json, bom: false) : Task.CompletedTask;

    /// <param name="suggested">The file name to suggest.</param>
    /// <param name="kind">What it is, for the dialog.</param>
    /// <param name="text">The content.</param>
    /// <param name="bom">Excel only reads accents right in a UTF-8 CSV that starts with one.</param>
    private async Task SaveAsync(string suggested, string kind, string text, bool bom)
    {
        var path = await Host.Dialogs.SaveFileAsync("Save as " + kind, suggested, [new FileFilter(kind, ["*" + Path.GetExtension(suggested)])]).ConfigureAwait(true);
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(bom)).ConfigureAwait(true);
            Host.Notifier.ShowInfo("Saved to " + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save the file: " + ex.Message);
        }
    }

    protected override string? Example => ToolExamples.JsonList;

    protected override void OnPaste(string text) => Input = text;

    private void Convert()
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(Input))
        {
            FromTable = false;
            Lists = [];
            Show(null, string.Empty, string.Empty);
        }
        else if (JsonTable.LooksLikeJson(Input))
        {
            FromTable = false;
            ConvertJson();
        }
        else
        {
            FromTable = true;
            Lists = [];
            ConvertTable();
        }

        OnPropertyChanged(nameof(InputLabel));
    }

    private void ConvertJson()
    {
        var result = JsonTable.FromJson(Input, SelectedList?.Path);
        Error = result.Error;
        _picking = true;
        var path = SelectedList?.Path;
        Lists = result.Lists;
        SelectedList = Lists.FirstOrDefault(l => l.Path == path) ?? Lists.MaxBy(l => l.Count);
        _picking = false;
        Show(result.Table, string.Empty, result.Table is { } table ? $"{Count(table.Rows.Count, "row")} · {Count(table.Columns.Count, "column")}" : string.Empty);
    }

    private void ConvertTable()
    {
        var result = JsonTable.ToJson(Input, new TableToJsonOptions(HasHeader, ReadValues, Nest), _culture);
        Error = result.Error;
        var separator = result.Delimiter switch
        {
            '\t' => "tabs",
            ';' => "semicolons",
            ',' => "commas",
            _ => "bars",
        };
        Show(result.Table, result.Json, result.Table is { } table
            ? $"{Count(table.Rows.Count, "row")} · {Count(table.Columns.Count, "column")}{(table.Columns.Count > 1 ? $", separated by {separator}" : string.Empty)}"
            : string.Empty);
    }

    private void Show(TableData? table, string json, string summary)
    {
        _read = (table, json, summary);

        // While the text is being changed the order stays, unless its column is gone.
        if (Sort.Column is { } column && (table is null ? Input.Length == 0 : !table.Columns.Contains(column)))
        {
            Sort.Restore(null);
        }

        Columns = table is null ? [] : [.. table.Columns.Take(MaxColumns)];
        ShowRows();
        HasResult = table is not null;
    }

    /// <summary>Fills the rows and the JSON in the order that the titles ask for.</summary>
    private void ShowRows()
    {
        var (table, json, summary) = _read;
        IReadOnlyList<int> order = table is null ? [] : [.. Enumerable.Range(0, table.Rows.Count)];
        if (table is not null && Sort.Column is { } column)
        {
            order = JsonTable.Order(table, table.Columns.ToList().IndexOf(column), Sort.IsDescending, _culture);
            table = JsonTable.Reorder(table, order);
            json = json.Length == 0 ? json : JsonTable.Reorder(json, order);
            summary += $" · ordered by {column}{(Sort.IsDescending ? ", descending" : string.Empty)}";
        }

        _table = table;
        Json = json;
        Rows = table is null ? [] : [.. table.Rows.Select((r, i) => new TableRowView(order[i] + 1, r))];
        Summary = table?.Columns.Count > MaxColumns ? $"{summary} (the first {MaxColumns} show; the copies have them all)" : summary;
    }

    private static string Count(int count, string one) => $"{count:N0} {one}{(count == 1 ? string.Empty : "s")}";
}
