using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class SqlToCSharpViewModel(IToolHost host) : SmallToolViewModel(host), IAcceptsFiles
{
    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private string _namespace = string.Empty;

    [ObservableProperty]
    private bool _records;

    [ObservableProperty]
    private bool _annotations = true;

    [ObservableProperty]
    private bool _singular = true;

    [ObservableProperty]
    private bool _dbContext;

    [ObservableProperty]
    private string _contextName = "AppDbContext";

    [ObservableProperty]
    private string _summary = "SQL Server first; PostgreSQL, MySQL and SQLite types work too.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    partial void OnInputChanged(string value) => Generate();

    partial void OnNamespaceChanged(string value) => Generate();

    partial void OnRecordsChanged(bool value) => Generate();

    partial void OnAnnotationsChanged(bool value) => Generate();

    partial void OnSingularChanged(bool value) => Generate();

    partial void OnDbContextChanged(bool value) => Generate();

    partial void OnContextNameChanged(string value) => Generate();

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Open a SQL script",
            [new FileFilter("SQL", ["*.sql"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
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
            Input = await File.ReadAllTextAsync(paths[0]).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    protected override string? Example => ToolExamples.CreateTable;

    protected override void OnPaste(string text) => Input = text;

    private void Generate()
    {
        var result = SqlTableToCSharp.Generate(Input, new SqlToCSharpOptions(Namespace, Records, Annotations, Singular, DbContext, ContextName));
        Error = string.IsNullOrWhiteSpace(Input) ? null : result.Error;
        if (result.Success)
        {
            Output = result.Text;
            var tables = string.IsNullOrWhiteSpace(Input) ? [] : SqlTableToCSharp.Parse(Input);
            Summary = tables.Count == 0
                ? "SQL Server first; PostgreSQL, MySQL and SQLite types work too."
                : $"{tables.Count} table{(tables.Count == 1 ? string.Empty : "s")}, {tables.Sum(t => t.Columns.Count)} columns";
        }
    }
}
