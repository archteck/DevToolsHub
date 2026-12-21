using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A project with an appsettings.json.</summary>
public sealed class SettingsProjectViewModel(string path, string root, int environments)
{
    public string Path { get; } = path;

    public string Name { get; } = FolderWalker.Relative(root, System.IO.Path.GetDirectoryName(path)!);

    public string CountText { get; } = environments == 0 ? "no environment files" : SolutionRowViewModel.Plural(environments, "environment");
}

public sealed class MatrixCellViewModel(string key, SettingCell cell, bool showSecrets)
{
    public string Text { get; } = cell.State switch
    {
        SettingCellState.Missing => "missing",
        SettingCellState.NeedsValue => string.IsNullOrEmpty(cell.Value) ? "needs a value" : cell.Value,
        SettingCellState.None => "–",
        _ => SettingsMatrixViewModel.Show(key, cell, showSecrets),
    };

    public bool IsProblem { get; } = cell.IsProblem;

    public bool IsQuiet { get; } = cell.State is SettingCellState.FromBase or SettingCellState.None or SettingCellState.Repeated;

    public string Tip { get; } = cell.State switch
    {
        SettingCellState.Missing => "Other environments set it; this one doesn't, and neither does the base file.",
        SettingCellState.NeedsValue => "Empty, or with a token (#{Name}#) that nothing here fills in.",
        SettingCellState.FromBase => "Not set here: the value comes from the base file or the Library.",
        SettingCellState.Repeated => "The same value the base file has: this line changes nothing.",
        SettingCellState.Unused => "In the Library, but no file has this key or a token with this name.",
        SettingCellState.None => "Not set here.",
        _ => "Set here.",
    };
}

public sealed class MatrixRowViewModel(SettingRow row, bool showSecrets)
{
    public string Key => row.Key;

    public bool HasProblem => row.HasProblem;

    public IReadOnlyList<MatrixCellViewModel> Cells { get; } = [.. row.Cells.Select(c => new MatrixCellViewModel(row.Key, c, showSecrets))];
}

/// <summary>Every appsettings file of a project side by side, with the Azure DevOps Library pasted next to them.</summary>
public sealed partial class SettingsMatrixViewModel(IToolHost host) : WorkspaceToolViewModel(host), IHasExample
{
    private const string BaseFile = "appsettings.json";

    private readonly Dictionary<string, List<SettingsLibrary>> _libraries = new(StringComparer.Ordinal);
    private IReadOnlyList<SettingEntry> _base = [];
    private List<SettingsFile> _files = [];
    private string _source = string.Empty;
    private SettingsMatrixResult _matrix = new([], []);

    public ObservableCollection<SettingsProjectViewModel> Projects { get; } = [];

    public ObservableCollection<string> Columns { get; } = [];

    public ObservableCollection<MatrixRowViewModel> Rows { get; } = [];

    /// <summary>The environments a Library can be pasted for.</summary>
    public ObservableCollection<string> Environments { get; } = [];

    [ObservableProperty]
    private SettingsProjectViewModel? _selected;

    [ObservableProperty]
    private string? _libraryEnvironment;

    [ObservableProperty]
    private bool _onlyProblems;

    [ObservableProperty]
    private bool _onlyDifferent;

    [ObservableProperty]
    private bool _showSecrets;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _matrixSummary = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    public bool HasMatrix => _matrix.Rows.Count > 0 || HasError;

    public bool HasLibrary => _libraries.TryGetValue(_source, out var list) && list.Count > 0;

    public bool HasExample => true;

    partial void OnSelectedChanged(SettingsProjectViewModel? value)
    {
        if (value is not null)
        {
            LoadFiles(value.Path);
        }
    }

    partial void OnOnlyProblemsChanged(bool value) => Filter();

    partial void OnOnlyDifferentChanged(bool value) => Filter();

    partial void OnShowSecretsChanged(bool value) => Filter();

    partial void OnFilterTextChanged(string value) => Filter();

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for {BaseFile} under {folder}...";
        var found = await Task.Run(() => FolderWalker.Files(folder, n => n.Equals(BaseFile, StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken)
            .Select(p => (Path: p, Count: SettingsComparer.EnvironmentFilesNextTo(p).Count)).ToList(), cancellationToken).ConfigureAwait(true);
        var previous = Selected?.Path;
        Projects.Clear();
        foreach (var (path, count) in found)
        {
            Projects.Add(new SettingsProjectViewModel(path, folder, count));
        }

        Summary = Projects.Count == 0 ? $"No {BaseFile} under {folder}." : $"{SolutionRowViewModel.Plural(Projects.Count, "project")} with an {BaseFile}.";
        Selected = Projects.FirstOrDefault(p => p.Path == previous) ?? Projects.FirstOrDefault();
    }

    private void LoadFiles(string path)
    {
        try
        {
            var files = SettingsComparer.EnvironmentFilesNextTo(path)
                .Select(p => (Environment: SettingsComparer.EnvironmentOf(p)!, Text: File.ReadAllText(p))).ToList();
            Load(path, File.ReadAllText(path), files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Fail(path, "Couldn't read the files: " + ex.Message);
        }
    }

    internal void Load(string source, string baseText, IReadOnlyList<(string Environment, string Text)> environments)
    {
        ArgumentNullException.ThrowIfNull(environments);
        var parsed = SettingsFlattener.Flatten(baseText);
        if (!parsed.Success)
        {
            Fail(source, $"{BaseFile}: {parsed.Error}");
            return;
        }

        var files = new List<SettingsFile>();
        foreach (var (environment, text) in environments)
        {
            var file = SettingsFlattener.Flatten(text);
            if (!file.Success)
            {
                Fail(source, $"appsettings.{environment}.json: {file.Error}");
                return;
            }

            files.Add(new SettingsFile(environment, file.Entries));
        }

        Error = null;
        _source = source;
        _base = parsed.Entries;
        _files = files;
        var chosen = LibraryEnvironment;
        Environments.Clear();
        foreach (var file in files)
        {
            Environments.Add(file.Environment!);
        }

        if (Environments.Count == 0)
        {
            Environments.Add("Production");
        }

        LibraryEnvironment = chosen is not null && Environments.Contains(chosen) ? chosen
            : Environments.FirstOrDefault(e => e.StartsWith("Prod", StringComparison.OrdinalIgnoreCase)) ?? Environments[^1];
        Build();
    }

    private void Fail(string source, string message)
    {
        _source = source;
        _base = [];
        _files = [];
        Error = message;
        Build();
    }

    private void Build()
    {
        _matrix = HasError ? new([], []) : SettingsMatrix.Build(_base, _files, _libraries.GetValueOrDefault(_source) ?? []);
        Columns.Clear();
        foreach (var column in _matrix.Columns)
        {
            Columns.Add(column);
        }

        OnPropertyChanged(nameof(HasMatrix));
        OnPropertyChanged(nameof(HasLibrary));
        Filter();
    }

    private IEnumerable<SettingRow> Filtered()
    {
        var text = FilterText.Trim();
        return _matrix.Rows.Where(r => (!OnlyProblems || r.HasProblem) && (!OnlyDifferent || r.Differs || r.HasProblem)
                                       && (text.Length == 0 || r.Key.Contains(text, StringComparison.OrdinalIgnoreCase)));
    }

    private void Filter()
    {
        Rows.Clear();
        foreach (var row in Filtered())
        {
            Rows.Add(new MatrixRowViewModel(row, ShowSecrets));
        }

        var problems = _matrix.Rows.Count(r => r.HasProblem);
        MatrixSummary = HasError ? string.Empty
            : $"{SolutionRowViewModel.Plural(_matrix.Rows.Count, "setting")} · " + (problems == 0 ? "nothing missing" : $"{problems} to look at")
              + (Rows.Count < _matrix.Rows.Count ? $" · {Rows.Count} shown" : string.Empty);
    }

    /// <summary>A cell's value: passwords and keys masked unless the user asked to see them.</summary>
    internal static string Show(string key, SettingCell cell, bool showSecrets)
    {
        var value = cell.Value ?? string.Empty;
        if (showSecrets || value.Length == 0 || value == SettingsMatrix.Secret)
        {
            return value;
        }

        if (SecretScanner.ConnectionPassword(value) is { } password)
        {
            return value.Replace(password, "••••", StringComparison.Ordinal);
        }

        return SecretScanner.IsSecretName(key) && !SecretScanner.IsPlaceholder(value) ? "••••" : value;
    }

    [RelayCommand]
    private async Task PasteLibraryAsync()
    {
        var text = await Host.Clipboard.GetTextAsync().ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(text))
        {
            Host.Notifier.ShowError("The clipboard is empty: copy the variables of the Library group first.");
            return;
        }

        AddLibrary(text);
    }

    internal void AddLibrary(string text)
    {
        if (LibraryEnvironment is not { } environment || !HasMatrix || HasError)
        {
            return;
        }

        var read = SettingsMatrix.ReadLibrary(text);
        if (!read.Success || read.Entries.Count == 0)
        {
            Host.Notifier.ShowError("Couldn't read the variables. " + (read.Error ?? "Nothing found."));
            return;
        }

        var list = _libraries.GetValueOrDefault(_source) ?? [];
        list.RemoveAll(l => l.Environment == environment);
        list.Add(new SettingsLibrary(environment, read.Entries));
        _libraries[_source] = list;
        Build();
        Host.Notifier.ShowInfo($"{SolutionRowViewModel.Plural(read.Entries.Count, "variable")} for {environment}. They stay in memory only.");
    }

    [RelayCommand]
    private void ClearLibraries()
    {
        _libraries.Remove(_source);
        Build();
    }

    [RelayCommand]
    private async Task CopyCsvAsync()
    {
        var rows = Filtered().ToList();
        await Host.Clipboard.SetTextAsync(SettingsMatrix.ToCsv(_matrix.Columns, rows, (key, cell) => cell.State == SettingCellState.Missing ? "(missing)" : Show(key, cell, ShowSecrets))).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {SolutionRowViewModel.Plural(rows.Count, "setting")} as CSV.");
    }

    public void LoadExample()
    {
        Selected = null;
        _libraries.Remove("example");
        Load("example", """
            {
              "ConnectionStrings": { "Bookstore": "Server=localhost;Database=Bookstore;Integrated Security=true" },
              "Bookstore": { "PageSize": 20, "ApiKey": "", "Currency": "EUR" },
              "Logging": { "LogLevel": { "Default": "Information" } }
            }
            """,
            [
                ("Production", """{ "ConnectionStrings": { "Bookstore": "#{BookstoreDb}#" }, "Bookstore": { "PageSize": 50 }, "Logging": { "LogLevel": { "Default": "Warning" } } }"""),
                ("Staging", """{ "ConnectionStrings": { "Bookstore": "Server=staging.example.com;Database=Bookstore" }, "Bookstore": { "PageSize": 20, "Cache": { "Minutes": 5 } } }"""),
            ]);
        LibraryEnvironment = "Production";
        AddLibrary("BookstoreDb\tServer=sql.example.com;Database=Bookstore\nBookstore.Currrency\tUSD");
    }
}
