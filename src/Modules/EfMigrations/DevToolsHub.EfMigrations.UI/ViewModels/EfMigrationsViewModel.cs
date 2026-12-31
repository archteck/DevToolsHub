using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.EfMigrations.Core.Models;
using DevToolsHub.Abstractions;
using DevToolsHub.EfMigrations.Core.Services;

namespace DevToolsHub.EfMigrations.UI.ViewModels;

public sealed partial class EfMigrationsViewModel : ViewModelBase, IDisposable, IShowsTarget
{
    public const int OutputTab = 0;
    public const int CodeTab = 1;
    public const int ScriptTab = 2;
    public const int RisksTab = 3;
    private const int MaxLogLines = 5000;
    private const int MaxRisksInQuestion = 6;

    private readonly IToolHost _host;
    private readonly SettingsStore _settingsStore;
    private readonly IEfRunner _runner;
    private readonly Action<Action> _post;
    private readonly List<ContextItemViewModel> _allItems = [];
    private readonly Dictionary<string, ToolStatus> _toolStatus = new(StringComparer.Ordinal);
    private IReadOnlyList<EfProject> _projects = [];
    private AppSettings _settings = new();
    private string _scannedRoot = string.Empty;
    private CancellationTokenSource? _running;
    private bool _opening;

    private bool _initialized;
    private bool _isSqlServer = true;
    private CancellationTokenSource? _readingRisks;

    public EfMigrationsViewModel(IToolHost host, IEfRunner runner, Action<Action>? post = null, string? legacySettingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _settingsStore = new SettingsStore(host.Settings, legacySettingsPath);
        Confirm = host.Dialogs.ConfirmAsync;
        _runner = runner;
        _post = post ?? (a => Dispatcher.UIThread.Post(a));
    }

    /// <summary>The left list, after the filter.</summary>
    public ObservableCollection<ContextItemViewModel> Contexts { get; } = [];

    /// <summary>Migrations of the open DbContext, oldest first.</summary>
    public ObservableCollection<MigrationRowViewModel> Migrations { get; } = [];

    public ObservableCollection<EfProject> StartupCandidates { get; } = [];

    public ObservableCollection<string> Frameworks { get; } = [];

    public ObservableCollection<ScriptPoint> ScriptFromPoints { get; } = [];

    public ObservableCollection<ScriptPoint> ScriptToPoints { get; } = [];

    public ObservableCollection<OutputLineViewModel> Log { get; } = [];

    /// <summary>What applying the selected migration can do to the data.</summary>
    public ObservableCollection<RiskItemViewModel> ApplyRisks { get; } = [];

    /// <summary>What reverting the selected migration can do to the data.</summary>
    public ObservableCollection<RiskItemViewModel> RevertRisks { get; } = [];

    /// <summary>Set by the view: asks a yes/no question (title, message, confirm button) and returns true on yes.</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    [ObservableProperty] private string _statusMessage = "Ready.";

    // Scan
    [ObservableProperty] private string? _projectRoot;
    [ObservableProperty] private string? _contextFilter;
    [ObservableProperty] private string _scanSummary = "Scan a folder that holds your repositories to find the projects that use EF Core.";
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private ContextItemViewModel? _selectedContext;

    // Open context
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasContext), nameof(CanRun))]
    private ContextItemViewModel? _openContext;
    [ObservableProperty] private string _contextDetails = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RunOptionsText), nameof(RunOptionsTip))]
    private EfProject? _selectedStartup;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RunOptionsTip))]
    private string? _selectedFramework;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RunOptionsText), nameof(RunOptionsTip))]
    private string? _environmentName;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RunOptionsTip))]
    private string? _connection;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RunOptionsTip))]
    private bool _build = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(RunOptionsTip))]
    private string? _startupWarning;

    /// <summary>The version to add the missing package in: the one of EF Core here. Null when it can't be read.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanAddDesign))]
    private string? _designVersion;

    public bool CanAddDesign => DesignVersion is not null;
    [ObservableProperty] private bool _showsRunOptions;
    [ObservableProperty] private MigrationRowViewModel? _selectedMigration;
    [ObservableProperty] private string _migrationsSummary = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NewMigrationError))]
    private string _newMigrationName = string.Empty;
    [ObservableProperty] private string _migrationCode = string.Empty;
    [ObservableProperty] private string? _migrationCodePath;
    [ObservableProperty] private int _selectedTab;

    // Risks
    [ObservableProperty] private string _risksSummary = string.Empty;
    [ObservableProperty] private string _risksHeader = "Risks";

    // dotnet-ef
    [ObservableProperty] private string _toolText = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanRun))]
    private bool _toolMissing;
    [ObservableProperty] private string? _toolManifest;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(InstallToolLabel))]
    private bool _toolBroken;

    // Running
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanRun))]
    private bool _isRunning;
    [ObservableProperty] private string? _lastCommand;

    // Script
    [ObservableProperty] private ScriptPoint? _scriptFrom;
    [ObservableProperty] private ScriptPoint? _scriptTo;
    [ObservableProperty] private bool _idempotent = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasScript))]
    private string _scriptText = string.Empty;
    [ObservableProperty] private string? _scriptRisks;

    public bool HasContext => OpenContext is not null;

    public bool CanRun => HasContext && !IsRunning && !ToolMissing;

    /// <summary>The environment and the startup project of the commands, for the button that opens the rest.</summary>
    public string RunOptionsText => $"{RunsIn} · {SelectedStartup?.Name ?? "pick a startup project"}";

    /// <summary>All of how dotnet ef runs, a line each. A connection string is only said to be there, never shown.</summary>
    public string RunOptionsTip => string.Join('\n',
        new[]
        {
            $"Startup project: {SelectedStartup?.Name ?? "none"}",
            $"Environment: {RunsIn}",
            string.IsNullOrWhiteSpace(Connection) ? "Connection: from the app's configuration" : "Connection: the one typed here",
            string.IsNullOrEmpty(SelectedFramework) ? null : $"Framework: {SelectedFramework}",
            Build ? "Builds first" : "Doesn't build first",
            StartupWarning,
        }.Where(line => line is not null));

    private string RunsIn => string.IsNullOrWhiteSpace(EnvironmentName) ? "Development" : EnvironmentName.Trim();

    [RelayCommand]
    private void ToggleRunOptions() => ShowsRunOptions = !ShowsRunOptions;

    /// <summary>A global dotnet-ef that is there but doesn't run gets reinstalled (updated), not installed again.</summary>
    public string InstallToolLabel => ToolBroken ? "Reinstall dotnet-ef" : "Install dotnet-ef";

    public bool HasScript => ScriptText.Length > 0;

    public bool HasMigrations => Migrations.Count > 0;

    public bool HasApplyRisks => ApplyRisks.Count > 0;

    public bool HasRevertRisks => RevertRisks.Count > 0;

    /// <summary>The reading of the migrations that is going on, if any.</summary>
    internal Task RisksRead { get; private set; } = Task.CompletedTask;

    public bool HasFrameworks => Frameworks.Count > 0;

    /// <summary>Why the name in the Add box can't be used yet (empty box: no message).</summary>
    public string? NewMigrationError => OpenContext is null || NewMigrationName.Length == 0
        ? null
        : EfCommandBuilder.ValidateMigrationName(NewMigrationName, OpenContext.Context);

    /// <summary>Loads the last scan and context. Runs once, the first time the tool is shown.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _settings = _settingsStore.Load();
        Build = _settings.Build;
        Idempotent = _settings.IdempotentScripts;
        ProjectRoot = _host.Workspace.Adopt(_settings.ProjectRoot);
        _host.Workspace.FolderChanged += OnWorkspaceFolderChanged;
        if (_target is not null)
        {
            await ShowTargetAsync();
        }
        else if (!string.IsNullOrWhiteSpace(ProjectRoot))
        {
            await ScanAsync();
            if (_target is not null)
            {
                await ShowTargetAsync();
            }
            else if (_settings.LastContext is { } last && Contexts.FirstOrDefault(c => c.Key == last) is { } item)
            {
                SelectedContext = item;
            }
        }
    }

    private ToolTarget? _target;

    // A folder outside the workspace that another page asked to see: only this tool goes there.
    private string? _visited;

    /// <summary>The item is the code file of a migration: its context opens with it selected.</summary>
    public async Task ShowAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsRunning)
        {
            _host.Notifier.ShowInfo("A command is running: open this migration when it ends.");
            return;
        }

        // The first scan, still to come or in progress, shows it.
        _target = target;
        if (_initialized && !IsScanning)
        {
            await ShowTargetAsync();
        }
    }

    private async Task ShowTargetAsync()
    {
        if (_target is not { } target)
        {
            return;
        }

        if (!Workspace.IsIn(target.Folder, ProjectRoot))
        {
            ProjectRoot = _visited = target.Folder;
        }

        // Always read again: the migration may be newer than the last scan.
        await ScanAsync();
        _target = null;
        var found = _allItems.SelectMany(i => i.Context.Migrations.Select(m => (Item: i, Migration: m))).FirstOrDefault(m => Workspace.SamePath(m.Migration.CodePath, target.Item));
        if (found.Item is null)
        {
            return;
        }

        ContextFilter = null;
        _opening = true;
        SelectedContext = found.Item;
        _opening = false;
        if (!ReferenceEquals(OpenContext, found.Item))
        {
            // Not waiting for the check of dotnet-ef at the end: the migrations are there before it.
            _ = OpenAsync(found.Item, null);
        }

        SelectedMigration = Migrations.FirstOrDefault(m => m.Migration.Id == found.Migration.Id);
        SelectedTab = RisksTab;
    }

    // ---------------------------------------------------------------- scanning

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (string.IsNullOrWhiteSpace(ProjectRoot) || !Directory.Exists(ProjectRoot))
        {
            ScanSummary = string.IsNullOrWhiteSpace(ProjectRoot)
                ? "Pick the folder that holds your repositories."
                : $"{ProjectRoot} doesn't exist.";
            return;
        }

        if (!Workspace.SamePath(ProjectRoot, _visited))
        {
            // Before the scan: at its end it would undo a folder picked meanwhile.
            _host.Workspace.SetFolder(ProjectRoot);
        }

        var keep = OpenContext?.Key;
        await RescanAsync(keep);
        _settings.ProjectRoot = _scannedRoot;
        _settingsStore.Save(_settings);
    }

    // ---------------------------------------------------------------- workspace

    /// <summary>The workspace changed (in the side bar or another tool): scan the new folder.</summary>
    private async void OnWorkspaceFolderChanged(object? sender, EventArgs e)
    {
        var folder = _host.Workspace.Folder;
        if (folder is null || Workspace.SamePath(folder, ProjectRoot) || IsRunning || IsScanning)
        {
            return;
        }

        ProjectRoot = folder;
        await ScanAsync();
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await _host.Dialogs.PickFolderAsync("Pick the folder that holds your repositories", ProjectRoot) is { } path)
        {
            ProjectRoot = path;
            await ScanCommand.ExecuteAsync(null);
        }
    }

    /// <summary>Forgets the folder: the contexts and migrations go, and it isn't scanned at the next start.</summary>
    [RelayCommand]
    private void CloseFolder()
    {
        if (IsRunning || IsScanning)
        {
            StatusMessage = "Wait for the running command to finish.";
            return;
        }

        _projects = [];
        _allItems.Clear();
        _scannedRoot = string.Empty;
        SelectedContext = null;
        CloseContext();
        ApplyFilter();
        ProjectRoot = null;
        _settings.ProjectRoot = null;
        _settings.LastContext = null;
        _settingsStore.Save(_settings);
        ScanSummary = "Scan a folder that holds your repositories to find the projects that use EF Core.";
        StatusMessage = "Folder closed.";
    }

    /// <summary>Scans again and opens <paramref name="keepKey"/> again, keeping known database states.</summary>
    private async Task RescanAsync(string? keepKey, IReadOnlyDictionary<string, MigrationState>? states = null)
    {
        var root = Path.GetFullPath(ProjectRoot!);
        try
        {
            IsScanning = true;
            StatusMessage = string.Empty;
            _projects = await Task.Run(() => ProjectScanner.Scan(root));
            _scannedRoot = root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Scan failed: {ex.Message}";
            return;
        }
        finally
        {
            IsScanning = false;
        }

        _allItems.Clear();
        foreach (var project in _projects)
        {
            _allItems.AddRange(project.Contexts.Select(c => new ContextItemViewModel(project, c, root)));
        }

        var contextCount = _allItems.Count;
        var projectCount = _projects.Count(p => p.Contexts.Count > 0);
        ScanSummary = contextCount == 0
            ? _projects.Count == 0
                ? "No project under this folder uses EF Core."
                : $"{_projects.Count(p => p.ReferencesEf)} project(s) reference EF Core, but no DbContext class was found."
            : $"{contextCount} DbContext(s) in {projectCount} project(s).";
        StatusMessage = "Ready.";

        ApplyFilter();
        var item = keepKey is null ? null : _allItems.FirstOrDefault(i => i.Key == keepKey);
        if (item is null)
        {
            SelectedContext = null;
            CloseContext();
            return;
        }

        if (!Contexts.Contains(item))
        {
            ContextFilter = null;
        }

        // Re-open even when the same item is picked again: the scan made new objects.
        _opening = true;
        SelectedContext = item;
        _opening = false;
        await OpenAsync(item, states);
    }

    partial void OnContextFilterChanged(string? value) => ApplyFilter();

    private void ApplyFilter()
    {
        var selected = SelectedContext;
        Contexts.Clear();
        foreach (var item in _allItems.Where(i => i.Matches(ContextFilter)))
        {
            Contexts.Add(item);
        }

        if (selected is not null && Contexts.Contains(selected))
        {
            _opening = true;
            SelectedContext = selected;
            _opening = false;
        }
    }

    partial void OnSelectedContextChanged(ContextItemViewModel? value)
    {
        if (_opening || value is null || ReferenceEquals(value, OpenContext))
        {
            return;
        }

        _ = OpenAsync(value, null);
    }

    // ---------------------------------------------------------------- open context

    private void CloseContext()
    {
        OpenContext = null;
        Migrations.Clear();
        StartupCandidates.Clear();
        Frameworks.Clear();
        MigrationCode = string.Empty;
        MigrationCodePath = null;
        _readingRisks?.Cancel();
        ShowRisks(null);
        OnPropertyChanged(nameof(HasMigrations));
    }

    private async Task OpenAsync(ContextItemViewModel item, IReadOnlyDictionary<string, MigrationState>? states)
    {
        _opening = true;
        try
        {
            var sameContext = OpenContext?.Key == item.Key;
            OpenContext = item;
            var project = item.Project;
            var ctx = item.Context;

            Migrations.Clear();
            foreach (var m in ctx.Migrations)
            {
                Migrations.Add(new MigrationRowViewModel(m)
                {
                    State = states?.GetValueOrDefault(m.Id) ?? MigrationState.Unknown,
                });
            }

            OnPropertyChanged(nameof(HasMigrations));
            OnPropertyChanged(nameof(NewMigrationError));
            SelectedMigration = null;
            MigrationCode = string.Empty;
            MigrationCodePath = null;
            ShowRisks(null);

            var details = new List<string> { project.Name };
            if (project.EfVersion is { } v)
            {
                details.Add($"EF Core {v}");
            }

            if (ctx.Migrations.Count > 0 && Path.GetDirectoryName(ctx.Migrations[^1].DesignerPath) is { } folder)
            {
                details.Add($"migrations in {Path.GetRelativePath(project.Directory, folder)}");
            }

            ContextDetails = string.Join("  ·  ", details);

            StartupCandidates.Clear();
            foreach (var candidate in StartupProjects.Candidates(project, _projects))
            {
                StartupCandidates.Add(candidate);
            }

            var savedStartup = _settings.StartupProjects.GetValueOrDefault(project.ProjectPath);
            SelectedStartup = StartupCandidates.FirstOrDefault(c => c.ProjectPath == savedStartup) ?? StartupCandidates.FirstOrDefault();
            UpdateStartupDetails();
            EnvironmentName = _settings.Environments.GetValueOrDefault(project.ProjectPath);
            if (!sameContext)
            {
                Connection = null;
                ScriptText = string.Empty;
                ScriptRisks = null;
            }

            RebuildScriptPoints();
            UpdateMigrationsSummary();
            _settings.LastContext = item.Key;
            _settingsStore.Save(_settings);
        }
        finally
        {
            _opening = false;
        }

        RisksRead = ReadRisksAsync(item.Context);
        await CheckToolAsync(force: false);
    }

    // ---------------------------------------------------------------- risks

    /// <summary>Reads what every migration does, away from the UI: a context can have hundreds.</summary>
    private async Task ReadRisksAsync(DbContextInfo context)
    {
        _readingRisks?.Cancel();
        using var reading = new CancellationTokenSource();
        _readingRisks = reading;
        var token = reading.Token;
        var rows = Migrations.ToList();
        try
        {
            var (sqlServer, risks) = await Task.Run(() =>
            {
                var isSqlServer = MigrationAnalyzer.IsSqlServer(context);
                var read = new List<MigrationRisks>();
                foreach (var row in rows)
                {
                    token.ThrowIfCancellationRequested();
                    read.Add(MigrationAnalyzer.Read(row.Migration, isSqlServer));
                }

                return (isSqlServer, read);
            }, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _isSqlServer = sqlServer;
            for (var i = 0; i < rows.Count; i++)
            {
                rows[i].Risks = risks[i];
            }

            ShowRisks(SelectedMigration);
        }
        catch (OperationCanceledException)
        {
            // Another context was opened, or the tool closed.
        }
        finally
        {
            if (ReferenceEquals(_readingRisks, reading))
            {
                _readingRisks = null;
            }
        }
    }

    private void ShowRisks(MigrationRowViewModel? row)
    {
        ApplyRisks.Clear();
        RevertRisks.Clear();
        if (row?.Risks is { } risks)
        {
            foreach (var risk in risks.Up.OrderBy(r => r.Kind))
            {
                ApplyRisks.Add(new RiskItemViewModel(risk));
            }

            foreach (var risk in risks.Down.OrderBy(r => r.Kind))
            {
                RevertRisks.Add(new RiskItemViewModel(risk));
            }
        }

        RisksHeader = ApplyRisks.Count == 0 ? "Risks" : $"Risks ({ApplyRisks.Count})";
        var where = _isSqlServer ? string.Empty : " For databases other than SQL Server, only what deletes or overwrites data is checked, not what blocks tables.";
        RisksSummary = row is null
            ? "Pick a migration above to see what it can do to a database that already has data."
            : row.Risks is null
                ? "Reading the migration..."
                : (ApplyRisks.Count == 0
                    ? $"Nothing found in {row.Name} that deletes or changes data{(_isSqlServer ? " or blocks a table" : string.Empty)}."
                    : $"What {row.Name} does to tables that already have rows. How long a table stays blocked depends on how many it has.") + where;
        OnPropertyChanged(nameof(HasApplyRisks));
        OnPropertyChanged(nameof(HasRevertRisks));
    }

    /// <summary>The migrations an update goes through, in the order they run. Empty when the database wasn't checked.</summary>
    private (IReadOnlyList<MigrationFile> Migrations, bool Down) PlanOf(string? migration)
    {
        if (Migrations.All(m => m.IsUnknown))
        {
            return ([], false);
        }

        var target = migration switch
        {
            null => Migrations.Count - 1,
            "0" => -1,
            _ => Migrations.ToList().FindIndex(m => m.Id == migration),
        };
        var reverted = Migrations.Skip(target + 1).Where(m => m.IsApplied).Reverse().Select(m => m.Migration).ToList();
        return reverted.Count > 0
            ? (reverted, true)
            : (Migrations.Take(target + 1).Where(m => !m.IsApplied).Select(m => m.Migration).ToList(), false);
    }

    /// <summary>Reads the files again: they may have been edited since the list was made.</summary>
    private Task<IReadOnlyList<PlannedRisk>> ReadPlanAsync(IReadOnlyList<MigrationFile> migrations, bool down)
    {
        var context = OpenContext!.Context;
        return Task.Run(() => MigrationAnalyzer.ReadPlan(migrations, down, MigrationAnalyzer.IsSqlServer(context)));
    }

    /// <summary>"1 × deletes data, 2 × may fail".</summary>
    private static string Count(IReadOnlyList<PlannedRisk> risks) =>
        string.Join(", ", risks.GroupBy(r => r.Risk.Kind).OrderBy(g => g.Key).Select(g => $"{g.Count()} × {RiskItemViewModel.Label(g.Key).ToLowerInvariant()}"));

    /// <summary>The worst risks of an update, for the question before it.</summary>
    private static string Describe(IReadOnlyList<PlannedRisk> risks)
    {
        var lines = risks.OrderBy(r => r.Risk.Kind).Take(MaxRisksInQuestion)
            .Select(r => $"•  {RiskItemViewModel.Label(r.Risk.Kind)}: {r.Risk.Subject} ({r.Migration.Name})").ToList();
        if (risks.Count > lines.Count)
        {
            lines.Add($"•  and {risks.Count - lines.Count} more");
        }

        return $"Before you go on, if these tables have data:\n{string.Join("\n", lines)}\n\nThe Risks tab says what happens in each migration.";
    }

    partial void OnSelectedStartupChanged(EfProject? value)
    {
        if (_opening || value is null || OpenContext is null)
        {
            return;
        }

        UpdateStartupDetails();
        _settings.StartupProjects[OpenContext.Project.ProjectPath] = value.ProjectPath;
        _settingsStore.Save(_settings);
    }

    private void UpdateStartupDetails()
    {
        Frameworks.Clear();
        if (SelectedStartup is not { } startup)
        {
            StartupWarning = null;
            DesignVersion = null;
            SelectedFramework = null;
            return;
        }

        if (startup.TargetFrameworks.Count > 1)
        {
            foreach (var tf in startup.TargetFrameworks)
            {
                Frameworks.Add(tf);
            }
        }

        SelectedFramework = Frameworks.FirstOrDefault();
        OnPropertyChanged(nameof(HasFrameworks));
        DesignVersion = startup.ReferencesEfDesign ? null : startup.EfVersion ?? OpenContext?.Project.EfVersion;
        StartupWarning = startup.ReferencesEfDesign
            ? null
            : $"{startup.Name} doesn't reference Microsoft.EntityFrameworkCore.Design. dotnet ef needs it in the startup project (or the package came in another way and this is fine).";
    }

    /// <summary>Adds the package the startup project lacks, after asking.</summary>
    [RelayCommand]
    private async Task AddDesignPackageAsync()
    {
        if (OpenContext is not { } item || SelectedStartup is not { } startup || DesignVersion is not { } version || IsRunning)
        {
            return;
        }

        if (Confirm is null || !await Confirm("Add the package?",
                $"Adds {EfCommandBuilder.DesignPackage} {version} to {startup.Name}, the version of EF Core this project uses, and restores it. The version goes in Directory.Packages.props if the repository keeps them there. Nothing is committed.",
                "Add the package"))
        {
            return;
        }

        ShowsRunOptions = false;
        var states = CurrentStates();
        if ((await RunAsync(EfCommandBuilder.AddDesignPackage(startup, version))).Succeeded)
        {
            await RescanAsync(item.Key, states);
            StatusMessage = $"Added {EfCommandBuilder.DesignPackage} {version} to {startup.Name}.";
        }
    }

    partial void OnEnvironmentNameChanged(string? value)
    {
        if (_opening || OpenContext is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            _settings.Environments.Remove(OpenContext.Project.ProjectPath);
        }
        else
        {
            _settings.Environments[OpenContext.Project.ProjectPath] = value.Trim();
        }

        _settingsStore.Save(_settings);
    }

    partial void OnBuildChanged(bool value)
    {
        _settings.Build = value;
        _settingsStore.Save(_settings);
    }

    partial void OnIdempotentChanged(bool value)
    {
        _settings.IdempotentScripts = value;
        _settingsStore.Save(_settings);
    }

    partial void OnSelectedMigrationChanged(MigrationRowViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        var path = value.Migration.CodePath ?? value.Migration.DesignerPath;
        try
        {
            MigrationCode = File.ReadAllText(path);
            MigrationCodePath = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MigrationCode = $"Couldn't read {path}: {ex.Message}";
            MigrationCodePath = null;
        }

        // Once read, read again with the code: it may have been edited since.
        if (value.Risks is not null && MigrationCodePath is not null && value.Migration.CodePath is not null)
        {
            value.Risks = MigrationAnalyzer.Read(MigrationCode, _isSqlServer);
        }

        ShowRisks(value);
    }

    private void RebuildScriptPoints()
    {
        ScriptFromPoints.Clear();
        ScriptToPoints.Clear();
        ScriptFromPoints.Add(new ScriptPoint("Empty database", "0"));
        ScriptToPoints.Add(new ScriptPoint("Latest migration", null));
        foreach (var m in Migrations)
        {
            ScriptFromPoints.Add(new ScriptPoint(m.Name, m.Id));
            ScriptToPoints.Add(new ScriptPoint(m.Name, m.Id));
        }

        ScriptFrom = ScriptFromPoints[0];
        ScriptTo = ScriptToPoints[0];
    }

    private void UpdateMigrationsSummary()
    {
        var applied = Migrations.Count(m => m.IsApplied);
        var pending = Migrations.Count(m => m.IsPending);
        MigrationsSummary = Migrations.Count == 0
            ? "NO MIGRATIONS YET"
            : applied + pending == 0
                ? $"{Migrations.Count} MIGRATIONS  ·  DATABASE NOT CHECKED"
                : $"{Migrations.Count} MIGRATIONS  ·  {applied} APPLIED  ·  {pending} PENDING";
    }

    private EfTarget? Target(bool? build = null) =>
        OpenContext is { } item && SelectedStartup is { } startup
            ? new EfTarget(item.Project, item.Context, startup)
            {
                EnvironmentName = EnvironmentName,
                Connection = Connection,
                Build = build ?? Build,
                Framework = SelectedFramework,
            }
            : null;

    // ---------------------------------------------------------------- dotnet-ef

    private async Task CheckToolAsync(bool force)
    {
        if (OpenContext is not { } item)
        {
            return;
        }

        var dir = item.Project.Directory;
        ToolManifest = Core.Services.ToolManifest.FindWithDotnetEf(dir);
        var key = ToolManifest ?? "global";
        if (force || !_toolStatus.TryGetValue(key, out var status))
        {
            status = await DotnetEfTool.CheckAsync(_runner, dir, ToolManifest);
            _toolStatus[key] = status;

            // The check runs quietly; when it fails, its output is the only clue to why.
            if (status.State != ToolState.Ready)
            {
                if (Log.Count > 0)
                {
                    AppendLog(new OutputLine(OutputLevel.Info, string.Empty));
                }

                foreach (var line in status.Output)
                {
                    AppendLog(line);
                }
            }
        }

        var problem = status.Problem is { Length: > 0 } p ? $": {p}" : string.Empty;
        ToolMissing = status.State != ToolState.Ready;
        ToolBroken = status.State == ToolState.InstalledButFails;
        ToolText = status.State switch
        {
            ToolState.Ready when ToolManifest is null => $"dotnet-ef {status.Version}",
            ToolState.Ready => $"dotnet-ef {status.Version} (local tool)",
            ToolState.NotRestored =>
                $"This repository's tool manifest lists dotnet-ef, but it isn't restored. Restore the repository's tools ({Path.GetRelativePath(item.Project.RepoRoot, ToolManifest!)}).",
            ToolState.InstalledButFails =>
                $"dotnet-ef {status.InstalledVersion} is installed as a global tool, but dotnet ef doesn't run{problem}. The Output tab shows what it printed.",
            _ => "dotnet-ef isn't installed. It's the .NET tool that runs migrations: install it once for your user.",
        };
    }

    [RelayCommand]
    private async Task InstallToolAsync()
    {
        if (OpenContext is not { } item || IsRunning)
        {
            return;
        }

        var command = ToolManifest is not null
            ? EfCommandBuilder.RestoreTools(Path.GetDirectoryName(ToolManifest)!)
            : ToolBroken
                ? EfCommandBuilder.UpdateTool(item.Project.Directory)
                : EfCommandBuilder.InstallTool(item.Project.Directory);
        var result = await RunAsync(command);

        // An older SDK fails `tool install` when the tool is there already: that's what the user wanted anyway.
        if (result.Succeeded || (!result.Cancelled && DotnetEfTool.IsAlreadyInstalled(result.Lines)))
        {
            await CheckToolAsync(force: true);
            StatusMessage = ToolMissing ? "dotnet-ef still doesn't run: see the output." : $"Ready: {ToolText}.";
        }
    }

    [RelayCommand]
    private async Task UpdateToolAsync()
    {
        if (OpenContext is not { } item || IsRunning || ToolManifest is not null)
        {
            return;
        }

        if (await RunAsync(EfCommandBuilder.UpdateTool(item.Project.Directory)) is { Succeeded: true })
        {
            await CheckToolAsync(force: true);
            StatusMessage = $"Ready: {ToolText}.";
        }
    }

    // ---------------------------------------------------------------- commands

    /// <summary>Runs a command, streaming its output to the log.</summary>
    private async Task<RunResult> RunAsync(EfCommand command)
    {
        using var cts = new CancellationTokenSource();
        _running = cts;
        IsRunning = true;
        SelectedTab = OutputTab;
        LastCommand = command.DisplayText;
        StatusMessage = $"{command.Title}...";
        if (Log.Count > 0)
        {
            AppendLog(new OutputLine(OutputLevel.Info, string.Empty));
        }

        AppendLog(new OutputLine(OutputLevel.Command, "> " + command.DisplayText));
        try
        {
            // JSON (data lines) is for the app: the log shows what it means instead.
            var result = await _runner.RunAsync(command, line =>
            {
                if (line.Level != OutputLevel.Data)
                {
                    _post(() => AppendLog(line));
                }
            }, cts.Token);
            if (!result.Succeeded && !result.Cancelled)
            {
                StatusMessage = $"{command.Title} failed: {EfOutput.FirstError(result.Lines) ?? $"exit code {result.ExitCode}"}";
            }
            else if (result.Cancelled)
            {
                StatusMessage = $"{command.Title}: cancelled.";
            }

            return result;
        }
        finally
        {
            _running = null;
            IsRunning = false;
        }
    }

    private void AppendLog(OutputLine line)
    {
        Log.Add(new OutputLineViewModel(line));
        while (Log.Count > MaxLogLines)
        {
            Log.RemoveAt(0);
        }
    }

    [RelayCommand]
    private void Cancel() => _running?.Cancel();

    [RelayCommand]
    private void ClearLog() => Log.Clear();

    /// <summary>Asks the database which migrations it has.</summary>
    [RelayCommand]
    private Task CheckDatabaseAsync() => CheckDatabaseCoreAsync(build: null);

    private async Task CheckDatabaseCoreAsync(bool? build)
    {
        if (!CanRun || Target(build) is not { } target)
        {
            return;
        }

        var result = await RunAsync(EfCommandBuilder.ListMigrations(target));
        if (!result.Succeeded)
        {
            return;
        }

        var list = EfOutput.ParseMigrationList(result.Lines);
        if (list is null)
        {
            StatusMessage = "dotnet ef didn't return a migration list: see the output.";
            return;
        }

        var byId = list.ToDictionary(m => m.Id, StringComparer.Ordinal);
        foreach (var row in Migrations)
        {
            row.State = byId.TryGetValue(row.Id, out var s) && s.Applied is { } applied
                ? applied ? MigrationState.Applied : MigrationState.Pending
                : MigrationState.Unknown;
        }

        UpdateMigrationsSummary();
        foreach (var m in list)
        {
            AppendLog(new OutputLine(OutputLevel.Info, $"{(m.Applied switch { true => "applied ", false => "pending ", null => "unknown " })} {m.Id}"));
        }

        // The script tab starts from what the database has: the SQL of the pending migrations.
        if (Migrations.LastOrDefault(m => m.IsApplied) is { } lastApplied)
        {
            ScriptFrom = ScriptFromPoints.FirstOrDefault(p => p.Value == lastApplied.Id) ?? ScriptFrom;
        }

        var unknown = list.Any(m => m.Applied is null);
        var pending = Migrations.Count(m => m.IsPending);
        StatusMessage = unknown
            ? "Couldn't reach the database to see which migrations it has: see the output."
            : pending == 0
                ? "The database is up to date."
                : $"{pending} migration(s) not applied to the database yet.";
    }

    [RelayCommand]
    private async Task AddMigrationAsync()
    {
        if (!CanRun || OpenContext is not { } item || Target() is not { } target)
        {
            return;
        }

        var name = NewMigrationName.Trim();
        if (EfCommandBuilder.ValidateMigrationName(name, item.Context) is { } error)
        {
            StatusMessage = error;
            return;
        }

        var result = await RunAsync(EfCommandBuilder.AddMigration(target, name));
        if (!result.Succeeded)
        {
            return;
        }

        NewMigrationName = string.Empty;
        var states = CurrentStates();
        var known = states.Values.Any(s => s != MigrationState.Unknown);
        await RescanAsync(item.Key, states);
        if (known)
        {
            foreach (var row in Migrations.Where(r => !states.ContainsKey(r.Id)))
            {
                row.State = MigrationState.Pending;
            }

            UpdateMigrationsSummary();
        }

        SelectedMigration = Migrations.FirstOrDefault(m => m.Name == name) ?? Migrations.LastOrDefault();
        await RisksRead;
        var risky = SelectedMigration?.Worst is not null;
        StatusMessage = risky
            ? $"Added migration {name}. See what it does to the data before you apply it."
            : $"Added migration {name}. Look at its code before you apply it.";
        SelectedTab = risky ? RisksTab : CodeTab;
    }

    [RelayCommand]
    private async Task RemoveLastMigrationAsync()
    {
        if (!CanRun || OpenContext is not { } item || Target() is not { } target || Migrations.LastOrDefault() is not { } last)
        {
            return;
        }

        var force = last.IsApplied;
        var message = force
            ? $"{last.Name} is applied to the database. Remove it and revert it there first? Its Down code runs on the database, then its files are deleted and the model snapshot goes back one step."
            : last.IsUnknown
                ? $"Remove {last.Name}? Its files are deleted and the model snapshot goes back one step. If the database already has it, dotnet ef refuses: check the database first to revert it too."
                : $"Remove {last.Name}? Its files are deleted and the model snapshot goes back one step.";
        if (force && await ReadPlanAsync([last.Migration], down: true) is { Count: > 0 } risks)
        {
            message += "\n\n" + Describe(risks);
        }

        if (!await AskAsync("Remove migration", message, force ? "Revert and remove" : "Remove"))
        {
            return;
        }

        var states = CurrentStates();
        var result = await RunAsync(EfCommandBuilder.RemoveMigration(target, force));
        if (result.Succeeded)
        {
            await RescanAsync(item.Key, states);
            StatusMessage = $"Removed migration {last.Name}.";
        }
    }

    [RelayCommand]
    private Task UpdateToLatestAsync() => UpdateDatabaseAsync(null);

    [RelayCommand]
    private Task UpdateToSelectedAsync() =>
        SelectedMigration is { } selected ? UpdateDatabaseAsync(selected.Id) : Task.CompletedTask;

    [RelayCommand]
    private Task RevertAllAsync() => UpdateDatabaseAsync("0");

    private async Task UpdateDatabaseAsync(string? migration)
    {
        if (!CanRun || OpenContext is not { } item || Target() is not { } target)
        {
            return;
        }

        var (plan, down) = PlanOf(migration);
        var risks = plan.Count == 0 ? [] : await ReadPlanAsync(plan, down);
        if (!await AskAsync("Update database", UpdateMessage(item, migration, risks), migration == "0" ? "Revert all" : "Update database"))
        {
            return;
        }

        var result = await RunAsync(EfCommandBuilder.UpdateDatabase(target, migration));
        if (result.Succeeded)
        {
            // It just built: ask the database what it has now, without building again.
            await CheckDatabaseCoreAsync(build: false);
        }
    }

    /// <summary>What an update will do, as far as the app knows.</summary>
    internal string UpdateMessage(ContextItemViewModel item, string? migration, IReadOnlyList<PlannedRisk> risks)
    {
        var where = string.IsNullOrWhiteSpace(EnvironmentName) ? string.Empty : $" ({EnvironmentName.Trim()} environment)";
        var connection = string.IsNullOrWhiteSpace(Connection) ? "the connection string the app configures" : "the connection string you typed";
        var known = Migrations.Any(m => !m.IsUnknown);
        var lastApplied = known ? Migrations.Select((m, i) => (m, i)).LastOrDefault(x => x.m.IsApplied) : default;
        var lastAppliedIndex = known && lastApplied.m is not null ? lastApplied.i : -1;
        var targetIndex = migration switch
        {
            null => Migrations.Count - 1,
            "0" => -1,
            _ => Migrations.Select((m, i) => (m, i)).FirstOrDefault(x => x.m.Id == migration).i,
        };

        string what;
        if (!known)
        {
            what = migration switch
            {
                null => $"Apply every migration of {item.Context.Name} that the database doesn't have yet?",
                "0" => $"Revert every migration of {item.Context.Name}? Their Down code runs and can drop tables and columns with their data.",
                _ => $"Move the database to {Migrations.FirstOrDefault(m => m.Id == migration)?.Name ?? migration}? Later migrations, if applied, are reverted: their Down code can drop data.",
            };
        }
        else if (targetIndex < lastAppliedIndex)
        {
            var reverted = Migrations.Skip(targetIndex + 1).Take(lastAppliedIndex - targetIndex).Select(m => m.Name).ToList();
            what = $"Revert {reverted.Count} migration(s): {string.Join(", ", reverted)}? Their Down code runs and can drop tables and columns with their data.";
        }
        else
        {
            var applied = Migrations.Skip(lastAppliedIndex + 1).Take(targetIndex - lastAppliedIndex).Select(m => m.Name).ToList();
            what = applied.Count == 0
                ? "The database already has these migrations. Run the update anyway?"
                : $"Apply {applied.Count} migration(s): {string.Join(", ", applied)}?";
        }

        if (risks.Count > 0)
        {
            what += "\n\n" + Describe(risks);
        }
        else if (!known && migration != "0" && Migrations.Count(m => m.HasWorst) is > 0 and var risky)
        {
            what += $"\n\n{risky} of these migrations can delete or change data, fail or block tables. Check the database first (F6) to see which ones would run.";
        }

        return $"{what}\n\nThe database is the one {SelectedStartup?.Name} connects to{where}, with {connection}.";
    }

    [RelayCommand]
    private async Task GenerateScriptAsync()
    {
        if (!CanRun || Target() is not { } target)
        {
            return;
        }

        var folder = Path.Combine(Path.GetTempPath(), "EfMigrationsUI");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"script-{Guid.NewGuid():N}.sql");
        try
        {
            var result = await RunAsync(EfCommandBuilder.Script(target, ScriptFrom?.Value, ScriptTo?.Value, Idempotent, file));
            if (result.Succeeded && File.Exists(file))
            {
                ScriptRisks = await ScriptRisksAsync();
                ScriptText = await File.ReadAllTextAsync(file);
                SelectedTab = ScriptTab;
                StatusMessage = $"SQL script ready ({ScriptText.Split('\n').Length} lines). Save it or copy it from the SQL tab.";
            }
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A temp file left behind is harmless.
            }
        }
    }

    /// <summary>What the script between the two points does to the data, in one line; null when nothing was found.</summary>
    private async Task<string?> ScriptRisksAsync()
    {
        var rows = Migrations.ToList();
        var from = ScriptFrom?.Value is { } f && f != "0" ? rows.FindIndex(m => m.Id == f) : -1;
        var to = ScriptTo?.Value is { } t ? rows.FindIndex(m => m.Id == t) : rows.Count - 1;
        var down = to < from;
        var plan = down ? rows.Skip(to + 1).Take(from - to).Reverse() : rows.Skip(from + 1).Take(to - from);
        var risks = await ReadPlanAsync(plan.Select(m => m.Migration).ToList(), down);
        return risks.Count == 0 ? null : $"In this script: {Count(risks)}. In {string.Join(", ", risks.Select(r => r.Migration.Name).Distinct())}: pick the migration and see the Risks tab.";
    }

    /// <summary>Asks whether the model changed since the last migration (EF Core 8 and later).</summary>
    [RelayCommand]
    private async Task CheckModelChangesAsync()
    {
        if (!CanRun || OpenContext is not { } item || Target() is not { } target)
        {
            return;
        }

        if (item.Project.EfVersion is { } v && int.TryParse(v.Split('.')[0], System.Globalization.CultureInfo.InvariantCulture, out var major) && major < 8)
        {
            StatusMessage = $"Checking for model changes needs EF Core 8 or later (this project uses {v}).";
            return;
        }

        var result = await RunAsync(EfCommandBuilder.HasPendingModelChanges(target));
        if (result.Succeeded)
        {
            StatusMessage = "No model changes since the last migration.";
        }
        else if (!result.Cancelled && result.Lines.Any(l => l.Text.Contains("Changes have been made", StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = "The model has changes that no migration has yet: add a migration.";
        }
    }

    private Dictionary<string, MigrationState> CurrentStates() =>
        Migrations.ToDictionary(m => m.Id, m => m.State, StringComparer.Ordinal);

    private async Task<bool> AskAsync(string title, string message, string confirm) =>
        Confirm is not null && await Confirm(title, message, confirm);

    /// <summary>Writes the generated script to <paramref name="path"/>.</summary>
    public async Task SaveScriptAsync(string path)
    {
        try
        {
            await File.WriteAllTextAsync(path, ScriptText);
            StatusMessage = $"Saved the script to {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Couldn't save the script: {ex.Message}";
        }
    }

    /// <summary>The whole log as text, for the clipboard.</summary>
    public string LogText() => string.Join(Environment.NewLine, Log.Select(l => l.Text));

    /// <summary>Stops a running command (the window is closing).</summary>
    public void CancelRunning() => _running?.Cancel();

    public void Dispose()
    {
        CancelRunning();
        _readingRisks?.Cancel();
    }

    /// <summary>Messages also show in the hub's status toast.</summary>
    partial void OnStatusMessageChanged(string value)
    {
        if (value.Length > 0 && value != "Ready.")
        {
            _host.Notifier.ShowInfo(value);
        }
    }
}
