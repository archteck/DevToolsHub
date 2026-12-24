using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Secrets.Core.Services;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A project with an appsettings.json.</summary>
public sealed class SettingsProjectViewModel(string path, string root, int environments)
{
    public string Path { get; } = path;

    public string Name { get; } = FolderWalker.Relative(root, System.IO.Path.GetDirectoryName(path)!);

    /// <summary>The project's own folder, first: the paths of one repository all start the same.</summary>
    public string Title { get; } = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)!);

    /// <summary>Where that folder is, from the scanned one; empty when it is right there.</summary>
    public string Folder => System.IO.Path.GetDirectoryName(Name) ?? string.Empty;

    public string CountText { get; } = environments == 0 ? "no environment files" : SolutionRowViewModel.Plural(environments, "environment");
}

public sealed class MatrixCellViewModel(string key, SettingCell cell, bool showSecrets)
{
    public string Text { get; } = cell.State switch
    {
        SettingCellState.Missing => "missing",
        SettingCellState.NeedsValue => string.IsNullOrEmpty(cell.Value) ? "needs a value" : cell.Value,
        SettingCellState.None => "–",
        SettingCellState.NotInFiles => "not in the files",
        SettingCellState.ThisMachine => "only this machine",
        SettingCellState.FromBase when cell.Value is null => "from the Library",
        SettingCellState.OnlyUserSecret => "only here" + (string.IsNullOrEmpty(cell.Value) ? string.Empty : " · " + SettingsMatrixViewModel.Show(key, cell, showSecrets)),
        _ when cell.Value is { Length: 0 } => "empty",
        _ => SettingsMatrixViewModel.Show(key, cell, showSecrets),
    };

    public bool IsProblem { get; } = cell.IsProblem;

    public bool IsQuiet { get; } = cell.State is SettingCellState.FromBase or SettingCellState.None or SettingCellState.Repeated or SettingCellState.ThisMachine or SettingCellState.UserSecret
                                  || (!cell.IsProblem && cell.Value is { Length: 0 });

    public string Tip { get; } = cell.State switch
    {
        SettingCellState.Missing => "Other environments set it; this one doesn't, and neither does the base file.",
        SettingCellState.NeedsValue => "Empty, or with a token (#{Name}#) that nothing here fills in.",
        SettingCellState.Empty => "There, with an empty value: fine when the deployment fills it in. Paste the Library to see if it does.",
        SettingCellState.UserSecret => "From your user secrets, on this computer only. Show secrets shows the value.",
        SettingCellState.OnlyUserSecret => "The code reads it, and only your user secrets have it: nobody else gets it, and no environment either. Add it to appsettings.json, with an empty value.",
        SettingCellState.FromBase => "Not set here: the value comes from the base file or the Library.",
        SettingCellState.Repeated => "The same value the base file has: this line changes nothing.",
        SettingCellState.Unused => "In the Library, but no file has this key or a token with this name.",
        SettingCellState.None => "Not set here.",
        SettingCellState.NotInFiles => "The code reads it, and no file or Library here sets it. An environment variable, a key vault or the server itself may: this app can't see those.",
        SettingCellState.ThisMachine => "It comes from your user secrets or launchSettings.json: the other environments need their own.",
        _ => "Set here.",
    };
}

/// <summary>A place where the code reads the selected setting.</summary>
public sealed class SettingReadViewModel(SettingRead read, string root)
{
    public SettingRead Read { get; } = read;

    public string Place { get; } = $"{(root.Length == 0 ? read.File : FolderWalker.Relative(root, read.File))}:{read.Line}";

    public string Reason => Read.Reason;

    public bool CanOpen { get; } = File.Exists(read.File);
}

/// <param name="use">What the code says about the key; null when it wasn't read.</param>
public sealed class MatrixRowViewModel(SettingRow row, bool showSecrets, SettingUseInfo? use = null, string root = "")
{
    public string Key => row.Key;

    public bool IsUnread => use?.Use == SettingUse.NotFound;

    public string CodeText { get; } = CodeOf(use);

    /// <summary>Not a mistake by itself, so not in the colour of one.</summary>
    public string CodeClass { get; } = use?.Use switch
    {
        SettingUse.NotFound => "warn",
        SettingUse.Unknown => "muted",
        _ => string.Empty,
    };

    public bool IsCodePlain => CodeClass.Length == 0;

    public string CodeTip { get; } = use?.Use switch
    {
        null => "The code of this project wasn't read.",
        SettingUse.Read => $"Read in {SolutionRowViewModel.Plural(use.Reads.Count, "place")}: select the row to see where.",
        _ => use.Reason,
    };

    public string UseReason => use?.Use == SettingUse.Read ? string.Empty : CodeTip;

    public bool HasUseReason => UseReason.Length > 0;

    public IReadOnlyList<SettingReadViewModel> Reads { get; } = [.. (use?.Reads ?? []).Take(50).Select(r => new SettingReadViewModel(r, root))];

    internal static string CodeOf(SettingUseInfo? use) => use?.Use switch
    {
        null => "–",
        SettingUse.DotNet => ".NET",
        SettingUse.Unknown => "can't tell",
        SettingUse.NotFound => "not read",
        _ => use.Reads.Max(r => r.Need) switch
        {
            SettingNeed.Required => "required",
            SettingNeed.Optional => "optional",
            _ => "read",
        },
    };

    public bool HasProblem => row.HasProblem;

    public IReadOnlyList<MatrixCellViewModel> Cells { get; } = [.. row.Cells.Select(c => new MatrixCellViewModel(row.Key, c, showSecrets))];
}

/// <summary>
/// Every appsettings file of a project side by side, with what its code reads and the Azure DevOps Library pasted next
/// to them.
/// </summary>
public sealed partial class SettingsMatrixViewModel : FileWritingToolViewModel, IHasExample, IShowsTarget
{
    private const string BaseFile = "appsettings.json";

    private readonly Dictionary<string, List<SettingsLibrary>> _libraries = new(StringComparer.Ordinal);
    private IReadOnlyList<SettingEntry> _base = [];
    private List<SettingsFile> _files = [];
    private string _source = string.Empty;
    private SettingsMatrixResult _matrix = new([], []);
    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private readonly string? _secretsRoot;
    private CancellationTokenSource? _reading;
    private CodeSettings? _code;
    private IReadOnlySet<string> _thisMachine = new HashSet<string>();
    private IReadOnlyList<SettingEntry> _userSecrets = [];
    private Func<string, bool>? _isRead;
    private string _codeRoot = string.Empty;

    /// <param name="secretsRoot">The folder of the user secrets; the current user's by default.</param>
    public SettingsMatrixViewModel(IToolHost host, Func<IReadOnlyList<CodeOpener>>? findEditors = null, string? secretsRoot = null)
        : base(host)
    {
        _findEditors = findEditors ?? CodeOpener.Find;
        _secretsRoot = secretsRoot ?? SecretsRoot();
    }

    public static string? SecretsRoot()
    {
        try
        {
            return UserSecretsPaths.ForCurrentUser().Root;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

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
    private bool _onlyUnread;

    [ObservableProperty]
    private bool _onlyDifferent;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedRow))]
    private MatrixRowViewModel? _selectedRow;

    [ObservableProperty]
    private bool _isReadingCode;

    /// <summary>Why there is nothing about the code, when there isn't.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCodeStatus))]
    private string _codeStatus = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNotices), nameof(NoticesTitle))]
    private IReadOnlyList<string> _notices = [];

    public bool HasSelectedRow => SelectedRow is not null;

    public bool HasCodeStatus => CodeStatus.Length > 0;

    public bool HasNotices => Notices.Count > 0;

    public string NoticesTitle => Notices.Count == 1 ? "1 thing to know about how the code was read" : $"{Notices.Count} things to know about how the code was read";

    [ObservableProperty]
    private bool _showSecrets;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _matrixSummary = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    /// <summary>The settings the code reads that only the user secrets of this machine have, by name.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasForgotten))]
    private string? _forgottenText;

    public bool HasForgotten => ForgottenText is not null;

    public bool HasMatrix => _matrix.Rows.Count > 0 || HasError;

    public bool HasLibrary => _libraries.TryGetValue(_source, out var list) && list.Count > 0;

    public bool HasExample => true;

    partial void OnSelectedChanged(SettingsProjectViewModel? value)
    {
        if (value is not null)
        {
            LoadFiles(value.Path);
            CodeReading = ReadCodeAsync(value.Path);
        }
    }

    /// <summary>The code being read for the selected project.</summary>
    internal Task CodeReading { get; private set; } = Task.CompletedTask;

    private async Task ReadCodeAsync(string path)
    {
        _reading?.Cancel();
        using var reading = new CancellationTokenSource();
        _reading = reading;
        SetCode(null, new HashSet<string>(), "Reading the code...", [], null);
        IsReadingCode = true;
        try
        {
            var (code, local, status, secrets, isRead) = await Task.Run(() =>
            {
                if (CodeSettings.ProjectOf(path) is not { } project)
                {
                    return (null, new HashSet<string>(), "No C# project next to these files: only the files are compared.", [], null);
                }

                var read = CodeSettings.Scan(project, reading.Token);
                var own = ProjectUserSecrets.Read(project, _secretsRoot);
                var said = read is null ? "An old-style .NET Framework project: its code isn't read, only the files are compared." : string.Empty;
                return (read, CodeSettings.ThisMachine(project, _secretsRoot), $"{said} {own.Error}".Trim(), own.Entries, read is null ? null : ProjectUserSecrets.IsRead(project, read));
            }, reading.Token).ConfigureAwait(true);
            if (_reading == reading)
            {
                _codeRoot = Folder ?? string.Empty;
                SetCode(code, local, status, secrets, isRead);
            }
        }
        catch (OperationCanceledException)
        {
            // Another project was picked, or the tool was closed.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_reading == reading)
            {
                SetCode(null, new HashSet<string>(), "Couldn't read the code: " + ex.Message, [], null);
            }
        }
        finally
        {
            if (_reading == reading)
            {
                _reading = null;
                IsReadingCode = false;
            }
        }
    }

    private void StopReading()
    {
        _reading?.Cancel();
        _reading = null;
        IsReadingCode = false;
    }

    private void SetCode(CodeSettings? code, IReadOnlySet<string> thisMachine, string status, IReadOnlyList<SettingEntry> userSecrets, Func<string, bool>? isRead)
    {
        _userSecrets = userSecrets;
        _isRead = isRead;
        _code = code;
        _thisMachine = thisMachine;
        CodeStatus = status;
        Notices = code?.Notices ?? [];
        Build();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopReading();
        }

        base.Dispose(disposing);
    }

    partial void OnOnlyProblemsChanged(bool value) => Filter();

    partial void OnOnlyUnreadChanged(bool value) => Filter();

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

    /// <summary>The item is an appsettings.json, and the part a key in its table.</summary>
    public Task ShowAsync(ToolTarget target) => ShowTargetAsync(target);

    protected override bool TryShow(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Projects.FirstOrDefault(p => Workspace.SamePath(p.Path, target.Item)) is not { } project)
        {
            return false;
        }

        OnlyProblems = OnlyUnread = OnlyDifferent = false;
        FilterText = target.Part ?? string.Empty;
        if (Selected == project)
        {
            // The files may have changed since.
            OnSelectedChanged(project);
        }

        Selected = project;
        return true;
    }

    private void LoadFiles(string path)
    {
        CloseAdding();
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
        _matrix = HasError ? new([], []) : SettingsMatrix.Build(_base, _files, _libraries.GetValueOrDefault(_source) ?? [],
            _code?.Settings, _thisMachine, _code is null ? null : key => _code.Of(key).Use != SettingUse.NotFound, _userSecrets, _isRead);
        ForgottenText = SettingsMatrix.Forgotten(_matrix) is { Count: > 0 } forgotten
            ? $"Only in your user secrets, and the code reads {(forgotten.Count == 1 ? "it" : "them")}: {string.Join(", ", forgotten.Take(5))}{(forgotten.Count > 5 ? $" and {forgotten.Count - 5} more" : string.Empty)}." : null;
        _uses = _code is null ? [] : _matrix.Rows.Select(r => r.Key).Distinct(StringComparer.Ordinal).ToDictionary(k => k, k => UseOf(_code, k), StringComparer.Ordinal);
        Columns.Clear();
        foreach (var column in Shown(_matrix.Columns))
        {
            Columns.Add(column);
        }

        OnPropertyChanged(nameof(HasMatrix));
        OnPropertyChanged(nameof(HasLibrary));
        Filter();
    }

    /// <summary>The user secrets first: after several environments nobody would see them.</summary>
    private IReadOnlyList<T> Shown<T>(IReadOnlyList<T> columns) =>
        _matrix.Columns is [.., SettingsMatrix.UserSecretsColumn] ? [columns[^1], .. columns.Take(columns.Count - 1)] : columns;

    private Dictionary<string, SettingUseInfo> _uses = [];

    // A variable of the Library may write the key as A.B or A__B.
    private static SettingUseInfo UseOf(CodeSettings code, string key) =>
        code.Of(key) is { Use: not SettingUse.NotFound } use ? use : code.Of(SettingsMatrix.AsKey(key));

    private bool IsUnread(SettingRow row) => _uses.GetValueOrDefault(row.Key)?.Use == SettingUse.NotFound;

    private IEnumerable<SettingRow> Filtered()
    {
        var text = FilterText.Trim();
        return _matrix.Rows.Where(r => ((!OnlyProblems && !OnlyUnread) || (OnlyProblems && r.HasProblem) || (OnlyUnread && IsUnread(r))) && (!OnlyDifferent || r.Differs || r.HasProblem)
                                       && (text.Length == 0 || r.Key.Contains(text, StringComparison.OrdinalIgnoreCase)));
    }

    private void Filter()
    {
        var selected = SelectedRow?.Key;
        Rows.Clear();
        foreach (var row in Filtered())
        {
            Rows.Add(new MatrixRowViewModel(row with { Cells = Shown(row.Cells) }, ShowSecrets, _uses.GetValueOrDefault(row.Key), _codeRoot));
        }

        SelectedRow = selected is null ? null : Rows.FirstOrDefault(r => r.Key == selected);
        var unread = _matrix.Rows.Count(IsUnread);

        var problems = _matrix.Rows.Count(r => r.HasProblem);
        MatrixSummary = HasError ? string.Empty
            : $"{SolutionRowViewModel.Plural(_matrix.Rows.Count, "setting")} · " + (problems == 0 ? "nothing missing" : $"{problems} to look at")
              + (unread > 0 ? $" · {unread} the code doesn't read" : string.Empty)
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

        // Whatever its name is, someone chose to keep it out of the files.
        if (cell.State is SettingCellState.UserSecret or SettingCellState.OnlyUserSecret)
        {
            return "••••";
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
        var rows = Filtered().Select(r => r with { Cells = Shown(r.Cells) }).ToList();
        var names = Shown(_matrix.Columns);
        var columns = _code is null ? names : [.. names.Prepend("Code")];
        // The code's own cell is the only one with a text and nothing to say about the setting.
        var shown = _code is null ? rows : rows.Select(r => r with { Cells = [new(SettingCellState.None, MatrixRowViewModel.CodeOf(_uses.GetValueOrDefault(r.Key))), .. r.Cells] });
        await Host.Clipboard.SetTextAsync(SettingsMatrix.ToCsv(columns, shown, (key, cell) => cell.State switch
        {
            SettingCellState.Missing => "(missing)",
            SettingCellState.NotInFiles => "(not in the files)",
            SettingCellState.ThisMachine => "(only this machine)",
            SettingCellState.None => cell.Value ?? string.Empty,
            _ => Show(key, cell, ShowSecrets),
        })).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {SolutionRowViewModel.Plural(rows.Count, "setting")} as CSV.");
    }

    [RelayCommand]
    private Task OpenCodeAsync(SettingReadViewModel? read) =>
        read is not { CanOpen: true } ? Task.CompletedTask : OpenAtLineAsync(read.Read.File, read.Read.Line, _findEditors);

    /// <summary>The names an environment still needs, for its Library; never a value.</summary>
    [RelayCommand]
    private async Task CopyVariablesAsync(SettingsKeyStyle style)
    {
        if (LibraryEnvironment is not { } environment)
        {
            return;
        }

        var names = SettingsMatrix.VariablesToAdd(_matrix, environment, style);
        if (names.Count == 0)
        {
            Host.Notifier.ShowInfo($"Nothing here is missing for {environment}.");
            return;
        }

        await Host.Clipboard.SetTextAsync(string.Concat(names.Select(n => n + "=" + Environment.NewLine))).ConfigureAwait(true);
        var absent = SettingsMatrix.KeysToAdd(_matrix, environment).Count;
        Host.Notifier.ShowInfo($"Copied {SolutionRowViewModel.Plural(names.Count, "variable")} for {environment}, without values."
            + (absent > 0 && style == SettingsKeyStyle.Dot ? $" {absent} {(absent == 1 ? "isn't" : "aren't")} in any file, and File Transform only fills what is: copy the JSON too." : string.Empty));
    }

    [RelayCommand]
    private async Task CopyMissingJsonAsync()
    {
        if (LibraryEnvironment is not { } environment)
        {
            return;
        }

        var keys = SettingsMatrix.KeysToAdd(_matrix, environment);
        if (keys.Count == 0)
        {
            Host.Notifier.ShowInfo($"The files have every setting {environment} needs, as far as this can tell.");
            return;
        }

        await Host.Clipboard.SetTextAsync(SettingsFlattener.Unflatten(string.Join('\n', keys.Select(k => k + "="))).Text).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {SolutionRowViewModel.Plural(keys.Count, "setting")} as JSON, without values, to add to the files of {environment}.");
    }

    // ---------------------------------------------------------------- adding what is missing

    private FileChange? _adding;
    private string _addingDone = string.Empty;

    /// <summary>The file with the missing settings shows in place of the matrix: nothing is written yet.</summary>
    [ObservableProperty]
    private bool _isAdding;

    [ObservableProperty]
    private string _addingTitle = string.Empty;

    [ObservableProperty]
    private string _addingNote = string.Empty;

    [ObservableProperty]
    private string _addingFile = string.Empty;

    [ObservableProperty]
    private string _addingBefore = string.Empty;

    [ObservableProperty]
    private string _addingAfter = string.Empty;

    /// <summary>Shows the environment's file with the settings no file has for it, without a value.</summary>
    [RelayCommand]
    private void AddMissing()
    {
        if (LibraryEnvironment is not { } environment || HasError)
        {
            return;
        }

        if (Selected is not { } project || project.Path != _source)
        {
            Host.Notifier.ShowInfo("The example has no files to write to: pick a project.");
            return;
        }

        var keys = SettingsMatrix.KeysToAdd(_matrix, environment);
        if (keys.Count == 0)
        {
            Host.Notifier.ShowInfo($"The files have every setting {environment} needs, as far as this can tell.");
            return;
        }

        ShowAdding(() => SettingsComparer.EnvironmentFilesNextTo(project.Path).FirstOrDefault(p => SettingsComparer.EnvironmentOf(p) == environment)
                         ?? Path.Combine(Path.GetDirectoryName(project.Path)!, $"appsettings.{environment}.json"), keys,
            "They go in without a value: write each one, or let the Library fill it, before the app runs with this file.", "The new settings need a value.");
    }

    /// <summary>Shows appsettings.json with the settings only the user secrets have, empty: the value stays where it is.</summary>
    [RelayCommand]
    private void AddForgotten()
    {
        if (Selected is not { } project || project.Path != _source)
        {
            Host.Notifier.ShowInfo("The example has no files to write to: pick a project.");
            return;
        }

        if (SettingsMatrix.Forgotten(_matrix) is { Count: > 0 } keys)
        {
            ShowAdding(() => project.Path, keys,
                "They go in with an empty value, never the one in your user secrets, which still wins on this computer. Until the deployment fills it in, an environment gets the empty text: "
                + "a default in the code (??) no longer counts, and a number or a true/false can't be read from it.",
                "The new settings are empty, and your user secrets still give their values here.");
        }
    }

    private void ShowAdding(Func<string> file, IReadOnlyList<string> keys, string note, string done)
    {
        try
        {
            var path = file();
            var before = File.Exists(path) ? File.ReadAllText(path) : null;
            var result = SettingsInserter.Add(before, keys);
            if (result.Error is not null || result.Added.Count == 0)
            {
                Host.Notifier.ShowError(result.Error is { } error ? $"Couldn't read {Path.GetFileName(path)}: {error}"
                    : $"{Path.GetFileName(path)} has a value or a list where these need a section: {string.Join(", ", result.Skipped)}.");
                return;
            }

            _adding = new FileChange(path, before, result.Text);
            AddingFile = Path.GetFileName(path);
            AddingTitle = $"Add {SolutionRowViewModel.Plural(result.Added.Count, "setting")} to {AddingFile}";
            _addingDone = done;
            AddingNote = note
                + (before is null ? " The file doesn't exist yet: it is created." : string.Empty)
                + (result.Skipped.Count > 0 ? $" Left out, because the file has a value or a list where they need a section: {string.Join(", ", result.Skipped)}." : string.Empty);
            AddingBefore = before ?? string.Empty;
            AddingAfter = result.Text;
            IsAdding = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    [RelayCommand]
    private void CloseAdding()
    {
        IsAdding = false;
        _adding = null;
    }

    partial void OnLibraryEnvironmentChanged(string? value) => CloseAdding();

    [RelayCommand]
    private async Task WriteMissingAsync()
    {
        if (_adding is { } change && await WriteAsync([change], $"Wrote {Path.GetFileName(change.Path)}. {_addingDone}").ConfigureAwait(true))
        {
            Reload();
        }
    }

    protected override Task AfterUndoAsync()
    {
        Reload();
        return Task.CompletedTask;
    }

    private void Reload()
    {
        if (Selected is { } project)
        {
            LoadFiles(project.Path);
        }
    }

    public void LoadExample()
    {
        CloseAdding();
        StopReading();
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
        const string Options = "BookstoreOptions.cs";
        _codeRoot = string.Empty;
        var code = CodeSettings.FromReads(
        [
            new("ConnectionStrings:Bookstore", false, SettingNeed.Required, "The code throws without it", "Program.cs", 8),
            new("Bookstore:PageSize", false, SettingNeed.Expected, "BookstoreOptions.PageSize (int): zero without a value", Options, 7),
            new("Bookstore:ApiKey", false, SettingNeed.Required, "BookstoreOptions.ApiKey (string): marked [Required]", Options, 10),
            new("Bookstore:Cache:Minutes", false, SettingNeed.Optional, "CacheOptions.Minutes (int): it has a default", Options, 20),
            new("Bookstore:Mail:Host", false, SettingNeed.Expected, "MailOptions.Host (string): empty without a value", Options, 26),
        ]);
        SetCode(code, new HashSet<string>(), string.Empty, [new("Bookstore:Mail:Host", "smtp.example.com"), new("Bookstore:ApiKey", "example-key")], key => code.Of(key).Use == SettingUse.Read);
        LibraryEnvironment = "Production";
        AddLibrary("BookstoreDb\tServer=sql.example.com;Database=Bookstore\nBookstore.Currrency\tUSD");
    }
}
