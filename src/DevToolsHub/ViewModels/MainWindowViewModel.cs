using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Services;

namespace DevToolsHub.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, INotifier
{
    public const string FavoritesHeader = "Favourites";

    private readonly HubSettingsStore _settingsStore;
    private readonly IUpdateService _updates;
    private readonly ShellSettings _settings;
    private readonly List<ToolItemViewModel> _allTools;
    private readonly Dictionary<string, object> _openTools = new(StringComparer.Ordinal);
    private readonly bool _starting;
    private DispatcherTimer? _statusTimer;

    /// <summary>The host given to modules; set by the app once the window exists.</summary>
    public IToolHost? Host { get; set; }

    public MainWindowViewModel(IReadOnlyList<IToolModule> modules, HubSettingsStore settingsStore, IUpdateService updates)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _settingsStore = settingsStore;
        _updates = updates;
        _settings = settingsStore.LoadShell();
        _allTools = [.. modules
            .Select((m, i) => (Module: m, Index: i))
            .OrderBy(x => x.Module.Group)
            .ThenBy(x => x.Index)
            .Select(x => new ToolItemViewModel(x.Module) { IsFavorite = _settings.Favorites.Contains(x.Module.Id) })];
        _starting = true;
        SelectedTheme = Themes.Contains(_settings.Theme) ? _settings.Theme : "System";
        _starting = false;
        RefreshList();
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

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ToolItemViewModel? _selectedTool;

    [ObservableProperty]
    private NavEntry? _selectedEntry;

    [ObservableProperty]
    private string _currentBadge = string.Empty;

    [ObservableProperty]
    private string _currentGroupKey = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCurrentTool))]
    private object? _currentTool;

    [ObservableProperty]
    private string _currentTitle = "DevToolsHub";

    [ObservableProperty]
    private string _currentDescription = string.Empty;

    [ObservableProperty]
    private string _selectedTheme = "System";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusMessage = string.Empty;

    public bool HasStatus => StatusMessage.Length > 0;

    [ObservableProperty]
    private bool _isStatusError;

    public bool HasCurrentTool => CurrentTool is not null;

    public bool HasNoResults => Tools.Count == 0;

    /// <summary>Opens the tool used last time, or the first one.</summary>
    public void OpenInitialTool() =>
        SelectedTool = _allTools.FirstOrDefault(t => t.Id == _settings.LastToolId) ?? Tools.FirstOrDefault();

    partial void OnSearchTextChanged(string value) => RefreshList();

    partial void OnSelectedEntryChanged(NavEntry? value)
    {
        if (value is ToolItemViewModel tool)
        {
            SelectedTool = tool;
        }
    }

    partial void OnSelectedToolChanged(ToolItemViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        SelectedEntry = value;

        if (!_openTools.TryGetValue(value.Id, out var viewModel))
        {
            viewModel = value.Module.CreateViewModel(Host ?? throw new InvalidOperationException("The tool host isn't ready."));
            _openTools[value.Id] = viewModel;
        }

        CurrentTool = viewModel;
        CurrentTitle = value.Title;
        CurrentBadge = value.Badge;
        CurrentGroupKey = value.GroupKey;
        CurrentDescription = value.Description;
        if (_settings.LastToolId != value.Id)
        {
            _settings.LastToolId = value.Id;
            _settingsStore.SaveShell(_settings);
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
        var matches = _allTools.Where(t => t.Matches(SearchText)).ToList();
        var ordered = matches.Where(t => t.IsFavorite).Concat(matches.Where(t => !t.IsFavorite)).ToList();
        Tools.Clear();
        Entries.Clear();
        string? lastHeader = null;
        foreach (var tool in ordered)
        {
            tool.Header = tool.IsFavorite ? FavoritesHeader : tool.GroupTitle;
            if (tool.Header != lastHeader)
            {
                Entries.Add(new GroupHeaderViewModel(tool.Header));
                lastHeader = tool.Header;
            }

            Tools.Add(tool);
            Entries.Add(tool);
        }

        if (selected is not null && Tools.Contains(selected))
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

        return true;
    }

    /// <summary>Called when the window closes: tools that hold processes or files let go of them.</summary>
    public void CloseTools()
    {
        foreach (var tool in _openTools.Values.OfType<IDisposable>())
        {
            tool.Dispose();
        }

        _openTools.Clear();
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

    private void ShowStatus(string message, bool isError)
    {
        StatusMessage = message;
        IsStatusError = isError;
        if (Application.Current is null)
        {
            return;
        }

        _statusTimer?.Stop();
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(isError ? 12 : 6) };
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
