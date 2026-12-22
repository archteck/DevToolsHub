using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.ViewModels;

/// <summary>One number about the workspace on the home page; a click opens the tool that has the rest.</summary>
public sealed partial class HomeStatViewModel(ToolItemViewModel tool, string title) : ObservableObject
{
    public const string Unknown = "–";

    public ToolItemViewModel Tool { get; } = tool;

    public string Title { get; } = title;

    [ObservableProperty]
    private string _value = Unknown;

    [ObservableProperty]
    private string _detail = string.Empty;

    /// <summary>good, warn, bad, or nothing when there is nothing to judge.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsWarn), nameof(IsBad))]
    private string _state = string.Empty;

    public bool IsWarn => State == "warn";

    public bool IsBad => State == "bad";

    public void Set(string value, string detail, string state = "") => (Value, Detail, State) = (value, detail, state);
}

/// <summary>
/// How the workspace is, for the home page: what isn't committed, what is behind, what runs out of support. It only
/// reads the disk: nothing here goes on the network, so "behind" is as of the last fetch and the vulnerable packages are
/// those of the last check the user made.
/// </summary>
public sealed partial class HomeViewModel : ObservableObject, IDisposable
{
    private const int MaxRepositories = 6;
    private static readonly TimeSpan s_fresh = TimeSpan.FromMinutes(1);

    private readonly IWorkspace _workspace;
    private readonly ISettingsStore _settings;
    private readonly GitRepositories _git;
    private readonly TimeProvider _clock;
    private CancellationTokenSource? _reading;
    private string? _readFolder;
    private DateTimeOffset _readAt;
    private bool _isShown;
    private HomeStatViewModel? _changes;
    private HomeStatViewModel? _behind;
    private HomeStatViewModel? _support;
    private HomeStatViewModel? _packages;

    public HomeViewModel(IWorkspace workspace, ISettingsStore settings, IGitRunner? git = null, TimeProvider? clock = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _settings = settings;
        _git = new GitRepositories(git ?? new GitRunner());
        _clock = clock ?? TimeProvider.System;
        _workspace.FolderChanged += OnFolderChanged;
    }

    public ObservableCollection<HomeStatViewModel> Stats { get; } = [];

    /// <summary>The repositories with something to do: changes not committed, commits to pull or to push.</summary>
    public ObservableCollection<RepoRowViewModel> Attention { get; } = [];

    [ObservableProperty]
    private bool _isReading;

    [ObservableProperty]
    private string _attentionText = string.Empty;

    [ObservableProperty]
    private bool _hasRepositories;

    public bool HasStats => Stats.Count > 0;

    /// <summary>The numbers of the tools that are turned on.</summary>
    public void SetTools(IReadOnlyList<ToolItemViewModel> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        HomeStatViewModel? Stat(string toolId, string title) => tools.FirstOrDefault(t => t.Id == toolId) is { } tool ? new(tool, title) : null;
        _changes = Stat("git-repos", "Not committed");
        _behind = Stat("git-repos", "Behind the remote");
        _support = Stat("project-inventory", "Out of support");
        _packages = Stat("nuget-packages", "Vulnerable packages");
        Stats.Clear();
        foreach (var stat in new[] { _changes, _behind, _support, _packages }.OfType<HomeStatViewModel>())
        {
            Stats.Add(stat);
        }

        OnPropertyChanged(nameof(HasStats));
        _readFolder = null;
    }

    /// <summary>The home page came into view: reads the workspace, unless it was read a moment ago.</summary>
    public async Task ShowAsync()
    {
        _isShown = true;
        ShowPackages();
        if (!Workspace.SamePath(_readFolder, _workspace.Folder) || _clock.GetUtcNow() - _readAt > s_fresh)
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>The home page left the view: what it was still reading stops.</summary>
    public void Hide()
    {
        _isShown = false;
        _reading?.Cancel();
    }

    public void Dispose()
    {
        _workspace.FolderChanged -= OnFolderChanged;
        Hide();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshAsync()
    {
        _reading?.Cancel();
        if (_workspace.Folder is not { } folder || !Directory.Exists(folder))
        {
            Attention.Clear();
            AttentionText = string.Empty;
            HasRepositories = false;
            foreach (var stat in Stats)
            {
                stat.Set(HomeStatViewModel.Unknown, string.Empty);
            }

            _readFolder = null;
            return;
        }

        using var reading = new CancellationTokenSource();
        _reading = reading;
        IsReading = true;
        try
        {
            ShowPackages();
            await Task.WhenAll(ReadRepositoriesAsync(folder, reading.Token), ReadProjectsAsync(folder, reading.Token)).ConfigureAwait(true);
            _readFolder = folder;
            _readAt = _clock.GetUtcNow();
        }
        catch (OperationCanceledException)
        {
            // Another folder, or the page was left: what shows is replaced the next time.
            _readFolder = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AttentionText = "The workspace couldn't be read: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                _reading = null;
                IsReading = false;
            }
        }
    }

    private async Task ReadRepositoriesAsync(string folder, CancellationToken cancellationToken)
    {
        if (_changes is null || _behind is null)
        {
            HasRepositories = false;
            return;
        }

        var paths = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(true);
        var rows = paths.Select(p => new RepoRowViewModel(p, FolderWalker.Relative(folder, p))).ToList();
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(rows.Select(async row =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(true);
            try
            {
                var state = await _git.StatusAsync(row.Path, cancellationToken).ConfigureAwait(true);
                (row.Status, row.Error) = (state.Status, state.Error);
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();

        var of = $"of {Count(rows.Count, "repository", "repositories")}";
        var failed = rows.Count(r => r.HasError);
        var changed = rows.Count(r => r.HasChanges);
        var behind = rows.Count(r => r.IsBehind);
        if (rows.Count == 0)
        {
            _changes.Set(HomeStatViewModel.Unknown, "no git repository here");
            _behind.Set(HomeStatViewModel.Unknown, "no git repository here");
        }
        else if (failed == rows.Count)
        {
            _changes.Set(HomeStatViewModel.Unknown, "git didn't answer");
            _behind.Set(HomeStatViewModel.Unknown, "git didn't answer");
        }
        else
        {
            _changes.Set(Number(changed), failed == 0 ? of : $"{of}, {failed} not read", changed > 0 ? "warn" : "good");
            _behind.Set(Number(behind), rows.Any(r => r.Status?.HasUpstream == true) ? "as of the last fetch" : "no branch follows a remote",
                behind > 0 ? "warn" : "good");
        }

        var attention = rows.Where(r => r.HasChanges || r.IsBehind || r.IsAhead || r.HasError)
            .OrderByDescending(r => r.Status?.Conflicts > 0).ThenByDescending(r => r.IsBehind).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Attention.Clear();
        foreach (var row in attention.Take(MaxRepositories))
        {
            Attention.Add(row);
        }

        HasRepositories = rows.Count > 0;
        AttentionText = attention.Count == 0 ? "Everything is committed, pushed and up to date."
            : attention.Count > MaxRepositories ? $"and {attention.Count - MaxRepositories} more" : string.Empty;
    }

    private async Task ReadProjectsAsync(string folder, CancellationToken cancellationToken)
    {
        if (_support is null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        var projects = await Task.Run(() => ProjectInventory.Scan(folder, cancellationToken), cancellationToken).ConfigureAwait(true);
        cancellationToken.ThrowIfCancellationRequested();
        var states = projects.Select(p => new ProjectRowViewModel(p, folder, today).WorstState).ToList();
        var old = states.Count(s => s == SupportState.OutOfSupport);
        var soon = states.Count(s => s == SupportState.EndingSoon);
        if (projects.Count == 0)
        {
            _support.Set(HomeStatViewModel.Unknown, "no .NET project here");
            return;
        }

        var detail = $"of {Count(projects.Count, "project", "projects")}" + (soon > 0 ? $", {soon} ending soon" : string.Empty);
        _support.Set(Number(old), detail, old > 0 ? "bad" : soon > 0 ? "warn" : "good");
    }

    /// <summary>From the last check in NuGet packages: asking the feeds is left to the user.</summary>
    private void ShowPackages()
    {
        if (_packages is null)
        {
            return;
        }

        if (new SettingsStore(_settings).LoadLastCheck() is not { } check || !Workspace.SamePath(check.Folder, _workspace.Folder))
        {
            _packages.Set(HomeStatViewModel.Unknown, "not checked yet");
            return;
        }

        var when = Ago(_clock.GetUtcNow() - check.CheckedAt);
        _packages.Set(Number(check.Vulnerable), check.NotChecked > 0 ? $"checked {when}, {check.NotChecked} without an answer" : $"checked {when}",
            check.Vulnerable > 0 ? "bad" : check.NotChecked > 0 ? "warn" : "good");
    }

    private async void OnFolderChanged(object? sender, EventArgs e)
    {
        if (_isShown)
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    internal static string Ago(TimeSpan time) => time switch
    {
        { TotalMinutes: < 2 } => "just now",
        { TotalHours: < 1 } => $"{(int)time.TotalMinutes} minutes ago",
        { TotalHours: < 2 } => "an hour ago",
        { TotalDays: < 1 } => $"{(int)time.TotalHours} hours ago",
        { TotalDays: < 2 } => "yesterday",
        _ => $"{(int)time.TotalDays} days ago",
    };

    private static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
