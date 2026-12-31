using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.Packages.UI.ViewModels;

/// <summary>Which packages the list shows.</summary>
public enum PackageFilter
{
    All,
    NeedsAttention,
    Outdated,
    Vulnerable,
    Deprecated,
    MixedVersions,
}

public sealed partial class PackagesViewModel : ViewModelBase, IDisposable, IShowsTarget
{
    private readonly IToolHost _host;
    private readonly SettingsStore _settingsStore;
    private readonly IPackageSource _source;
    private readonly NuGetConfigReader _configs;
    private readonly List<PackageRowViewModel> _allRows = [];
    private AppSettings _settings = new();
    private string? _scannedRoot;
    private int _generation;
    private bool _restoringSettings;

    private bool _initialized;

    // The package another tool sent the user to, and the repository it is about: only its places are ticked.
    private ToolTarget? _target;

    // A folder outside the workspace that another page asked to see: only this tool goes there.
    private string? _visited;
    private bool _showTarget;

    public PackagesViewModel(IToolHost host, IPackageSource source, NuGetConfigReader? configs = null,
        string? legacySettingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _settingsStore = new SettingsStore(host.Settings, legacySettingsPath);
        Confirm = host.Dialogs.ConfirmAsync;
        _source = source;
        _configs = configs ?? new NuGetConfigReader();
    }

    public static IReadOnlyList<string> FilterNames { get; } =
        ["All packages", "Needs attention", "Outdated", "Vulnerable", "Deprecated", "Mixed versions"];

    public static IReadOnlyList<string> LevelNames { get; } = ["patch versions", "minor versions", "major versions"];

    public ObservableCollection<ProjectItemViewModel> Projects { get; } = [];

    /// <summary>The package list, after the project, text and status filters.</summary>
    public ObservableCollection<PackageRowViewModel> Packages { get; } = [];

    /// <summary>Places that set the selected package's version.</summary>
    public ObservableCollection<SlotViewModel> Slots { get; } = [];

    /// <summary>Versions offered for the selected package, newest first.</summary>
    public ObservableCollection<string> TargetVersions { get; } = [];

    /// <summary>Set by the view: asks a yes/no question (title, message, confirm button) and returns true on yes.</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    internal IToolHost Host => _host;

    [ObservableProperty] private string _statusMessage = "Ready.";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _projectRoot;
    [ObservableProperty] private string? _packageFilterText;
    [ObservableProperty] private int _filterIndex;
    [ObservableProperty] private bool _includePrerelease;
    [ObservableProperty] private int _bulkLevelIndex = 1;
    [ObservableProperty] private ProjectItemViewModel? _selectedProject;
    [ObservableProperty] private string _summary = "Scan a folder to list the NuGet packages of its projects.";
    [ObservableProperty] private string _lookupProgress = string.Empty;
    [ObservableProperty] private string _feedsText = string.Empty;
    [ObservableProperty] private bool _canOpenNuGetOrg;

    // Azure Artifacts sign-in
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NeedsSignIn))]
    private string _signInText = string.Empty;
    [ObservableProperty] private string? _signInMessage;
    [ObservableProperty] private bool _isSigningIn;
    private readonly List<FeedSource> _signInFeeds = [];

    public bool NeedsSignIn => SignInText.Length > 0;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPackage))]
    private PackageRowViewModel? _selectedPackage;
    [ObservableProperty] private string _detailTitle = string.Empty;
    [ObservableProperty] private string _detailSubtitle = string.Empty;
    [ObservableProperty] private string? _detailNote;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanUpdateSelected))]
    private string? _selectedTarget;
    [ObservableProperty] private bool _canAlign;

    /// <summary>The right side shows the lines that change instead of the places of the package.</summary>
    [ObservableProperty] private bool _showChanges;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFileChanges))]
    private IReadOnlyList<PackageFileChangeViewModel> _fileChanges = [];
    [ObservableProperty] private PackageFileChangeViewModel? _selectedFileChange;
    [ObservableProperty] private string _changesTitle = string.Empty;
    [ObservableProperty] private string _changesNote = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasLastUpdate))]
    private IReadOnlyList<VersionFileChange> _lastUpdate = [];
    private bool _showLastUpdate;
    [ObservableProperty] private string _alignText = string.Empty;

    public bool HasPackage => SelectedPackage is not null;

    public bool HasScan => _scannedRoot is not null;

    /// <summary>The folder was read and no project in it has a package.</summary>
    public bool IsNothingFound => HasScan && _allRows.Count == 0;

    public bool CanUpdateSelected => SelectedPackage is not null && NuGetVersion.TryParse(SelectedTarget, out _)
                                                                 && Slots.Any(s => s is { IsSelected: true, IsEditable: true });

    public PackageFilter Filter => (PackageFilter)Math.Clamp(FilterIndex, 0, FilterNames.Count - 1);

    public UpdateLevel BulkLevel => (UpdateLevel)Math.Clamp(BulkLevelIndex, 0, 2);

    /// <summary>Loads the settings, scans the last folder, then checks for app updates.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _settings = _settingsStore.Load();
        _restoringSettings = true;
        IncludePrerelease = _settings.IncludePrerelease;
        BulkLevelIndex = Math.Clamp(_settings.BulkLevel, 0, 2);
        _restoringSettings = false;
        ProjectRoot = _host.Workspace.Adopt(_settings.ProjectRoot);
        _host.Workspace.FolderChanged += OnWorkspaceFolderChanged;
        if (!string.IsNullOrWhiteSpace(ProjectRoot) && Directory.Exists(ProjectRoot))
        {
            await ScanAsync();
        }
    }

    // ---------------------------------------------------------------- scanning

    [RelayCommand]
    private async Task ScanAsync() => await ScanCoreAsync(lookUp: true);

    /// <summary>Another tool found something in this package: shows it, whatever the filters were.</summary>
    public async Task ShowAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _showTarget = true;
        if (IsBusy || !_initialized)
        {
            // The list may be there already, with the feeds still to answer; if not, the scan shows it.
            ShowTarget();
        }
        else if (_scannedRoot is not null && IsUnder(target.Folder, _scannedRoot))
        {
            // Files may have changed since; what the feeds said is kept.
            await ScanCoreAsync(lookUp: false);
        }
        else
        {
            var isInside = _host.Workspace.Folder is { } workspace && IsUnder(target.Folder, workspace);
            _visited = isInside ? null : target.Folder;
            ProjectRoot = isInside ? _host.Workspace.Folder : target.Folder;
            await ScanAsync();
        }
    }

    private void ShowTarget()
    {
        if (!_showTarget || _target?.Item is not { } id || _allRows.Concat(_insideRows).FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } row)
        {
            return;
        }

        _showTarget = false;
        FilterIndex = (int)PackageFilter.All;
        PackageFilterText = row.Id;
        SelectedProject = Projects.Count > 0 ? Projects[0] : null;
        ShowChanges = false;
        SelectedPackage = row;
        if (Slots.Any(s => !s.IsSelected && s.IsEditable))
        {
            StatusMessage = $"{row.Id}: only the places in {Path.GetFileName(Path.TrimEndingDirectorySeparator(_target.Folder))} are ticked.";
        }
    }

    private bool IsTarget(string id) => string.Equals(_target?.Item, id, StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(relative);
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


    /// <summary>
    /// Signs in to the Azure Artifacts feeds that asked for it, through the Azure Artifacts Credential Provider
    /// (a browser window, or a device code shown here), then checks their packages again.
    /// </summary>
    [RelayCommand]
    private async Task SignInAsync()
    {
        var feeds = _signInFeeds.ToList();
        if (feeds.Count == 0 || IsSigningIn)
        {
            return;
        }

        IsSigningIn = true;
        var failed = new List<string>();
        try
        {
            foreach (var feed in feeds)
            {
                SignInMessage = $"Signing in to {feed.Name}... A browser window may open; otherwise follow the instructions that appear here.";
                StatusMessage = $"Signing in to {feed.Name}...";
                var context = SynchronizationContext.Current;
                var ok = await _source.SignInAsync(feed, line =>
                {
                    if (context is null)
                    {
                        SignInMessage = line;
                    }
                    else
                    {
                        context.Post(_ => SignInMessage = line, null);
                    }
                });
                if (!ok)
                {
                    failed.Add(feed.Name);
                }
            }
        }
        finally
        {
            IsSigningIn = false;
            SignInMessage = null;
        }

        await ScanCoreAsync(lookUp: true);
        if (failed.Count > 0)
        {
            StatusMessage = $"Sign-in to {string.Join(", ", failed)} didn't work. Try 'dotnet restore --interactive' in a terminal.";
        }
    }

    /// <summary>Scans again and asks nuget.org again (nothing cached).</summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        _source.ClearCache();
        await ScanCoreAsync(lookUp: true);
    }

    /// <summary>Forgets the folder and its packages; it isn't scanned at the next start.</summary>
    [RelayCommand]
    private void CloseFolder()
    {
        if (IsBusy)
        {
            StatusMessage = "Wait for the scan or the update to finish.";
            return;
        }

        _allRows.Clear();
        _insideRows.Clear();
        InsideNote = string.Empty;
        _scannedRoot = null;
        SelectedPackage = null;
        ShowChanges = false;
        LastUpdate = [];
        Projects.Clear();
        SelectedProject = null;
        Packages.Clear();
        ProjectRoot = null;
        _settings.ProjectRoot = null;
        _settingsStore.Save(_settings);
        Summary = "Scan a folder to list the NuGet packages of its projects.";
        StatusMessage = "Folder closed.";
    }

    private CancellationTokenSource? _scan;
    private bool _disposed;

    /// <summary>The tool was closed: the scan stops, and so do the requests to the feeds.</summary>
    public void Dispose()
    {
        _disposed = true;
        _generation++;
        _scan?.Cancel();
        (_source as IDisposable)?.Dispose();
    }

    /// <summary>Stops the scan, or the wait for the feeds: the packages not checked yet are checked at the next scan.</summary>
    [RelayCommand]
    private void CancelScan() => _scan?.Cancel();

    private async Task ScanCoreAsync(bool lookUp)
    {
        using var scan = new CancellationTokenSource();
        _scan = scan;
        try
        {
            await ScanCoreAsync(lookUp, scan.Token);
        }
        catch (OperationCanceledException)
        {
            _generation++;
            LookupProgress = string.Empty;
            StatusMessage = "Cancelled. Scan again to check the packages that are left.";
            RebuildList();
            UpdateSummary();
        }
        finally
        {
            if (ReferenceEquals(_scan, scan))
            {
                _scan = null;
                IsBusy = false;
            }
        }
    }

    private async Task ScanCoreAsync(bool lookUp, CancellationToken cancellationToken)
    {
        var root = string.IsNullOrWhiteSpace(ProjectRoot) ? null : ProjectRoot.Trim();
        if (root is null)
        {
            StatusMessage = "Pick a folder to scan.";
            return;
        }

        if (!Directory.Exists(root))
        {
            StatusMessage = $"Folder not found: {root}";
            return;
        }

        root = Path.GetFullPath(root);
        if (!Workspace.SamePath(root, _visited))
        {
            // Before the scan: at its end it would undo a folder picked meanwhile.
            _host.Workspace.SetFolder(root);
        }

        IsBusy = true;
        StatusMessage = $"Scanning {root}...";
        var generation = ++_generation;
        _configs.ClearCache();
        _signInFeeds.Clear();
        SignInText = string.Empty;
        ScanResult result;
        List<PackageRowViewModel> rows;
        try
        {
            (result, rows) = await Task.Run(() =>
            {
                var scan = ProjectScanner.Scan(root, cancellationToken);
                return (scan, BuildRows(scan, _configs));
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Scan failed: {ex.Message}";
            IsBusy = false;
            return;
        }

        var previousProject = SelectedProject?.Project?.ProjectPath;
        var previousPackage = SelectedPackage?.Id;
        var previousInside = SelectedPackage?.IsInside == true;
        var known = _allRows.Where(r => r.Lookup != LookupState.Pending)
            .ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);

        _scannedRoot = root;
        OnPropertyChanged(nameof(HasScan));
        _allRows.Clear();
        _insideRows.Clear();
        InsideNote = string.Empty;
        _allRows.AddRange(rows);
        OnPropertyChanged(nameof(IsNothingFound));
        foreach (var row in _allRows)
        {
            // Keep what nuget.org said for packages already looked up (after an edit, a rescan needs no network).
            if (!lookUp && known.TryGetValue(row.Id, out var old))
            {
                if (old.Feeds.Select(f => f.Key).SequenceEqual(row.Feeds.Select(f => f.Key)))
                {
                    row.SetInfo(old.Info, old.Lookup, old.LookupError);
                }
            }

            row.Recompute(IncludePrerelease);
        }

        Projects.Clear();
        Projects.Add(new ProjectItemViewModel(null, root, _allRows.Count(r => r.Usages.Count > 0)));
        foreach (var project in result.Projects)
        {
            Projects.Add(new ProjectItemViewModel(project, root));
        }

        SelectedProject = Projects.FirstOrDefault(p => p.Project?.ProjectPath == previousProject) ?? Projects[0];
        RebuildList();
        SelectedPackage = previousPackage is null || previousInside ? null : Packages.FirstOrDefault(p => string.Equals(p.Id, previousPackage, StringComparison.OrdinalIgnoreCase));

        ShowTarget();
        _settings.ProjectRoot = root;
        _settingsStore.Save(_settings);

        var problems = result.Problems.Count == 0 ? string.Empty : $" {result.Problems.Count} file(s) couldn't be read: {result.Problems[0]}";
        StatusMessage = result.Projects.Count == 0
            ? $"No .csproj, .fsproj or .vbproj under {root}."
            : $"Found {result.Projects.Count} project(s) and {_allRows.Count} package(s).{problems}";
        var feeds = _allRows.SelectMany(r => r.Feeds).DistinctBy(f => f.Key).ToList();
        FeedsText = feeds.Count == 0
            ? string.Empty
            : "Feeds: " + string.Join(", ", feeds.Select(f => f.Credentials is null ? f.Name : f.Name + " (login)"));
        UpdateSummary();

        await CheckInsideAsync(result.Projects, generation, cancellationToken);
        if (_allRows.Any(r => r.Lookup == LookupState.Pending))
        {
            await LookUpAsync(generation).WaitAsync(cancellationToken);
        }
        else
        {
            RebuildList();
            UpdateSummary();
            SaveLastCheck();
        }

        ShowTarget();
        if (previousInside && SelectedPackage is null)
        {
            SelectedPackage = Packages.FirstOrDefault(p => p.IsInside && string.Equals(p.Id, previousPackage, StringComparison.OrdinalIgnoreCase));
        }

        IsBusy = false;
    }

    private static List<PackageRowViewModel> BuildRows(ScanResult result, NuGetConfigReader configs)
    {
        var usages = result.Projects.SelectMany(p => p.Packages).ToList();
        var ids = result.Slots.Select(s => s.PackageId).Concat(usages.Select(u => u.PackageId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        var rows = ids.Select(id => new PackageRowViewModel(id,
                result.Slots.Where(s => string.Equals(s.PackageId, id, StringComparison.OrdinalIgnoreCase)).ToList(),
                usages.Where(u => string.Equals(u.PackageId, id, StringComparison.OrdinalIgnoreCase)).ToList()))
            .ToList();

        // Each project restores from the NuGet.Config files above its folder (and the user's), so a package is
        // looked up on the feeds of the projects that use it.
        foreach (var row in rows)
        {
            var folders = row.Usages.Count > 0
                ? row.Usages.Select(u => Path.GetDirectoryName(u.Project.ProjectPath)!)
                : row.Slots.Select(s => Path.GetDirectoryName(s.DeclaredIn)!);
            row.Feeds = folders.Distinct(StringComparer.Ordinal)
                .SelectMany(folder => configs.ForDirectory(folder).For(row.Id))
                .DistinctBy(f => f.Key)
                .ToList();
        }

        return rows;
    }

    private async Task LookUpAsync(int generation)
    {
        var pending = _allRows.Where(r => r.Lookup == LookupState.Pending).ToList();
        var done = 0;
        var failed = 0;
        LookupProgress = $"Checking feeds: 0 of {pending.Count}";
        await Task.WhenAll(pending.Select(async row =>
        {
            var lookup = await _source.GetPackageAsync(row.Id, row.Feeds);
            if (generation != _generation)
            {
                return;
            }

            lock (_signInFeeds)
            {
                foreach (var feed in lookup.NeedsSignIn.Where(f => _signInFeeds.All(x => x.Key != f.Key)))
                {
                    _signInFeeds.Add(feed);
                }
            }

            var info = lookup.Info;
            var error = lookup.Errors.Count == 0 ? null : string.Join(Environment.NewLine, lookup.Errors);
            row.SetInfo(info, info is not null ? LookupState.Found : error is not null ? LookupState.Failed : LookupState.NotFound, error);
            if (info is not null)
            {
                error = null;
            }

            row.Recompute(IncludePrerelease);
            done++;
            if (error is not null)
            {
                failed++;
            }

            LookupProgress = $"Checking feeds: {done} of {pending.Count}";
            if (ReferenceEquals(row, SelectedPackage))
            {
                ShowDetails(row);
            }
        }));

        if (generation != _generation)
        {
            return;
        }

        LookupProgress = failed == 0 ? string.Empty : $"{failed} package(s) couldn't be checked.";
        SignInText = _signInFeeds.Count == 0
            ? string.Empty
            : $"{string.Join(", ", _signInFeeds.Select(f => f.Name))} (Azure Artifacts) needs you to sign in before its packages can be checked.";
        RebuildList();
        UpdateSummary();
        var firstError = pending.Select(r => r.LookupError).OfType<string>().FirstOrDefault();
        StatusMessage = firstError is null
            ? $"Checked {pending.Count} package(s)."
            : $"Checked {pending.Count - failed} of {pending.Count} package(s). {firstError.Split(Environment.NewLine)[0]}";
        _checkedAt = DateTimeOffset.Now;
        SaveLastCheck();
    }

    // Since when the feeds' answers are: an update in the files doesn't ask them again.
    private DateTimeOffset? _checkedAt;

    private void SaveLastCheck()
    {
        if (_settings.ProjectRoot is { } root && _checkedAt is { } at)
        {
            _settingsStore.SaveLastCheck(new PackageCheckResult
            {
                Folder = root,
                CheckedAt = at,
                Found = [.. _allRows.Where(r => r.IsVulnerable).SelectMany(r => r.Vulnerable()), .. _insideRows.SelectMany(r => r.Vulnerable())],
                Packages = _allRows.Count,
                Vulnerable = _allRows.Count(r => r.IsVulnerable) + _insideRows.Count,
                Outdated = _allRows.Count(r => r.IsOutdated),
                NotChecked = _allRows.Count(r => r.Lookup is LookupState.Failed or LookupState.Pending),
            });
        }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await _host.Dialogs.PickFolderAsync("Pick the folder with your projects", ProjectRoot) is { } path)
        {
            ProjectRoot = path;
            await ScanCommand.ExecuteAsync(null);
        }
    }

    private void UpdateSummary()
    {
        var used = _allRows.Where(r => SelectedProject?.Project is not { } p || r.UsedBy(p)).ToList();
        var parts = new List<string> { used.Count == 1 ? "1 package" : $"{used.Count} packages" };
        void Add(int n, string text)
        {
            if (n > 0)
            {
                parts.Add($"{n} {text}");
            }
        }

        Add(used.Count(r => r.IsVulnerable), "vulnerable");
        Add(_insideRows.Count(r => SelectedProject?.Project is not { } p || r.UsedBy(p)), "vulnerable inside others");
        Add(used.Count(r => r.IsDeprecated), "deprecated");
        Add(used.Count(r => r.IsOutdated), "outdated");
        Add(used.Count(r => r.IsInconsistent), "with mixed versions");
        Summary = string.Join(" · ", parts);
    }

    partial void OnSelectedProjectChanged(ProjectItemViewModel? value)
    {
        RebuildList();
        UpdateSummary();
    }

    partial void OnPackageFilterTextChanged(string? value) => RebuildList();

    partial void OnFilterIndexChanged(int value) => RebuildList();

    partial void OnIncludePrereleaseChanged(bool value)
    {
        if (!_restoringSettings)
        {
            _settings.IncludePrerelease = value;
            _settingsStore.Save(_settings);
        }

        foreach (var row in _allRows)
        {
            row.Recompute(value);
        }

        RebuildList();
        UpdateSummary();
        if (SelectedPackage is { } selected)
        {
            ShowDetails(selected);
        }
    }

    partial void OnBulkLevelIndexChanged(int value)
    {
        if (!_restoringSettings)
        {
            _settings.BulkLevel = value;
            _settingsStore.Save(_settings);
        }
    }

    private void RebuildList()
    {
        var selected = SelectedPackage;
        var project = SelectedProject?.Project;
        Packages.Clear();
        foreach (var row in _allRows.Concat(_insideRows).OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase).Where(r => (project is null || r.UsedBy(project)) && r.Matches(PackageFilterText) && Passes(r)))
        {
            Packages.Add(row);
        }

        SelectedPackage = selected is not null && Packages.Contains(selected) ? selected : null;
    }

    private bool Passes(PackageRowViewModel row) => Filter switch
    {
        PackageFilter.NeedsAttention => row.NeedsAttention,
        PackageFilter.Outdated => row.IsOutdated,
        PackageFilter.Vulnerable => row.IsVulnerable,
        PackageFilter.Deprecated => row.IsDeprecated,
        PackageFilter.MixedVersions => row.IsInconsistent,
        _ => true,
    };

    // ---------------------------------------------------------------- details

    public bool HasFileChanges => FileChanges.Count > 0;

    public bool HasLastUpdate => LastUpdate.Count > 0;

    partial void OnShowChangesChanged(bool value) => RefreshChanges();

    partial void OnSelectedTargetChanged(string? value) => RefreshChanges();

    [RelayCommand]
    private void PreviewChanges()
    {
        _showLastUpdate = false;
        ShowChanges = true;
        RefreshChanges();
    }

    [RelayCommand]
    private void CloseChanges() => ShowChanges = false;

    [RelayCommand]
    private void ShowLastUpdate()
    {
        _showLastUpdate = true;
        ShowChanges = true;
        RefreshChanges();
    }

    /// <summary>What Update would write for the picked package and version; right after an update, what it wrote.</summary>
    private void RefreshChanges()
    {
        if (!ShowChanges)
        {
            return;
        }

        IReadOnlyList<VersionFileChange> changes = [];
        var note = string.Empty;
        if (!_showLastUpdate && SelectedPackage is { } row)
        {
            ChangesTitle = $"{row.Id} → {SelectedTarget}";
            try
            {
                changes = VersionEditor.Preview(PlanEdits(SelectedEdits(row)).Select(p => p.Edit));
                note = changes.Count > 0 ? "Not written yet: this is what Update writes."
                    : "Nothing to write: the ticked places already have this version.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FileChangedOnDiskException)
            {
                note = ex.Message;
            }
        }
        else if (HasLastUpdate)
        {
            changes = LastUpdate;
            ChangesTitle = "The last update";
            note = $"Written in {(changes.Count == 1 ? "1 file" : $"{changes.Count} files")}. Run a restore or a build to pick it up.";
        }

        var previous = SelectedFileChange?.Path;
        ChangesNote = note;
        FileChanges = [.. changes.Select(c => new PackageFileChangeViewModel(c, Relative(c.Path)))];
        SelectedFileChange = FileChanges.FirstOrDefault(c => c.Path == previous) ?? (FileChanges.Count > 0 ? FileChanges[0] : null);
    }

    private List<(string Id, VersionSlot Slot, NuGetVersion Target)> SelectedEdits(PackageRowViewModel row) =>
        NuGetVersion.TryParse(SelectedTarget, out var target)
            ? [.. Slots.Where(s => s is { IsSelected: true, IsEditable: true } && s.Slot.Version != target).Select(s => (row.Id, s.Slot, target))]
            : [];

    partial void OnSelectedPackageChanged(PackageRowViewModel? value)
    {
        // Picking a package goes back to it; the scan after an update picks it again by itself.
        if (!IsBusy && value is not null)
        {
            _showLastUpdate = false;
        }

        if (value is not null && _target is not null && !IsTarget(value.Id))
        {
            // The user went on to another package.
            _target = null;
        }

        if (value is null)
        {
            Slots.Clear();
            TargetVersions.Clear();
            SelectedTarget = null;
            CanAlign = false;
            return;
        }

        ShowDetails(value);
        RefreshChanges();
    }

    private void ShowDetails(PackageRowViewModel row)
    {
        DetailTitle = row.Id;
        var from = row.Info is { Sources.Count: > 0 } found ? $" · From {string.Join(", ", found.Sources)}" : string.Empty;
        DetailSubtitle = $"In use: {row.VersionsText} · Latest: {row.LatestText} · {row.ProjectsText}{from}";
        CanOpenNuGetOrg = row.FoundOnNuGetOrg;
        DetailNote = row.Lookup switch
        {
            LookupState.Pending => "Checking the feeds...",
            LookupState.NotFound when row.Feeds.Count == 0 =>
                "Package source mapping in NuGet.Config sends this package to no feed, so restore would fail too.",
            LookupState.NotFound => $"No feed has this package. Feeds checked: {row.FeedsText}. A private feed is checked when it is in a NuGet.Config next to the projects or in your user NuGet.Config, with its login under packageSourceCredentials.",
            LookupState.Failed => $"Couldn't check the feeds:{Environment.NewLine}{row.LookupError}",
            _ when row.LookupError is not null => $"Some feeds failed:{Environment.NewLine}{row.LookupError}",
            _ => null,
        };

        ShowInside(row);
        foreach (var slot in Slots)
        {
            slot.PropertyChanged -= OnSlotChanged;
        }

        Slots.Clear();
        foreach (var slot in row.Slots.OrderBy(s => s.Location?.FilePath ?? s.DeclaredIn, StringComparer.OrdinalIgnoreCase))
        {
            var sharedWith = slot.LocationKey is { } key
                ? _allRows.Where(r => !ReferenceEquals(r, row) && r.Slots.Any(s => s.LocationKey == key)).Select(r => r.Id).ToList()
                : [];
            var vm = new SlotViewModel(slot, row.Usages.Where(u => ReferenceEquals(u.Slot, slot)), _scannedRoot, row.Info, sharedWith);
            if (_target is { } target && IsTarget(row.Id) && !IsUnder(slot.Location?.FilePath ?? slot.DeclaredIn, target.Folder))
            {
                vm.IsSelected = false;
            }

            vm.PropertyChanged += OnSlotChanged;
            Slots.Add(vm);
        }

        var previousTarget = SelectedTarget;
        TargetVersions.Clear();
        if (row.Info is { } info)
        {
            var anyPre = row.Slots.Any(s => s.Version?.IsPrerelease == true);
            foreach (var version in VersionPicker.Candidates(info, null, IncludePrerelease || anyPre).OrderDescending())
            {
                TargetVersions.Add(version.ToString());
            }
        }

        SelectedTarget = previousTarget is not null && TargetVersions.Contains(previousTarget) && row.Slots.Count > 0
            ? previousTarget
            : row.Latest?.ToString();

        var versions = row.UsedSlots.Select(s => s.Version).OfType<NuGetVersion>().Distinct().ToList();
        CanAlign = row.IsInconsistent && versions.Count > 0 && row.Slots.Any(s => s.IsEditable);
        AlignText = CanAlign ? $"Use {versions.Max()} everywhere" : string.Empty;
        OnPropertyChanged(nameof(CanUpdateSelected));
    }

    private void OnSlotChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SlotViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(CanUpdateSelected));
            RefreshChanges();
        }
    }

    [RelayCommand]
    private void UseLatest()
    {
        if (SelectedPackage?.Latest is { } latest)
        {
            SelectedTarget = latest.ToString();
        }
    }

    /// <summary>Writes the chosen version into every ticked place of the selected package.</summary>
    [RelayCommand]
    private async Task UpdateSelectedAsync()
    {
        if (SelectedPackage is not { } row || !NuGetVersion.TryParse(SelectedTarget, out var target))
        {
            return;
        }

        var edits = SelectedEdits(row);
        if (edits.Count == 0)
        {
            StatusMessage = $"{row.Id} is already {target} there.";
            return;
        }

        await ApplyAsync(edits, $"Set {row.Id} to {target}");
    }

    /// <summary>Gives every place of the selected package the highest version in use.</summary>
    [RelayCommand]
    private async Task AlignAsync()
    {
        if (SelectedPackage is not { } row)
        {
            return;
        }

        var highest = row.UsedSlots.Select(s => s.Version).OfType<NuGetVersion>().Max();
        if (highest is null)
        {
            return;
        }

        var edits = row.Slots.Where(s => s.IsEditable && s.Version != highest).Select(s => (Id: row.Id, Slot: s, Target: highest)).ToList();
        await ApplyAsync(edits, $"Use {row.Id} {highest} everywhere");
    }

    /// <summary>Updates every outdated package in the list (after the filters) as far as the chosen level allows.</summary>
    [RelayCommand]
    private async Task UpdateAllAsync()
    {
        var edits = new List<(string Id, VersionSlot Slot, NuGetVersion Target)>();
        foreach (var row in Packages.Where(r => r is { IsOutdated: true, Info: not null }))
        {
            foreach (var slot in row.UsedSlots.Where(s => s is { IsEditable: true, Version: not null }))
            {
                if (VersionPicker.Latest(row.Info!, slot.Version!, IncludePrerelease, BulkLevel) is { } target)
                {
                    edits.Add((row.Id, slot, target));
                }
            }
        }

        if (edits.Count == 0)
        {
            StatusMessage = $"Nothing to update within {LevelNames[(int)BulkLevel]}.";
            return;
        }

        await ApplyAsync(edits, $"Update {edits.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()} package(s)");
    }

    /// <summary>
    /// Plans the edits (one per place in a file: a property shared by several packages gets the lowest of their
    /// targets), asks, writes, then scans again.
    /// </summary>
    private async Task ApplyAsync(List<(string Id, VersionSlot Slot, NuGetVersion Target)> edits, string title)
    {
        var plan = PlanEdits(edits);
        if (plan.Count == 0)
        {
            StatusMessage = "Nothing to change.";
            return;
        }

        var files = plan.Select(p => p.Edit.Location.FilePath).Distinct(StringComparer.Ordinal).ToList();
        var text = new StringBuilder();
        foreach (var (edit, label) in plan.Take(12))
        {
            text.Append("• ").Append(label).AppendLine();
        }

        if (plan.Count > 12)
        {
            text.Append("• and ").Append(plan.Count - 12).AppendLine(" more");
        }

        text.AppendLine().Append(files.Count == 1 ? $"1 file: {Relative(files[0])}" : $"{files.Count} files: {string.Join(", ", files.Take(4).Select(Relative))}")
            .Append(files.Count > 4 ? $" and {files.Count - 4} more" : string.Empty)
            .Append(". Only the version text changes; formatting is kept.");
        if (Confirm is null || !await Confirm(title, text.ToString(), "Update"))
        {
            return;
        }

        try
        {
            var changes = VersionEditor.Preview(plan.Select(p => p.Edit));
            VersionEditor.Apply(plan.Select(p => p.Edit));
            LastUpdate = changes;
        }
        catch (FileChangedOnDiskException ex)
        {
            StatusMessage = ex.Message;
            await ScanCoreAsync(lookUp: false);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StatusMessage = $"Update failed: {ex.Message}";
            return;
        }

        await ScanCoreAsync(lookUp: false);
        ShowLastUpdate();
        StatusMessage = $"Changed {plan.Count} version(s) in {files.Count} file(s). Run a restore/build to pick them up.";
    }

    internal static List<(VersionEdit Edit, string Label)> PlanEdits(IEnumerable<(string Id, VersionSlot Slot, NuGetVersion Target)> edits)
    {
        var plan = new List<(VersionEdit Edit, string Label)>();
        foreach (var group in edits.Where(e => e.Slot.Location is not null).GroupBy(e => e.Slot.LocationKey!, StringComparer.Ordinal))
        {
            var target = group.Min(e => e.Target)!;
            var first = group.First();
            if (first.Slot.Version == target)
            {
                continue;
            }

            var ids = string.Join(", ", group.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase));
            var label = first.Slot.PropertyName is { } property
                ? $"$({property}) ({ids}): {first.Slot.RawVersion} → {target}"
                : $"{ids}: {first.Slot.RawVersion} → {target}";
            plan.Add((new VersionEdit(first.Slot.Location!, target.ToString()), label));
        }

        return plan;
    }

    private string Relative(string path)
    {
        if (_scannedRoot is null)
        {
            return path;
        }

        var relative = Path.GetRelativePath(_scannedRoot, path);
        return relative.StartsWith("..", StringComparison.Ordinal) ? path : relative;
    }

    /// <summary>The nuget.org page of the selected package.</summary>
    public Uri? SelectedPackageUrl => SelectedPackage is { } row
        ? new Uri($"https://www.nuget.org/packages/{Uri.EscapeDataString(row.Id)}")
        : null;

    /// <summary>Messages also show in the hub's status toast.</summary>
    partial void OnStatusMessageChanged(string value)
    {
        if (value.Length > 0 && value != "Ready." && !_disposed)
        {
            _host.Notifier.ShowInfo(value);
        }
    }
}
