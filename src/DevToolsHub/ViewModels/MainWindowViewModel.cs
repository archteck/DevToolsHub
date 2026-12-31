using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, INotifier, IToolOpener
{
    public const string FavoritesHeader = "Favourites";
    private const int MaxRecent = 6;
    private const int MaxMessages = 100;
    public const string ResultsHeader = "Results";

    /// <summary>Kept as the last tool when the solution page was the last thing open.</summary>
    private const string SolutionPage = "solution";

    private readonly HubSettingsStore _settingsStore;
    private readonly IUpdateService _updates;
    private readonly ShellSettings _settings;
    private readonly List<ToolItemViewModel> _everyTool;
    private List<ToolItemViewModel> _allTools;
    private readonly Dictionary<string, object> _openTools = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IDisposable> _toolScopes = new(StringComparer.Ordinal);
    private readonly bool _starting;
    private DispatcherTimer? _statusTimer;
    private bool _routing;
    private string? _pendingText;
    private IReadOnlyList<string>? _pendingFiles;

    /// <summary>The host given to modules; set by the app once the window exists.</summary>
    public IToolHost? Host
    {
        get;
        set
        {
            field = value;
            Solution.Host = value;
        }
    }

    public MainWindowViewModel(IReadOnlyList<IToolModule> modules, HubSettingsStore settingsStore, IUpdateService updates)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _settingsStore = settingsStore;
        _updates = updates;
        _settings = settingsStore.LoadShell();
        _settings.CollapsedGroups = ModuleCatalog.CurrentGroups(_settings.CollapsedGroups);
        Workspace = new Workspace(_settings.WorkspaceFolder, folder =>
        {
            _settings.WorkspaceFolder = folder;
            _settingsStore.SaveShell(_settings);
        });
        Workspace.FolderChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(WorkspaceName));
            OnPropertyChanged(nameof(WorkspaceTip));
            OnPropertyChanged(nameof(HasWorkspace));
        };
        Home = new HomeViewModel(Workspace, settingsStore);
        Solution = new SolutionViewModel(Workspace, settingsStore, _settings.Solution, solution =>
        {
            _settings.Solution = solution;
            _settingsStore.SaveShell(_settings);
        });
        Workspace.FolderChanged += (_, _) =>
        {
            CameFromSolution = false;
            _ = Solution.FollowWorkspaceAsync(() => IsSolution);
        };
        _everyTool = [.. modules
            .Select((m, i) => (Module: m, Index: i))
            .OrderBy(x => x.Module.Group)
            .ThenBy(x => x.Index)
            .Select(x => new ToolItemViewModel(x.Module) { IsFavorite = _settings.Favorites.Contains(x.Module.Id) })];
        _allTools = [.. _everyTool.Where(t => !_settings.DisabledTools.Contains(t.Id))];
        foreach (var (key, size) in _settings.PaneSizes)
        {
            PaneSplitter.Sizes[key] = size;
        }

        _starting = true;
        SelectedTheme = Themes.Contains(_settings.Theme) ? _settings.Theme : "System";
        _starting = false;
        SettingsGroups = [.. _everyTool.GroupBy(t => t.GroupTitle).Select(g => new SettingsGroupViewModel(
            g.Key, g.First().GroupKey, [.. g.Select(t => new ToolToggleViewModel(t, !_settings.DisabledTools.Contains(t.Id), SetToolEnabled))]))];
        RefreshHome();
        RefreshList();
        RefreshRecent();
        ShowsAllTools = Favorites.Count == 0 && RecentTools.Count == 0;
    }

    /// <summary>The folder of repositories the scanning tools share; given to modules through the host.</summary>
    public Workspace Workspace { get; }

    public bool HasWorkspace => Workspace.Folder is not null;

    /// <summary>The folder's own name, for the side bar.</summary>
    public string WorkspaceName => Workspace.Folder is { } folder
        ? Path.GetFileName(folder) is { Length: > 0 } name ? name : folder
        : "Choose a folder...";

    public string WorkspaceTip => Workspace.Folder is { } folder
        ? $"{folder}\nThe EF Core, user secrets, NuGet, .http and repository tools all scan this folder, and file pickers open in it. Click to change it."
        : "The folder that holds your repositories. The EF Core, user secrets, NuGet, .http and repository tools all scan it, and file pickers open in it.";

    [RelayCommand]
    private async Task ChooseWorkspaceAsync()
    {
        if (Host is null)
        {
            return;
        }

        if (await Host.Dialogs.PickFolderAsync("The folder that holds your repositories", Workspace.Folder) is { } folder)
        {
            Workspace.SetFolder(folder);
            ShowInfo($"Workspace: {folder}. The tools that scan repositories now use it.");
        }
    }

    // ---------------------------------------------------------------- home page

    /// <summary>Every tool that is turned on, by group: the home page's cards.</summary>
    public ObservableCollection<HomeGroupViewModel> HomeGroups { get; } = [];

    /// <summary>How the workspace is: the numbers and repositories at the top of the home page.</summary>
    public HomeViewModel Home { get; }

    /// <summary>One solution, with what the tools find in it.</summary>
    public SolutionViewModel Solution { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCurrentTool))]
    private bool _isSolution;

    /// <summary>The open tool was opened from the solution page: a button goes back to it.</summary>
    [ObservableProperty]
    private bool _cameFromSolution;

    [RelayCommand]
    private void GoSolution()
    {
        LeaveTool("Solution");
        IsSolution = true;
        _settings.LastToolId = SolutionPage;
        _settingsStore.SaveShell(_settings);
        RefreshRecent();
    }

    /// <summary>No tool is open: one of the pages of the shell shows.</summary>
    private void LeaveTool(string title)
    {
        IsHome = IsSettings = IsSolution = CameFromSolution = false;
        CurrentTool = null;
        SelectedEntry = null;
        SelectedTool = null;
        CurrentTitle = title;
        ClearSuggestions();
        OnPropertyChanged(nameof(HasExample));
    }

    /// <summary>The tools with a star, to open from the home page.</summary>
    public ObservableCollection<ToolItemViewModel> Favorites { get; } = [];

    public bool HasFavorites => Favorites.Count > 0;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCurrentTool), nameof(ShowsRecentTiles))]
    private bool _isHome;

    /// <summary>The home page lists every tool with what it does; open only while there is nothing of the user's own to show.</summary>
    [ObservableProperty]
    private bool _showsAllTools;

    public string AllToolsText => $"All {_allTools.Count} tools, and what each one does";

    /// <summary>The first steps show until the user has read them.</summary>
    public bool ShowsTips => !_settings.TipsHidden;

    [RelayCommand]
    private void HideTips()
    {
        _settings.TipsHidden = true;
        _settingsStore.SaveShell(_settings);
        OnPropertyChanged(nameof(ShowsTips));
    }

    [RelayCommand]
    private void ToggleAllTools() => ShowsAllTools = !ShowsAllTools;

    // ---------------------------------------------------------------- side bar width

    private bool _openedWhileNarrow;
    private bool _openedToSearch;

    /// <summary>Set by the window when it is too narrow for the whole side bar and a tool.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsRail), nameof(SideBarWidth), nameof(RailTip))]
    private bool _isNarrow;

    partial void OnIsNarrowChanged(bool value) => _openedWhileNarrow = false;

    /// <summary>The side bar shows only the icons.</summary>
    public bool IsRail => !_openedToSearch && (IsNarrow ? !_openedWhileNarrow : _settings.SideBarCollapsed);

    public double SideBarWidth => IsRail ? 60 : 264;

    public string RailTip => IsRail ? "Show the names in the side bar (Ctrl+B)" : "Only the icons in the side bar (Ctrl+B)";

    [RelayCommand]
    private void ToggleSideBar()
    {
        _openedToSearch = false;
        if (IsNarrow)
        {
            _openedWhileNarrow = !_openedWhileNarrow;
        }
        else
        {
            _settings.SideBarCollapsed = !_settings.SideBarCollapsed;
            _settingsStore.SaveShell(_settings);
        }

        if (IsRail)
        {
            // The search box goes away with the names: so does what it was filtering.
            SearchText = string.Empty;
        }

        OnRailChanged();
    }

    /// <summary>Ctrl+K on the rail opens the whole side bar for the search; it closes again with it.</summary>
    public void OpenSearch()
    {
        if (IsRail)
        {
            _openedToSearch = true;
            OnRailChanged();
        }
    }

    public void CloseSearch()
    {
        SearchText = string.Empty;
        if (_openedToSearch)
        {
            _openedToSearch = false;
            OnRailChanged();
        }
    }

    private void OnRailChanged()
    {
        OnPropertyChanged(nameof(IsRail));
        OnPropertyChanged(nameof(SideBarWidth));
        OnPropertyChanged(nameof(RailTip));
    }

    /// <summary>From a repository on the home page to the tool that has them all.</summary>
    [RelayCommand]
    private void OpenRepositories() => OpenTool(_allTools.FirstOrDefault(t => t.Id == "git-repos"));

    private void RefreshHome()
    {
        HomeGroups.Clear();
        foreach (var group in _allTools.GroupBy(t => t.GroupTitle))
        {
            HomeGroups.Add(new HomeGroupViewModel(group.Key, group.First().GroupKey, [.. group]));
        }

        Home.SetTools(_allTools);
        Solution.SetTools(_allTools);
        OnPropertyChanged(nameof(AllToolsText));
    }

    [RelayCommand]
    private void GoHome()
    {
        LeaveTool("DevToolsHub");
        IsHome = true;
        _settings.LastToolId = null;
        _settingsStore.SaveShell(_settings);
        RefreshRecent();
    }

    // ---------------------------------------------------------------- settings: tools turned on and off

    /// <summary>Every tool, by group, with a switch: the settings page.</summary>
    public IReadOnlyList<SettingsGroupViewModel> SettingsGroups { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCurrentTool))]
    private bool _isSettings;

    public string EnabledSummary => $"{_allTools.Count} of {_everyTool.Count} tools turned on.";

    [RelayCommand]
    private void GoSettings()
    {
        LeaveTool("Settings");
        IsSettings = true;
        OnPropertyChanged(nameof(EnabledSummary));
    }

    [RelayCommand]
    private static void EnableGroup(SettingsGroupViewModel? group) => group?.SetAll(true);

    [RelayCommand]
    private static void DisableGroup(SettingsGroupViewModel? group) => group?.SetAll(false);

    /// <summary>
    /// A tool turned off leaves the side bar, the home page, search, Recent and paste anything; if it
    /// was open, its view model is let go (and disposed), so it holds no memory, files or keys.
    /// </summary>
    public void SetToolEnabled(string id, bool enabled)
    {
        var changed = enabled ? _settings.DisabledTools.Remove(id) : !_settings.DisabledTools.Contains(id);
        if (!changed)
        {
            return;
        }

        if (!enabled)
        {
            _settings.DisabledTools.Add(id);
            Release(id);

            if (SelectedTool?.Id == id)
            {
                SelectedTool = null;
                CurrentTool = null;
            }

            if (_settings.LastToolId == id)
            {
                _settings.LastToolId = null;
            }
        }

        _settingsStore.SaveShell(_settings);
        _allTools = [.. _everyTool.Where(t => !_settings.DisabledTools.Contains(t.Id))];
        RefreshHome();
        RefreshList();
        RefreshRecent();
        OnPropertyChanged(nameof(EnabledSummary));
    }

    // ---------------------------------------------------------------- examples

    /// <summary>The open tool can fill itself with a sample: "Try an example" shows above it.</summary>
    public bool HasExample => CurrentTool is IHasExample { HasExample: true };

    [RelayCommand]
    private void LoadExample()
    {
        if (CurrentTool is IHasExample { HasExample: true } tool)
        {
            tool.LoadExample();
        }
    }

    // ---------------------------------------------------------------- side bar groups

    /// <summary>A click on a group's title folds it away, or opens it again.</summary>
    [RelayCommand]
    private void ToggleGroup(GroupHeaderViewModel? header)
    {
        if (header is null || header.Title is FavoritesHeader or ResultsHeader || SearchText.Length > 0)
        {
            return;
        }

        if (!_settings.CollapsedGroups.Remove(header.Title))
        {
            _settings.CollapsedGroups.Add(header.Title);
        }

        _settingsStore.SaveShell(_settings);
        RefreshList();
    }

    // ---------------------------------------------------------------- about and memory

    /// <summary>Gives memory back now (the About menu); set by the app.</summary>
    public Action? TrimMemory { get; set; }

    [ObservableProperty]
    private string _memoryText = string.Empty;

    [RelayCommand]
    private void RefreshMemory()
    {
        var info = GC.GetGCMemoryInfo();
        MemoryText = $"Memory in use: {Environment.WorkingSet / 1048576:N0} MB (managed heap {GC.GetTotalMemory(false) / 1048576:N0} MB, "
            + $"committed {info.TotalCommittedBytes / 1048576:N0} MB). {_openTools.Count} of {_allTools.Count} tools opened.";
    }

    [RelayCommand]
    private void FreeMemory()
    {
        var before = Environment.WorkingSet;
        TrimMemory?.Invoke();
        RefreshMemory();
        ShowInfo($"Memory: {before / 1048576:N0} MB -> {Environment.WorkingSet / 1048576:N0} MB.");
    }

    [RelayCommand]
    private async Task OpenLogsFolderAsync()
    {
        if (Host is not null && !await Host.Dialogs.OpenInSystemAsync(HubLog.Folder))
        {
            ShowError($"Couldn't open {HubLog.Folder}.");
        }
    }

    public static string AppVersion =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?.Split('+')[0] ?? "0.0.0";

    public static string WindowTitle => $"DevToolsHub {AppVersion}";

    /// <summary>The tools that match the search, favourites first.</summary>
    public ObservableCollection<ToolItemViewModel> Tools { get; } = [];

    /// <summary>What the side bar shows: <see cref="Tools"/> with group headers between them.</summary>
    public ObservableCollection<NavEntry> Entries { get; } = [];

    public IReadOnlyList<string> Themes { get; } = ["System", "Light", "Dark"];

    /// <summary>The tools opened last, but not the one open now: small tiles under the search box.</summary>
    public ObservableCollection<ToolItemViewModel> RecentTools { get; } = [];

    /// <summary>The other tools that fit what was just pasted or dropped.</summary>
    public ObservableCollection<SuggestionViewModel> Suggestions { get; } = [];

    public bool HasRecent => RecentTools.Count > 0;

    /// <summary>The tiles in the side bar: not while searching, nor on the home page, which has the same tools by name.</summary>
    public bool ShowsRecentTiles => HasRecent && SearchText.Length == 0 && !IsHome;

    public bool HasSuggestions => Suggestions.Count > 0;

    [ObservableProperty]
    private string _suggestionTitle = string.Empty;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ToolItemViewModel? _selectedTool;

    [ObservableProperty]
    private NavEntry? _selectedEntry;

    [ObservableProperty]
    private string _currentIcon = string.Empty;

    [ObservableProperty]
    private string _currentGroupKey = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCurrentTool))]
    private object? _currentTool;

    [ObservableProperty]
    private string _currentTitle = "DevToolsHub";

    [ObservableProperty]
    private string _currentDescription = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ThemeIcon), nameof(ThemeTip))]
    private string _selectedTheme = "System";

    public string ThemeIcon => "Theme" + SelectedTheme;

    public string ThemeTip => $"Theme: {SelectedTheme}";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusMessage = string.Empty;

    public bool HasStatus => StatusMessage.Length > 0;

    [ObservableProperty]
    private bool _isStatusError;

    public bool HasCurrentTool => CurrentTool is not null && !IsHome && !IsSettings && !IsSolution;

    public bool HasNoResults => Tools.Count == 0;

    /// <summary>Where the window was when it was closed last time.</summary>
    public WindowPlacement? SavedPlacement => _settings.Window;

    public void SavePlacement(WindowPlacement placement)
    {
        _settings.Window = placement;
        _settingsStore.SaveShell(_settings);
    }

    /// <summary>Keeps the panes as the user dragged them.</summary>
    public void SavePaneSizes()
    {
        _settings.PaneSizes = new Dictionary<string, string>(PaneSplitter.Sizes);
        _settingsStore.SaveShell(_settings);
    }

    /// <summary>Opens the tool used last time, or the home page.</summary>
    public void OpenInitialTool()
    {
        if (_allTools.FirstOrDefault(t => t.Id == _settings.LastToolId) is { } tool)
        {
            SelectedTool = tool;
        }
        else if (_settings.LastToolId == SolutionPage && Solution.HasSolution)
        {
            GoSolution();
        }
        else
        {
            GoHome();
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        RefreshList();
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(ShowsRecentTiles));
    }

    partial void OnSelectedEntryChanged(NavEntry? value)
    {
        if (value is ToolItemViewModel tool)
        {
            SelectedTool = tool;
        }
        else if (value is GroupHeaderViewModel header)
        {
            // A header isn't a place to stay: fold or unfold it and keep the open tool selected.
            Dispatcher.UIThread.Post(() =>
            {
                ToggleGroup(header);
                SelectedEntry = SelectedTool is { } open && Entries.Contains(open) ? open : null;
            });
        }
    }

    partial void OnSelectedToolChanged(ToolItemViewModel? value)
    {
        // What the tool before said would read as if this one said it; it stays in Messages.
        DismissStatus();
        if (value is null)
        {
            return;
        }

        if (_openedToSearch)
        {
            CloseSearch();
        }

        IsHome = IsSettings = IsSolution = CameFromSolution = false;
        if (_settings.CollapsedGroups.Contains(value.GroupTitle) && !value.IsFavorite)
        {
            // Opening a tool of a folded group (from Recent, search, paste anything) opens the group.
            _settings.CollapsedGroups.Remove(value.GroupTitle);
            RefreshList();
        }

        SelectedEntry = value;

        if (!_openTools.TryGetValue(value.Id, out var viewModel))
        {
            var host = Host ?? throw new InvalidOperationException("The tool host isn't ready.");
            if (host is ToolHost shared)
            {
                // Each tool sees the workspace through its own scope: closing the tool lets go of its handlers.
                var scope = new ScopedWorkspace(shared.Workspace);
                _toolScopes[value.Id] = scope;
                host = shared.WithWorkspace(scope);
            }

            viewModel = value.Module.CreateViewModel(host);
            _openTools[value.Id] = viewModel;
        }

        CurrentTool = viewModel;
        CurrentTitle = value.Title;
        CurrentIcon = value.Icon;
        CurrentGroupKey = value.GroupKey;
        CurrentDescription = value.Description;
        OnPropertyChanged(nameof(HasExample));
        if (!_routing)
        {
            ClearSuggestions();
        }

        _settings.Recent.Remove(value.Id);
        _settings.Recent.Insert(0, value.Id);
        if (_settings.Recent.Count > MaxRecent + 1)
        {
            _settings.Recent.RemoveRange(MaxRecent + 1, _settings.Recent.Count - MaxRecent - 1);
        }

        _settings.LastToolId = value.Id;
        _settingsStore.SaveShell(_settings);
        RefreshRecent();
    }

    private void RefreshRecent()
    {
        RecentTools.Clear();
        foreach (var id in _settings.Recent.Where(id => id != SelectedTool?.Id).Take(MaxRecent))
        {
            if (_allTools.FirstOrDefault(t => t.Id == id) is { } tool)
            {
                RecentTools.Add(tool);
            }
        }

        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(ShowsRecentTiles));
    }

    [RelayCommand]
    private void OpenTool(ToolItemViewModel? tool)
    {
        if (tool is not null)
        {
            SearchText = string.Empty;
            SelectedTool = tool;
        }
    }

    /// <summary>A tool sends the user to another one, at what it found.</summary>
    public async Task OpenAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var back = IsSolution || CameFromSolution;
        if (!OpenById(target.ToolId))
        {
            return;
        }

        CameFromSolution = back;
        if (CurrentTool is IShowsTarget shows)
        {
            await shows.ShowAsync(target);
        }
    }

    /// <summary>A tool hands another one a text it has: an exception of a log, say.</summary>
    public void OpenText(string toolId, string text)
    {
        if (OpenById(toolId) && CurrentTool is IAcceptsText accepts)
        {
            accepts.ReceiveText(text);
        }
    }

    private bool OpenById(string toolId)
    {
        if (_allTools.FirstOrDefault(t => t.Id == toolId) is not { } tool)
        {
            var name = _everyTool.FirstOrDefault(t => t.Id == toolId)?.Title ?? toolId;
            ShowError($"{name} is turned off: turn it on in Settings to open it from here.");
            return false;
        }

        OpenTool(tool);
        return true;
    }

    // ---------------------------------------------------------------- paste anything, drop anything

    /// <summary>Ctrl+Shift+V: reads the clipboard and opens the tool that fits it, with the text in it.</summary>
    [RelayCommand]
    private async Task PasteAnythingAsync()
    {
        if (Host is null)
        {
            return;
        }

        var text = await Host.Clipboard.GetTextAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowError("The clipboard has no text. Copy something first: a JWT, JSON, an EF Core log, a connection string...");
            return;
        }

        OpenText(text);
    }

    /// <summary>Opens the tool that fits the text best and offers the others.</summary>
    public void OpenText(string text)
    {
        // A copied path (from Explorer's "Copy as path", quotes and all) opens the file itself.
        var path = text.Trim().Trim('"');
        if (!path.Contains('\n', StringComparison.Ordinal) && Path.IsPathFullyQualified(path) && File.Exists(path))
        {
            OpenFiles([path]);
            return;
        }

        var matches = Known(ContentDetector.Detect(text));
        if (matches.Count == 0)
        {
            ShowError("Nothing here fits that text.");
            return;
        }

        _pendingText = text;
        _pendingFiles = null;
        Route(matches, matches[0]);
    }

    /// <summary>Files dropped on the window: two files are compared, one opens in the tool that fits it.</summary>
    public void OpenFiles(IReadOnlyList<string> paths)
    {
        // Any number of logs open together; the other tools take one file, or two to compare.
        var files = paths.Where(File.Exists).ToList();
        var logs = files.Count > 1 && files.TrueForAll(f => ContentDetector.ForFile(f) is [{ ToolId: "json-logs" }, ..]);
        files = logs ? files : [.. files.Take(2)];
        if (files.Count == 0)
        {
            OpenFolder(paths);
            return;
        }

        List<(ToolItemViewModel Tool, string What)> matches;
        if (logs)
        {
            matches = Known([new("json-logs", files.Count == 2 ? "two logs" : "logs"), .. files.Count == 2 ? new[] { new ContentMatch("text-diff", "two files") } : []]);
        }
        else if (files.Count == 2)
        {
            var bothJson = files.TrueForAll(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
            var bothConfig = files.TrueForAll(f => f.EndsWith(".config", StringComparison.OrdinalIgnoreCase));
            var list = new List<ContentMatch>();
            if (files.TrueForAll(ContentDetector.IsOpenApi))
            {
                list.Add(new("openapi-compare", "two OpenAPI descriptions"));
            }
            else if (bothJson)
            {
                list.Add(new("appsettings", "two settings files"));
            }
            else if (bothConfig)
            {
                list.Add(new("web-config-transform", "a .config and its transform"));
            }

            list.Add(new("text-diff", "two files"));
            matches = Known(list);
        }
        else
        {
            matches = Known(ContentDetector.ForFile(files[0]));
        }

        if (matches.Count == 0)
        {
            ShowError("No tool opens that file.");
            return;
        }

        _pendingText = null;
        _pendingFiles = files;
        Route(matches, matches[0]);
    }

    /// <summary>A folder dropped on the window: the one where an app writes its logs, or the one where it was published.</summary>
    private void OpenFolder(IReadOnlyList<string> paths)
    {
        ContentMatch? found = null;
        try
        {
            if (paths.Count == 1 && Directory.Exists(paths[0]))
            {
                // A published app can have its logs next to it: the assemblies say what the folder is.
                found = AssemblyFolder.HasAssemblies(paths[0]) ? new("assembly-info", "a published folder")
                    : LogFolder.List(paths[0]).Any(f => f.IsDayInName || ContentDetector.ForFile(f.Path) is [{ ToolId: "json-logs" }, ..]) ? new("json-logs", "a folder of logs")
                    : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Can't be read: the same as one with nothing for a tool.
        }

        if (found is null || Known([found]) is not [var match])
        {
            ShowError("Drop files, a folder with logs, or a published folder.");
            return;
        }

        _pendingText = null;
        _pendingFiles = paths;
        Route([match], match);
    }

    [RelayCommand]
    private void OpenSuggestion(SuggestionViewModel? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }

        var all = Suggestions.Select(s => (s.Tool, s.What)).Prepend((SelectedTool!, string.Empty)).ToList();
        Route(all.Where(x => x.Item1 is not null).ToList(), (suggestion.Tool, suggestion.What));
    }

    [RelayCommand]
    private void ClearSuggestions()
    {
        Suggestions.Clear();
        SuggestionTitle = string.Empty;
        OnPropertyChanged(nameof(HasSuggestions));
    }

    private List<(ToolItemViewModel Tool, string What)> Known(IEnumerable<ContentMatch> matches) =>
        [.. matches
            .Select(m => (Tool: _allTools.FirstOrDefault(t => t.Id == m.ToolId), m.What))
            .Where(x => x.Tool is not null)
            .Select(x => (x.Tool!, x.What))
            .DistinctBy(x => x.Item1.Id)];

    private void Route(IReadOnlyList<(ToolItemViewModel Tool, string What)> matches, (ToolItemViewModel Tool, string What) chosen)
    {
        _routing = true;
        try
        {
            SearchText = string.Empty;
            SelectedTool = chosen.Tool;
        }
        finally
        {
            _routing = false;
        }

        Suggestions.Clear();
        foreach (var match in matches.Where(m => m.Tool.Id != chosen.Tool.Id))
        {
            Suggestions.Add(new SuggestionViewModel(match.Tool, match.What));
        }

        var what = string.IsNullOrEmpty(chosen.What) ? matches.FirstOrDefault(m => m.Tool.Id == chosen.Tool.Id).What : chosen.What;
        SuggestionTitle = string.IsNullOrEmpty(what) ? "Also open it in:" : $"Looks like {what}. Also open it in:";
        if (Suggestions.Count == 0)
        {
            SuggestionTitle = string.Empty;
        }

        OnPropertyChanged(nameof(HasSuggestions));
        _ = DeliverAsync(chosen.Tool, what);
    }

    private async Task DeliverAsync(ToolItemViewModel tool, string? what)
    {
        var viewModel = CurrentTool;
        try
        {
            if (_pendingFiles is { } files)
            {
                if (viewModel is IAcceptsFiles accepts)
                {
                    await accepts.OpenFilesAsync(files);
                }
                else if (viewModel is IAcceptsText text && files.Count == 1 && ContentDetector.IsText(files[0]))
                {
                    text.ReceiveText(await File.ReadAllTextAsync(files[0]));
                }
                else
                {
                    ShowError($"{tool.Title} can't open files: use its own buttons.");
                    return;
                }

                ShowInfo(files.Count > 2 ? $"Opened {files.Count} files in {tool.Title}." : files.Count == 2 ? $"Opened both files in {tool.Title}." : $"Opened {Path.GetFileName(files[0])} in {tool.Title}.");
            }
            else if (_pendingText is { } pasted)
            {
                if (viewModel is IAcceptsText text)
                {
                    text.ReceiveText(pasted);
                    ShowInfo(string.IsNullOrEmpty(what) ? $"Pasted into {tool.Title}." : $"Looks like {what}: pasted into {tool.Title}.");
                }
                else
                {
                    ShowInfo($"Opened {tool.Title}: paste it with the tool's own buttons.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    partial void OnSelectedThemeChanged(string value)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = value switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }

        if (!_starting && _settings.Theme != value)
        {
            _settings.Theme = value;
            _settingsStore.SaveShell(_settings);
        }
    }

    /// <summary>Favourites first, then by group; a header above the first item of each part.</summary>
    private void RefreshList()
    {
        var selected = SelectedTool;
        var searching = SearchText.Trim().Length > 0;

        // While searching, the best match comes first (Enter opens it), whatever its group.
        var ordered = searching
            ? _allTools.Select(t => (Tool: t, Score: t.Score(SearchText))).Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score).ThenByDescending(x => x.Tool.IsFavorite).Select(x => x.Tool).ToList()
            : _allTools.OrderByDescending(t => t.IsFavorite).ToList();
        Tools.Clear();
        Entries.Clear();
        foreach (var tool in _everyTool)
        {
            tool.IsBestMatch = searching && ordered.Count > 0 && ReferenceEquals(tool, ordered[0]);
        }

        Favorites.Clear();
        foreach (var tool in _allTools.Where(t => t.IsFavorite))
        {
            Favorites.Add(tool);
        }

        OnPropertyChanged(nameof(HasFavorites));
        string? lastHeader = null;
        foreach (var tool in ordered)
        {
            tool.Header = searching ? ResultsHeader : tool.IsFavorite ? FavoritesHeader : tool.GroupTitle;
            var collapsed = !searching && tool.Header != FavoritesHeader && _settings.CollapsedGroups.Contains(tool.Header);
            if (tool.Header != lastHeader)
            {
                var count = searching ? ordered.Count : ordered.Count(t => (t.IsFavorite ? FavoritesHeader : t.GroupTitle) == tool.Header);
                Entries.Add(new GroupHeaderViewModel(tool.Header, collapsed, count, canFold: !searching && tool.Header != FavoritesHeader));
                lastHeader = tool.Header;
            }

            Tools.Add(tool);
            if (!collapsed)
            {
                Entries.Add(tool);
            }
        }

        if (selected is not null && Entries.Contains(selected))
        {
            SelectedEntry = selected;
        }

        OnPropertyChanged(nameof(HasNoResults));
    }

    [RelayCommand]
    private void ToggleFavorite(ToolItemViewModel? tool)
    {
        if (tool is null)
        {
            return;
        }

        tool.IsFavorite = !tool.IsFavorite;
        _settings.Favorites = [.. _allTools.Where(t => t.IsFavorite).Select(t => t.Id)];
        _settingsStore.SaveShell(_settings);
        RefreshList();
    }

    /// <summary>Asks the open tools with work that can be lost (unsaved files) whether the window may close.</summary>
    public async Task<bool> CanCloseAsync()
    {
        // Asking a tool shows it, but it isn't the one the user was in: the next start opens that one.
        var (last, recent, collapsed) = (_settings.LastToolId, _settings.Recent.ToList(), _settings.CollapsedGroups.ToList());
        foreach (var (id, tool) in _openTools.ToList())
        {
            if (tool is not IClosingGuard guard)
            {
                continue;
            }

            if (_allTools.FirstOrDefault(t => t.Id == id) is { } item)
            {
                SelectedTool = item;
            }

            if (!await guard.CanCloseAsync())
            {
                return false;
            }
        }

        (_settings.LastToolId, _settings.Recent, _settings.CollapsedGroups) = (last, recent, collapsed);
        _settingsStore.SaveShell(_settings);
        return true;
    }

    /// <summary>Called when the window closes: tools that hold processes or files let go of them.</summary>
    public void CloseTools()
    {
        Home.Dispose();
        Solution.Dispose();
        foreach (var id in _openTools.Keys.ToList())
        {
            Release(id);
        }
    }

    /// <summary>Lets go of an open tool: its view model is disposed and stops following the workspace.</summary>
    private void Release(string id)
    {
        if (_openTools.Remove(id, out var viewModel) && viewModel is IDisposable disposable)
        {
            disposable.Dispose();
        }

        if (_toolScopes.Remove(id, out var scope))
        {
            scope.Dispose();
        }
    }

    /// <summary>
    /// Closes the open tool (the ✕ next to its title, or Ctrl+W): it asks first when it has unsaved work, lets go of
    /// its memory, files and processes, and the home page shows. Opening it again starts it fresh.
    /// </summary>
    [RelayCommand]
    private async Task CloseToolAsync()
    {
        if (SelectedTool is not { } tool || !HasCurrentTool)
        {
            return;
        }

        if (_openTools.TryGetValue(tool.Id, out var viewModel) && viewModel is IClosingGuard guard && !await guard.CanCloseAsync())
        {
            return;
        }

        if (CameFromSolution)
        {
            GoSolution();
        }
        else
        {
            GoHome();
        }

        Release(tool.Id);
        RefreshMemory();
        ShowInfo($"Closed {tool.Title}.");
    }

    /// <summary>Enter in the search box opens the first result.</summary>
    public void OpenFirstResult()
    {
        if (Tools.FirstOrDefault() is { } first)
        {
            SelectedTool = first;
        }
    }

    // ---------------------------------------------------------------- status bar (INotifier)
    public void ShowInfo(string message) => ShowStatus(message, false);

    public void ShowError(string message) => ShowStatus(message, true);

    /// <summary>What the tools said since the app opened, newest first: a message that left the status line can still be read.</summary>
    public ObservableCollection<StatusEntry> Messages { get; } = [];

    public bool HasMessages => Messages.Count > 0;

    public string MessagesText => Messages.Count(m => m.IsError) is var errors and > 0
        ? $"Messages ({errors} {(errors == 1 ? "error" : "errors")})"
        : "Messages";

    [RelayCommand]
    private void DismissStatus()
    {
        StatusMessage = string.Empty;
        IsStatusError = false;
    }

    [RelayCommand]
    private void ClearMessages()
    {
        Messages.Clear();
        OnMessagesChanged();
    }

    [RelayCommand]
    private async Task CopyMessagesAsync()
    {
        if (Host is not null && Messages.Count > 0)
        {
            await Host.Clipboard.SetTextAsync(string.Join(Environment.NewLine,
                Messages.Select(m => $"{m.TimeText} {(m.IsError ? "ERROR " : string.Empty)}{m.Message}")));
        }
    }

    private void OnMessagesChanged()
    {
        OnPropertyChanged(nameof(HasMessages));
        OnPropertyChanged(nameof(MessagesText));
    }

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
        Messages.Insert(0, new StatusEntry(DateTime.Now, message, isError));
        if (Messages.Count > MaxMessages)
        {
            Messages.RemoveAt(Messages.Count - 1);
        }

        OnMessagesChanged();
        if (Application.Current is null)
        {
            return;
        }

        // An error stays until it is hidden or another message comes; the rest leaves by itself.
        _statusTimer?.Stop();
        if (isError)
        {
            return;
        }

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _statusTimer.Tick += (_, _) =>
        {
            _statusTimer?.Stop();
            StatusMessage = string.Empty;
            IsStatusError = false;
        };
        _statusTimer.Start();
    }

    // ---------------------------------------------------------------- app updates
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UpdateBannerText))]
    private string? _latestVersion;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanDownloadAppUpdate))]
    private bool _isUpdateAvailable;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanDownloadAppUpdate))]
    private bool _isCheckingUpdate;

    public string UpdateBannerText => $"Version {LatestVersion} is available.";

    public bool CanDownloadAppUpdate => IsUpdateAvailable && !IsCheckingUpdate;

    public async Task CheckForAppUpdateQuietlyAsync()
    {
        try
        {
            var latest = await _updates.GetLatestReleaseAsync();
            if (latest is not null)
            {
                LatestVersion = latest.TagName;
                IsUpdateAvailable = _updates.IsUpdateAvailable(latest.Version);
            }
        }
#pragma warning disable CA1031 // A failed background check is not worth an error at start-up
        catch (Exception)
#pragma warning restore CA1031
        {
            IsUpdateAvailable = false;
        }
    }

    [RelayCommand]
    private async Task CheckForAppUpdateAsync()
    {
        try
        {
            IsCheckingUpdate = true;
            ShowInfo("Checking for app updates...");
            var latest = await _updates.GetLatestReleaseAsync();
            if (latest is null)
            {
                IsUpdateAvailable = false;
                ShowInfo("No release found.");
                return;
            }

            LatestVersion = latest.TagName;
            IsUpdateAvailable = _updates.IsUpdateAvailable(latest.Version);
            ShowInfo(IsUpdateAvailable ? $"Update available: {latest.TagName}." : $"You're up to date ({AppVersion}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
        {
            ShowError($"Update check failed: {ex.Message}");
            IsUpdateAvailable = false;
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private async Task DownloadAndRunUpdateAsync()
    {
        try
        {
            IsCheckingUpdate = true;
            var latest = await _updates.GetLatestReleaseAsync();
            if (latest is null || !_updates.IsUpdateAvailable(latest.Version))
            {
                ShowInfo("No newer version to install.");
                return;
            }

            var progress = new Progress<double>(p => StatusMessage = $"Downloading update... {p:P0}");
            var zipPath = await _updates.DownloadAssetAsync(latest.AssetDownloadUrl, progress);
            var extractedDir = _updates.ExtractToNewFolder(zipPath, latest.TagName);
            if (_updates.StartUpdaterAndExit(extractedDir))
            {
                ShowInfo("Updater launched. The app will close and restart after updating.");
            }
            else
            {
                ShowError($"Update extracted to {extractedDir}, but the updater didn't start. Please update manually.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            ShowError($"Update failed: {ex.Message}");
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }
}
