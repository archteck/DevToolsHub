using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Secrets.Core.Models;
using DevToolsHub.Secrets.Core.Services;

namespace DevToolsHub.Secrets.UI.ViewModels;

/// <summary>What to do with unsaved changes.</summary>
public enum UnsavedChoice
{
    Save,
    Discard,
    Cancel,
}

public sealed partial class SecretsViewModel : ViewModelBase, IClosingGuard, IShowsTarget
{
    private readonly IToolHost _host;
    private readonly SettingsStore _settingsStore;
    private readonly UserSecretsPaths _paths;
    private readonly List<StoreItemViewModel> _allItems = [];
    private AppSettings _settings = new();
    private List<KeyValuePair<string, string>> _snapshot = [];
    private List<KeyValuePair<string, string>> _opened = [];
    private static readonly System.Text.Json.JsonSerializerOptions s_plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [ObservableProperty] private string _beforeText = string.Empty;
    [ObservableProperty] private string _afterText = string.Empty;
    private StoreItemViewModel? _loaded;
    private string? _loadedHash;
    private bool _suppressSelection;
    private bool _restoringSettings;

    private bool _initialized;
    private ToolTarget? _target;

    // A folder outside the workspace that another page asked to see: only this tool goes there.
    private string? _visited;

    public SecretsViewModel(IToolHost host, UserSecretsPaths paths, string? legacySettingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _settingsStore = new SettingsStore(host.Settings, legacySettingsPath);
        _paths = paths;
        Confirm = host.Dialogs.ConfirmAsync;
        AskUnsaved = async message => await host.Dialogs.ChooseAsync("Unsaved changes", message, ["Save", "Don't save", "Cancel"]) switch
        {
            0 => UnsavedChoice.Save,
            1 => UnsavedChoice.Discard,
            _ => UnsavedChoice.Cancel,
        };
    }

    internal IToolHost Host => _host;

    public string SecretsRoot => _paths.Root;

    /// <summary>The left list, after the filter.</summary>
    public ObservableCollection<StoreItemViewModel> Stores { get; } = [];

    /// <summary>Secrets of the open store.</summary>
    public ObservableCollection<SecretEntryViewModel> Entries { get; } = [];

    /// <summary>Set by the view: asks what to do with unsaved changes.</summary>
    public Func<string, Task<UnsavedChoice>>? AskUnsaved { get; set; }

    /// <summary>Set by the view: asks a yes/no question (title, message, confirm button) and returns true on yes.</summary>
    public Func<string, string, string, Task<bool>>? Confirm { get; set; }

    [ObservableProperty] private string _statusMessage = "Ready.";
    [ObservableProperty] private bool _isBusy;

    // Projects
    [ObservableProperty] private string? _projectRoot;
    [ObservableProperty] private string? _storeFilter;
    [ObservableProperty] private bool _showAllProjects;
    [ObservableProperty] private bool _showOtherStores = true;
    [ObservableProperty] private string _scanSummary = "Scan a folder that holds your repositories to find projects that use user secrets.";
    [ObservableProperty] private StoreItemViewModel? _selectedStore;

    // Open store
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStore))]
    private StoreItemViewModel? _openStore;
    [ObservableProperty] private string _storeTitle = string.Empty;
    [ObservableProperty] private string _storeDetails = string.Empty;
    [ObservableProperty] private string? _storePath;
    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private bool _needsUserSecretsId;
    [ObservableProperty] private string? _storeError;
    [ObservableProperty] private string _storeWarnings = string.Empty;
    [ObservableProperty] private bool _showValues;
    [ObservableProperty] private string? _entryFilter;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSave))]
    private bool _isDirty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSave))]
    private string? _validationError;
    [ObservableProperty] private string _newKey = string.Empty;
    [ObservableProperty] private string _newValue = string.Empty;
    [ObservableProperty] private string _entriesSummary = string.Empty;

    public bool HasStore => OpenStore is not null;

    public bool CanSave => CanEdit && IsDirty && ValidationError is null;

    public bool HasEntries => Entries.Count > 0;

    /// <summary>Loads the last scan and store, then checks for app updates.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _settings = _settingsStore.Load();
        _restoringSettings = true;
        ShowAllProjects = _settings.ShowAllProjects;
        ShowOtherStores = !_settings.HideOtherStores;
        _restoringSettings = false;
        ProjectRoot = _host.Workspace.Adopt(_settings.ProjectRoot);
        _host.Workspace.FolderChanged += OnWorkspaceFolderChanged;
        await ScanAsync();
        if (SelectedStore is null && _settings.LastSecretsId is { } last && Stores.FirstOrDefault(s =>
                string.Equals(s.UserSecretsId, last, StringComparison.OrdinalIgnoreCase)) is { } item)
        {
            SelectedStore = item;
        }
    }

    // ---------------------------------------------------------------- scanning

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await _host.Dialogs.PickFolderAsync("Pick the folder that holds your repositories", ProjectRoot) is { } path)
        {
            ProjectRoot = path;
            await ScanCommand.ExecuteAsync(null);
        }
    }

    /// <summary>Forgets the folder: only the secret stores themselves stay listed.</summary>
    [RelayCommand]
    private async Task CloseFolderAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ProjectRoot = null;
        _settings.ProjectRoot = null;
        _settingsStore.Save(_settings);
        await ScanAsync();
        StatusMessage = "Folder closed.";
    }

    /// <summary>Another tool found a value that belongs in the secrets of this project: opens them.</summary>
    public async Task ShowAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        if (!_initialized || IsBusy || ShowTarget())
        {
            // Not there yet: the scan to come, or in progress, shows it.
            return;
        }

        var workspace = _host.Workspace.Folder;
        var isInside = Workspace.IsIn(target.Folder, workspace);
        _visited = isInside ? null : target.Folder;
        ProjectRoot = isInside ? workspace : target.Folder;
        await ScanAsync();
    }

    private bool ShowTarget()
    {
        if (_target?.Item is not { } project
            || _allItems.FirstOrDefault(i => Workspace.SamePath(i.Project?.ProjectPath, project)) is not { } item)
        {
            return false;
        }

        _target = null;
        StoreFilter = null;
        if (!Stores.Contains(item))
        {
            // A project without a UserSecretsId yet is only listed with all of them.
            ShowAllProjects = true;
        }

        SelectedStore = item;
        return true;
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
    private async Task ScanAsync()
    {
        var root = string.IsNullOrWhiteSpace(ProjectRoot) ? null : ProjectRoot.Trim();
        if (root is not null && !Directory.Exists(root))
        {
            StatusMessage = $"Folder not found: {root}";
            return;
        }

        if (root is not null && !Workspace.SamePath(root, _visited))
        {
            // Before the scan: at its end it would undo a folder picked meanwhile.
            _host.Workspace.SetFolder(root);
        }

        IsBusy = true;
        StatusMessage = string.Empty;
        try
        {
            var items = await Task.Run(() => BuildItems(root));
            var previous = SelectedStore;
            _allItems.Clear();
            _allItems.AddRange(items);
            RebuildList();

            // Keep the open store open if it is still there.
            var again = previous is null ? null : FindSame(previous);
            if (again is not null && ReferenceEquals(_loaded, previous))
            {
                _loaded = again;
                OpenStore = again;
                SetSelectionQuietly(again);
            }

            var projects = items.Count(i => !i.IsOrphan);
            var withSecrets = items.Count(i => i is { IsOrphan: false, CanHoldSecrets: true });
            var orphans = items.Count(i => i.IsOrphan);
            ScanSummary = root is null
                ? $"{orphans} secret store(s) in {_paths.Root}. Scan a folder to see which projects use them."
                : $"{withSecrets} of {projects} project(s) use user secrets; {orphans} other store(s).";
            StatusMessage = ScanSummary;

            if (root is not null)
            {
                _settings.ProjectRoot = root;
                _settingsStore.Save(_settings);
            }

            ShowTarget();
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

    private List<StoreItemViewModel> BuildItems(string? root)
    {
        var projects = root is null ? [] : ProjectScanner.Scan(root);
        var items = new List<StoreItemViewModel>();
        foreach (var project in projects)
        {
            var path = project.HasUsableId ? _paths.GetSecretsPath(project.UserSecretsId!) : null;
            items.Add(new StoreItemViewModel(project, project.UserSecretsId, path, root));
        }

        var usedIds = new HashSet<string>(projects.Where(p => p.HasUsableId).Select(p => p.UserSecretsId!),
            StringComparer.OrdinalIgnoreCase);
        foreach (var id in _paths.ListStoreIds().Where(id => !usedIds.Contains(id)))
        {
            items.Add(new StoreItemViewModel(null, id, _paths.GetSecretsPath(id), root));
        }

        var counts = items.Where(i => i is { IsOrphan: false, CanHoldSecrets: true })
            .GroupBy(i => i.UserSecretsId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.SecretsPath is null)
            {
                continue;
            }

            var doc = SecretsFile.Load(item.SecretsPath);
            item.FileExists = doc.Exists;
            item.FileProblem = doc.ParseError;
            item.SecretCount = doc.Entries.Count;
            if (!item.IsOrphan)
            {
                item.SharedWith = counts[item.UserSecretsId!] - 1;
            }
        }

        return items;
    }

    private StoreItemViewModel? FindSame(StoreItemViewModel item) =>
        _allItems.FirstOrDefault(i =>
            string.Equals(i.Project?.ProjectPath, item.Project?.ProjectPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(i.UserSecretsId, item.UserSecretsId, StringComparison.OrdinalIgnoreCase));

    partial void OnStoreFilterChanged(string? value) => RebuildList();

    partial void OnShowAllProjectsChanged(bool value)
    {
        if (!_restoringSettings)
        {
            _settings.ShowAllProjects = value;
            _settingsStore.Save(_settings);
        }

        RebuildList();
    }

    partial void OnShowOtherStoresChanged(bool value)
    {
        if (!_restoringSettings)
        {
            _settings.HideOtherStores = !value;
            _settingsStore.Save(_settings);
        }

        RebuildList();
    }

    private void RebuildList()
    {
        var selected = SelectedStore;
        _suppressSelection = true;
        try
        {
            Stores.Clear();
            var firstOrphan = true;
            foreach (var item in _allItems.Where(i => (ShowAllProjects || i.CanHoldSecrets || i.Project?.Problem is not null)
                                                      && (ShowOtherStores || !i.IsOrphan)
                                                      && i.Matches(StoreFilter)))
            {
                item.IsFirstOrphan = item.IsOrphan && firstOrphan;
                if (item.IsOrphan)
                {
                    firstOrphan = false;
                }

                Stores.Add(item);
            }

            SelectedStore = selected is not null && Stores.Contains(selected) ? selected : null;
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    private void SetSelectionQuietly(StoreItemViewModel? item)
    {
        _suppressSelection = true;
        try
        {
            SelectedStore = item;
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    partial void OnSelectedStoreChanged(StoreItemViewModel? oldValue, StoreItemViewModel? newValue)
    {
        if (_suppressSelection || newValue is null || ReferenceEquals(newValue, _loaded))
        {
            return;
        }

        _ = SwitchToAsync(oldValue, newValue);
    }

    private async Task SwitchToAsync(StoreItemViewModel? previous, StoreItemViewModel next)
    {
        if (!await ConfirmLeaveAsync())
        {
            SetSelectionQuietly(previous);
            return;
        }

        Open(next);
    }

    /// <summary>
    /// Before the open store is left (another store, a rescan, closing the app): true when it is fine to go on,
    /// after saving or dropping the changes as the user chose.
    /// </summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!IsDirty || _loaded is null)
        {
            return true;
        }

        var choice = AskUnsaved is null
            ? UnsavedChoice.Cancel
            : await AskUnsaved($"Save the changes to the secrets of {_loaded.Title}?");
        return choice switch
        {
            UnsavedChoice.Save => await SaveCoreAsync(),
            UnsavedChoice.Discard => true,
            _ => false,
        };
    }

    // ---------------------------------------------------------------- the open store

    private void Open(StoreItemViewModel item)
    {
        _loaded = item;
        OpenStore = item;
        StoreTitle = item.Title;
        StorePath = item.SecretsPath;
        NeedsUserSecretsId = item is { CanHoldSecrets: false, Project.Problem: null };
        StoreWarnings = string.Empty;
        StoreError = item.Project?.Problem;
        EntryFilter = null;
        NewKey = string.Empty;
        NewValue = string.Empty;
        ShowValues = false;

        var details = new List<string>();
        if (item.UserSecretsId is { } id)
        {
            details.Add($"UserSecretsId {id}");
        }

        if (item.Project is { IdFromProps: true } p)
        {
            details.Add($"from {p.IdSourcePath}");
        }

        if (item.SharedText.Length > 0)
        {
            details.Add(item.SharedText.ToLowerInvariant());
        }

        if (item.IsOrphan)
        {
            details.Add("no scanned project uses this store");
        }

        StoreDetails = string.Join(" · ", details);

        if (item.SecretsPath is null)
        {
            LoadEntries([]);
            _loadedHash = null;
            CanEdit = false;
        }
        else
        {
            var doc = SecretsFile.Load(item.SecretsPath);
            _loadedHash = doc.ContentHash;
            StoreError = doc.ParseError;
            StoreWarnings = string.Join(Environment.NewLine, doc.Warnings);
            LoadEntries(doc.Entries);
            CanEdit = doc.ParseError is null;
            item.FileExists = doc.Exists;
            item.FileProblem = doc.ParseError;
            item.SecretCount = doc.Entries.Count;
            _settings.LastSecretsId = item.UserSecretsId;
            _settingsStore.Save(_settings);
        }

        StatusMessage = item.SecretsPath is null
            ? $"{item.Title} has no UserSecretsId."
            : $"Opened {item.SecretsPath}";
    }

    private void LoadEntries(IEnumerable<KeyValuePair<string, string>> entries)
    {
        Entries.Clear();
        foreach (var (key, value) in entries)
        {
            Entries.Add(new SecretEntryViewModel(key, value, isNew: false, OnEntryChanged) { IsRevealed = ShowValues });
        }

        _snapshot = Entries.Select(e => e.ToPair()).ToList();
        _opened = _snapshot;
        ApplyEntryFilter();
        OnEntryChanged();
    }

    private void OnEntryChanged()
    {
        IsDirty = !Entries.Select(e => e.ToPair()).SequenceEqual(_snapshot);
        ValidationError = SecretsFile.Validate(Entries.Select(e => e.Key));
        EntriesSummary = Entries.Count switch
        {
            0 => "No secrets",
            1 => "1 secret",
            _ => $"{Entries.Count} secrets",
        };
        OnPropertyChanged(nameof(HasEntries));
        RefreshChanges();
    }

    /// <summary>The secrets as when they were opened and as they are now, one per line; the values only when they are shown.</summary>
    private void RefreshChanges()
    {
        var now = Entries.Select(e => e.ToPair()).ToList();
        BeforeText = ChangesText(_opened, now, "the old value", ShowValues);
        AfterText = ChangesText(now, _opened, "a new value", ShowValues);
    }

    internal static string ChangesText(IReadOnlyList<KeyValuePair<string, string>> entries, IReadOnlyList<KeyValuePair<string, string>> others, string whenDifferent, bool showValues)
    {
        var lines = entries.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e =>
        {
            var differs = others.Any(o => o.Key == e.Key && o.Value != e.Value);
            var value = showValues ? System.Text.Json.JsonSerializer.Serialize(e.Value, s_plain) : differs ? $"\"●●●●●● ({whenDifferent})\"" : "\"●●●●●●\"";
            return $"{System.Text.Json.JsonSerializer.Serialize(e.Key, s_plain)}: {value}";
        });
        return string.Join('\n', lines);
    }

    partial void OnShowValuesChanged(bool value)
    {
        RefreshChanges();
        foreach (var entry in Entries)
        {
            entry.IsRevealed = value;
        }
    }

    partial void OnEntryFilterChanged(string? value) => ApplyEntryFilter();

    private void ApplyEntryFilter()
    {
        var filter = EntryFilter?.Trim();
        foreach (var entry in Entries)
        {
            entry.IsVisible = string.IsNullOrEmpty(filter) || entry.Key.Contains(filter, StringComparison.OrdinalIgnoreCase);
        }
    }

    [RelayCommand]
    private void AddSecret()
    {
        if (!CanEdit)
        {
            return;
        }

        var key = NewKey.Trim();
        if (key.Length == 0)
        {
            StatusMessage = "Type a name for the secret, e.g. ConnectionStrings:Default.";
            return;
        }

        var existing = Entries.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Value = NewValue;
            StatusMessage = $"Changed the value of {existing.Key}. Save to keep it.";
        }
        else
        {
            var problem = SecretsFile.Validate(Entries.Select(e => e.Key).Append(key));
            if (problem is not null)
            {
                StatusMessage = problem;
                return;
            }

            Entries.Add(new SecretEntryViewModel(key, NewValue, isNew: true, OnEntryChanged) { IsRevealed = ShowValues });
            StatusMessage = $"Added {key}. Save to keep it.";
        }

        NewKey = string.Empty;
        NewValue = string.Empty;
        ApplyEntryFilter();
        OnEntryChanged();
    }

    [RelayCommand]
    private void RemoveSecret(SecretEntryViewModel? entry)
    {
        if (entry is null || !CanEdit || !Entries.Remove(entry))
        {
            return;
        }

        StatusMessage = $"Removed {entry.Key}. Save to keep the change, or Revert.";
        OnEntryChanged();
    }

    [RelayCommand]
    private static void ToggleReveal(SecretEntryViewModel? entry)
    {
        if (entry is not null)
        {
            entry.IsRevealed = !entry.IsRevealed;
        }
    }

    [RelayCommand]
    private async Task SaveAsync() => await SaveCoreAsync();

    private async Task<bool> SaveCoreAsync()
    {
        if (_loaded?.SecretsPath is not { } path || !CanEdit)
        {
            return false;
        }

        if (ValidationError is { } problem)
        {
            StatusMessage = $"Can't save: {problem}";
            return false;
        }

        var entries = Entries.Select(e => e.ToPair()).ToList();
        try
        {
            try
            {
                _loadedHash = SecretsFile.Save(path, entries, _loadedHash);
            }
            catch (SecretsChangedOnDiskException)
            {
                var overwrite = Confirm is not null && await Confirm("secrets.json changed",
                    $"{path} was changed by another program (or dotnet user-secrets) after it was opened here. Overwrite it with what you see, or keep the file and reload it?",
                    "Overwrite");
                if (!overwrite)
                {
                    StatusMessage = "Not saved: the file changed on disk. Choose Revert to load it again.";
                    return false;
                }

                _loadedHash = SecretsFile.Save(path, entries, null, checkConflicts: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            StatusMessage = $"Save failed: {ex.Message}";
            return false;
        }

        _snapshot = entries;
        _loaded.FileExists = true;
        _loaded.SecretCount = entries.Count;
        foreach (var other in _allItems.Where(i => !ReferenceEquals(i, _loaded) &&
                                                   string.Equals(i.UserSecretsId, _loaded.UserSecretsId, StringComparison.OrdinalIgnoreCase)))
        {
            other.FileExists = true;
            other.SecretCount = entries.Count;
        }

        StoreWarnings = string.Empty;
        OnEntryChanged();
        StatusMessage = $"Saved {entries.Count} secret(s) to {path}";
        return true;
    }

    [RelayCommand]
    private void Revert()
    {
        if (_loaded is not null)
        {
            Open(_loaded);
            StatusMessage = $"Reloaded {_loaded.SecretsPath}";
        }
    }

    [RelayCommand]
    private async Task EnableUserSecretsAsync()
    {
        if (_loaded?.Project is not { } project || _loaded.CanHoldSecrets)
        {
            return;
        }

        if (Confirm is null || !await Confirm("Enable user secrets",
                $"Add a new <UserSecretsId> to {project.ProjectPath}? This is what 'dotnet user-secrets init' does.", "Add"))
        {
            return;
        }

        try
        {
            ProjectFileEditor.AddUserSecretsId(project.ProjectPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Xml.XmlException)
        {
            StatusMessage = $"Couldn't change {Path.GetFileName(project.ProjectPath)}: {ex.Message}";
            return;
        }

        var updated = ProjectScanner.Read(project.ProjectPath);
        var root = string.IsNullOrWhiteSpace(ProjectRoot) ? null : ProjectRoot.Trim();
        var item = new StoreItemViewModel(updated, updated.UserSecretsId,
            updated.HasUsableId ? _paths.GetSecretsPath(updated.UserSecretsId!) : null, root);
        var at = _allItems.IndexOf(_loaded);
        _allItems[at] = item;
        _loaded = null;
        RebuildList();
        SetSelectionQuietly(item);
        Open(item);
        StatusMessage = $"Added UserSecretsId {updated.UserSecretsId} to {Path.GetFileName(project.ProjectPath)}.";
    }

    [RelayCommand]
    private async Task DeleteStoreAsync()
    {
        if (_loaded is not { IsOrphan: true, UserSecretsId: { } id })
        {
            return;
        }

        var folder = _paths.GetStoreFolder(id);
        if (Confirm is null || !await Confirm("Delete secret store",
                $"Delete {folder} and the {_loaded.SecretCount} secret(s) in it? A project outside the scanned folder might still use it. This can't be undone.",
                "Delete"))
        {
            return;
        }

        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = $"Couldn't delete {folder}: {ex.Message}";
            return;
        }

        _allItems.Remove(_loaded);
        CloseStore();
        RebuildList();
        StatusMessage = $"Deleted {folder}.";
    }

    private void CloseStore()
    {
        _loaded = null;
        OpenStore = null;
        _snapshot = [];
        _loadedHash = null;
        Entries.Clear();
        CanEdit = false;
        NeedsUserSecretsId = false;
        StoreError = null;
        StoreWarnings = string.Empty;
        OnEntryChanged();
        SetSelectionQuietly(null);
    }

    /// <summary>The secrets as nested JSON, for an appsettings file.</summary>
    public string ExportJson() => SecretsExport.ToNestedJson(Entries.Select(e => e.ToPair()));

    /// <summary>The secrets as environment variables (Section__Key=value).</summary>
    public string ExportEnvironment() => SecretsExport.ToEnvironmentVariables(Entries.Select(e => e.ToPair()));

    /// <summary>The hub asks before it closes: unsaved secrets are saved, dropped, or the close is cancelled.</summary>
    public Task<bool> CanCloseAsync() => ConfirmLeaveAsync();

    /// <summary>Messages also show in the hub's status toast.</summary>
    partial void OnStatusMessageChanged(string value)
    {
        // The tool's header shows the scan and its summary: don't repeat them in the status line.
        if (value.Length > 0 && value != "Ready." && value != ScanSummary)
        {
            _host.Notifier.ShowInfo(value);
        }
    }
}
