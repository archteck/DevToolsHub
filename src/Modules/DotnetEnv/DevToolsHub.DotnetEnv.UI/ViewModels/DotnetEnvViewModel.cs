using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.DotnetEnv.UI.ViewModels;

public sealed partial class DotnetEnvViewModel : ViewModelBase
{
    private readonly IDotnetCli _cli;
    private readonly IToolHost _host;

    internal IToolHost Host => _host;
    private readonly SettingsStore _settingsStore;
    private readonly RemovalPlanner _planner;
    private readonly Action<RemovalTarget> _delete;
    private AppSettings _settings = new();
    private Dictionary<DotnetVersion, IReadOnlyList<string>> _sdkUsage = [];

    private bool _initialized;

    public DotnetEnvViewModel(IToolHost host, IDotnetCli cli, RemovalPlanner planner, Action<RemovalTarget> delete,
        string? legacySettingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _cli = cli;
        _settingsStore = new SettingsStore(host.Settings, legacySettingsPath);
        _planner = planner;
        _delete = delete;
    }

    public ObservableCollection<SdkItemViewModel> Sdks { get; } = [];

    public ObservableCollection<RuntimeItemViewModel> Runtimes { get; } = [];

    public ObservableCollection<GlobalJsonUsageViewModel> ScanResults { get; } = [];

    /// <summary>Set by the view: shows the removal plan and returns true when the user confirms.</summary>
    public Func<RemovalPlan, Task<bool>>? ConfirmRemoval { get; set; }

    [ObservableProperty] private string _statusMessage = "Ready.";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _dotnetPath = string.Empty;
    [ObservableProperty] private string _defaultSdkText = string.Empty;
    [ObservableProperty] private string _summaryText = string.Empty;
    [ObservableProperty] private string? _loadError;
    [ObservableProperty] private int _selectedCount;

    // global.json check for one folder
    [ObservableProperty] private string? _folderPath;
    [ObservableProperty] private bool _hasFolderResult;
    [ObservableProperty] private string _globalJsonPathText = string.Empty;
    [ObservableProperty] private string _globalJsonSummary = string.Empty;
    [ObservableProperty] private string _resolutionText = string.Empty;
    [ObservableProperty] private bool _resolutionSucceeded;
    [ObservableProperty] private string _resolutionWarnings = string.Empty;
    [ObservableProperty] private string _dotnetSaysText = string.Empty;

    // global.json scan of a projects folder
    [ObservableProperty] private string? _projectRoot;
    [ObservableProperty] private string _scanSummary = "Scan a folder that holds your repositories to see which SDKs they need.";

    public bool HasSelection => SelectedCount > 0;

    partial void OnSelectedCountChanged(int value) => OnPropertyChanged(nameof(HasSelection));

    /// <summary>Loads everything at startup: installed versions, the last folder and the last scan.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _settings = _settingsStore.Load();
        FolderPath = _settings.LastFolder;
        ProjectRoot = _host.Workspace.Adopt(_settings.ProjectRoots.FirstOrDefault());
        _host.Workspace.FolderChanged += OnWorkspaceFolderChanged;

        await RefreshAsync();
        if (!string.IsNullOrWhiteSpace(ProjectRoot) && Directory.Exists(ProjectRoot))
        {
            await ScanAsync();
        }

        if (!string.IsNullOrWhiteSpace(FolderPath) && Directory.Exists(FolderPath))
        {
            await CheckFolderAsync();
        }
    }

    // ---------------------------------------------------------------- workspace

    /// <summary>The workspace changed (in the side bar or another tool): scan the new folder.</summary>
    private async void OnWorkspaceFolderChanged(object? sender, EventArgs e)
    {
        var folder = _host.Workspace.Folder;
        if (folder is null || Workspace.SamePath(folder, ProjectRoot) || IsBusy)
        {
            return;
        }

        ProjectRoot = folder;
        await ScanAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        StatusMessage = "Reading installed SDKs and runtimes...";
        try
        {
            DotnetPath = _cli.DotnetPath;
            var sdkResult = await _cli.RunAsync(null, ["--list-sdks"]);
            var runtimeResult = await _cli.RunAsync(null, ["--list-runtimes"]);
            if (!sdkResult.Succeeded && !runtimeResult.Succeeded)
            {
                LoadError = sdkResult.Message.Length > 0 ? sdkResult.Message : "dotnet could not be run.";
            }
            else
            {
                LoadError = null;
            }

            var sdks = sdkResult.Succeeded ? DotnetListParser.ParseSdks(sdkResult.Output) : [];
            var runtimes = runtimeResult.Succeeded ? DotnetListParser.ParseRuntimes(runtimeResult.Output) : [];

            Sdks.Clear();
            foreach (var sdk in sdks.OrderByDescending(s => s.Version))
            {
                var item = new SdkItemViewModel(sdk);
                item.PropertyChanged += OnItemPropertyChanged;
                Sdks.Add(item);
            }

            Runtimes.Clear();
            foreach (var runtime in runtimes.OrderBy(r => r.Name, StringComparer.Ordinal).ThenByDescending(r => r.Version))
            {
                var item = new RuntimeItemViewModel(runtime);
                item.PropertyChanged += OnItemPropertyChanged;
                Runtimes.Add(item);
            }

            MarkSuperseded();
            var defaultSdk = SdkResolver.Resolve(null, sdks.Select(s => s.Version)).Selected;
            foreach (var item in Sdks)
            {
                item.IsDefault = item.Sdk.Version == defaultSdk;
            }

            DefaultSdkText = defaultSdk is null ? "No SDK installed" : $"Default SDK {defaultSdk}";
            ApplyUsage();
            UpdateSelectedCount();
            UpdateSummary();
            StatusMessage = LoadError is null
                ? $"Found {Sdks.Count} SDK(s) and {Runtimes.Count} runtime(s)."
                : $"Couldn't list .NET installs: {LoadError}";

            // Installed SDKs changed: resolutions might too.
            if (HasFolderResult)
            {
                await CheckFolderAsync();
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void MarkSuperseded()
    {
        foreach (var item in Sdks)
        {
            var v = item.Sdk.Version;
            item.SupersededBy = Sdks.Select(s => s.Sdk.Version)
                .Where(o => o.Major == v.Major && o.Minor == v.Minor && o.FeatureBand == v.FeatureBand && o > v)
                .Max();
        }

        foreach (var item in Runtimes)
        {
            var r = item.Runtime;
            item.SupersededBy = Runtimes.Select(o => o.Runtime)
                .Where(o => o.Name == r.Name && o.Version.Major == r.Version.Major && o.Version.Minor == r.Version.Minor
                            && o.Version > r.Version)
                .Select(o => o.Version)
                .Max();
        }
    }

    private void UpdateSummary()
    {
        var oldSdks = Sdks.Count(s => s.IsRemovalCandidate);
        var oldRuntimes = Runtimes.Count(r => r.IsSuperseded);
        SummaryText = oldSdks + oldRuntimes == 0
            ? "Nothing superseded: every SDK and runtime is the newest patch of its band or channel."
            : $"{oldSdks} SDK(s) and {oldRuntimes} runtime(s) are superseded by a newer patch and not used by any scanned global.json.";
    }

    [RelayCommand]
    private async Task CheckFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(FolderPath) || !Directory.Exists(FolderPath))
        {
            StatusMessage = "Pick an existing folder first.";
            return;
        }

        var folder = FolderPath;
        var installed = Sdks.Select(s => s.Sdk.Version).ToList();
        var path = GlobalJsonReader.Find(folder);
        var file = path is null ? null : GlobalJsonReader.Load(path);
        var resolution = SdkResolver.Resolve(file, installed);

        GlobalJsonPathText = path ?? "No global.json in this folder or any parent folder.";
        GlobalJsonSummary = file is null ? string.Empty : Describe(file);
        ResolutionSucceeded = resolution.Succeeded;
        ResolutionText = resolution.Selected is null
            ? $"No SDK found. {resolution.Explanation}"
            : $"SDK {resolution.Selected}. {resolution.Explanation}";
        ResolutionWarnings = string.Join(Environment.NewLine, resolution.Warnings);

        // What dotnet itself answers in that folder: the final word, and a check on the rules above.
        var says = await _cli.RunAsync(folder, ["--version"]);
        var actual = says.Succeeded ? says.Output.Trim() : null;
        DotnetSaysText = actual is null
            ? $"dotnet --version failed here: {FirstLines(says.Message, 4)}"
            : string.Equals(actual, resolution.Selected?.ToString(), StringComparison.Ordinal)
                ? $"dotnet --version here: {actual} (matches)"
                : $"dotnet --version here: {actual}";
        HasFolderResult = true;

        _settings.LastFolder = folder;
        _settingsStore.Save(_settings);
        StatusMessage = $"Checked {folder}.";
    }

    private static string Describe(GlobalJsonFile file)
    {
        var lines = new List<string>();
        if (file.ParseError is not null)
        {
            lines.Add(file.ParseError);
        }

        if (!file.HasSdkSection)
        {
            lines.Add("No \"sdk\" section.");
        }

        if (file.VersionText is not null)
        {
            lines.Add($"version: {file.VersionText}");
        }

        lines.Add($"rollForward: {file.RollForward ?? (file.VersionText is null ? "(not set)" : "(not set, so patch)")}");
        lines.Add($"allowPrerelease: {(file.AllowPrerelease is { } pre ? (pre ? "true" : "false") : "(not set, so true)")}");
        if (file.Paths.Count > 0)
        {
            lines.Add($"paths: {string.Join(", ", file.Paths)}");
        }

        if (file.ErrorMessage is not null)
        {
            lines.Add($"errorMessage: {file.ErrorMessage}");
        }

        if (file.TestRunner is not null)
        {
            lines.Add($"test.runner: {file.TestRunner}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string FirstLines(string text, int count) =>
        string.Join(Environment.NewLine, text.Split('\n', StringSplitOptions.TrimEntries).Where(l => l.Length > 0).Take(count));

    /// <summary>Forgets the scanned folder and its global.json list.</summary>
    [RelayCommand]
    private void CloseFolder()
    {
        if (IsBusy)
        {
            return;
        }

        ScanResults.Clear();
        ProjectRoot = null;
        _settings.ProjectRoots = [];
        _settingsStore.Save(_settings);
        ScanSummary = "Scan a folder that holds your repositories to see which SDKs they need.";
        StatusMessage = "Folder closed.";
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (string.IsNullOrWhiteSpace(ProjectRoot) || !Directory.Exists(ProjectRoot))
        {
            StatusMessage = "Pick an existing folder to scan first.";
            return;
        }

        var root = ProjectRoot;
        IsBusy = true;

        // Before the scan: at its end it would undo a folder picked meanwhile.
        _host.Workspace.SetFolder(root);
        StatusMessage = $"Scanning {root} for global.json files...";
        try
        {
            var installed = Sdks.Select(s => s.Sdk.Version).ToList();
            var results = await Task.Run(() => GlobalJsonScanner.Scan(root)
                .Select(GlobalJsonReader.Load)
                .Select(f => new GlobalJsonUsageViewModel(f, SdkResolver.Resolve(f, installed), root))
                .ToList());

            ScanResults.Clear();
            foreach (var result in results)
            {
                ScanResults.Add(result);
            }

            _sdkUsage = results
                .Where(r => r.Resolution.Selected is not null)
                .GroupBy(r => r.Resolution.Selected!)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(r => r.File.FilePath).ToList());
            ApplyUsage();
            UpdateSummary();

            var failing = results.Count(r => !r.Succeeded);
            ScanSummary = results.Count == 0
                ? $"No global.json under {root}. Projects there use the default SDK."
                : $"{results.Count} global.json file(s) under {root}" + (failing == 0 ? "." : $", {failing} without a matching SDK.");
            StatusMessage = ScanSummary;

            _settings.ProjectRoots = [root];
            _settingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Scan failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyUsage()
    {
        foreach (var item in Sdks)
        {
            item.UsedBy = _sdkUsage.TryGetValue(item.Sdk.Version, out var files) ? files : [];
        }
    }

    [RelayCommand]
    private void SelectSuperseded()
    {
        foreach (var item in Sdks)
        {
            item.IsSelected = item.IsRemovalCandidate;
        }

        foreach (var item in Runtimes)
        {
            item.IsSelected = item.IsSuperseded;
        }

        StatusMessage = SelectedCount == 0
            ? "Nothing to select: no superseded SDK or runtime."
            : $"Selected {SelectedCount} superseded item(s). Review them, then choose Remove.";
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var item in Sdks)
        {
            item.IsSelected = false;
        }

        foreach (var item in Runtimes)
        {
            item.IsSelected = false;
        }
    }

    public Task<RemovalPlan> BuildRemovalPlanAsync()
    {
        // Snapshot on the UI thread; the planner asks the package manager or the registry, so it runs off it.
        var targets = Sdks.Where(s => s.IsSelected).Select(s => RemovalTarget.From(s.Sdk))
            .Concat(Runtimes.Where(r => r.IsSelected).Select(r => RemovalTarget.From(r.Runtime)))
            .ToList();
        var installed = Sdks.Select(s => s.Sdk).ToList();
        var usage = _sdkUsage;
        return Task.Run(() => _planner.Plan(targets, installed, usage));
    }

    [RelayCommand]
    private async Task RemoveSelectedAsync()
    {
        if (SelectedCount == 0)
        {
            StatusMessage = "Select the SDKs or runtimes to remove first.";
            return;
        }

        IsBusy = true;
        StatusMessage = "Checking how each version was installed...";
        RemovalPlan plan;
        try
        {
            plan = await BuildRemovalPlanAsync();
        }
        finally
        {
            IsBusy = false;
        }

        if (ConfirmRemoval is null || !await ConfirmRemoval(plan))
        {
            StatusMessage = plan.UninstallerSteps.Any()
                ? "If you started an uninstaller, press Refresh (F5) when it finishes."
                : "Removal cancelled.";
            return;
        }

        var direct = plan.DirectSteps.ToList();
        if (direct.Count == 0)
        {
            StatusMessage = "Nothing removed by the app: finish the steps shown, then Refresh (F5).";
            return;
        }

        IsBusy = true;
        var failures = new List<string>();
        try
        {
            foreach (var step in direct)
            {
                StatusMessage = $"Removing {step.Target.Label}...";
                try
                {
                    await Task.Run(() => _delete(step.Target));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    failures.Add($"{step.Target.Label}: {ex.Message}");
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        await RefreshAsync();
        var removed = direct.Count - failures.Count;
        var manual = plan.ManualSteps.Count();
        StatusMessage = failures.Count == 0
            ? $"Removed {removed} item(s)." + (manual > 0 ? $" {manual} more need the steps shown." : string.Empty)
            : $"Removed {removed}, failed {failures.Count}: {string.Join("; ", failures)}";
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SdkItemViewModel.IsSelected))
        {
            UpdateSelectedCount();
        }
    }

    private void UpdateSelectedCount() =>
        SelectedCount = Sdks.Count(s => s.IsSelected) + Runtimes.Count(r => r.IsSelected);

    /// <summary>Messages also show in the hub's status toast.</summary>
    partial void OnStatusMessageChanged(string value)
    {
        if (value.Length > 0 && value != "Ready.")
        {
            _host.Notifier.ShowInfo(value);
        }
    }
}
