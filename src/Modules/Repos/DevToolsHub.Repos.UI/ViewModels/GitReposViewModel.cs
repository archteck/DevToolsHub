using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>One repository: where its branch stands and what isn't committed.</summary>
public sealed partial class RepoRowViewModel(string path, string name) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = name;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Branch), nameof(UpstreamText), nameof(ChangesText), nameof(HasChanges),
        nameof(IsBehind), nameof(IsAhead), nameof(AheadBehindText), nameof(CanPull), nameof(PullTip))]
    private GitStatus? _status;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _lastCommitText = string.Empty;

    [ObservableProperty]
    private string _lastSubject = string.Empty;

    /// <summary>What the last fetch or pull said about this repository.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNote))]
    private string? _note;

    [ObservableProperty]
    private bool _isWorking;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(BranchCountText), nameof(HasBranchCount))]
    private IReadOnlyList<string> _branchRefs = [];

    public bool HasBranchCount => BranchRefs.Count > 0;

    public string BranchCountText
    {
        get
        {
            var local = BranchRefs.Count(b => b.StartsWith("refs/heads/", StringComparison.Ordinal));
            return $"{local} local · {BranchRefs.Count - local} remote";
        }
    }

    public bool HasError => Error is not null;

    public bool HasNote => !string.IsNullOrEmpty(Note);

    public string Branch => Status?.Branch ?? string.Empty;

    public string UpstreamText => Status switch
    {
        null => string.Empty,
        { Detached: true } => "detached HEAD",
        { Upstream: null } => "no upstream",
        { } s => s.Upstream!,
    };

    public bool HasChanges => Status is { IsClean: false };

    public string ChangesText
    {
        get
        {
            if (Status is not { } s)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (s.Conflicts > 0)
            {
                parts.Add($"{s.Conflicts} conflict{(s.Conflicts == 1 ? string.Empty : "s")}");
            }

            if (s.Staged > 0)
            {
                parts.Add($"{s.Staged} staged");
            }

            if (s.Changed > 0)
            {
                parts.Add($"{s.Changed} changed");
            }

            if (s.Untracked > 0)
            {
                parts.Add($"{s.Untracked} new");
            }

            return parts.Count == 0 ? "clean" : string.Join(" · ", parts);
        }
    }

    public bool IsBehind => Status is { Behind: > 0 };

    public bool IsAhead => Status is { Ahead: > 0 };

    public string AheadBehindText => Status switch
    {
        null or { Upstream: null } => string.Empty,
        { Ahead: 0, Behind: 0 } => "up to date",
        { } s => string.Join("  ", new[] { s.Behind > 0 ? $"↓{s.Behind}" : null, s.Ahead > 0 ? $"↑{s.Ahead}" : null }.OfType<string>()),
    };

    public bool CanPull => Status is { } s && GitRepositories.WhyNotPull(s) is null;

    public string PullTip => Status is { } s ? GitRepositories.WhyNotPull(s) ?? "git pull --ff-only" : string.Empty;

    /// <summary>For the filter box: name, path and any of its branches, not only the current one.</summary>
    public bool Matches(string text) =>
        text.Length == 0
        || Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Branch.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Path.Contains(text, StringComparison.OrdinalIgnoreCase)
        || BranchRefs.Any(b => GitBranchParser.ShortName(b).Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Every git repository under the workspace, with fetch and a careful "pull all".</summary>
public sealed partial class GitReposViewModel(IToolHost host, GitRepositories git, TimeProvider? clock = null) : WorkspaceToolViewModel(host)
{
    public static IReadOnlyList<string> Filters { get; } = ["All", "With changes", "Behind", "Ahead", "Not on main/master", "Problems"];

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private List<RepoRowViewModel> _all = [];

    public ObservableCollection<RepoRowViewModel> Repositories { get; } = [];

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _selectedFilter = Filters[0];

    public bool HasRepositories => _all.Count > 0;

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        CloseHistory();
        Summary = $"Looking for repositories under {folder}...";
        var paths = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken)).ConfigureAwait(true);
        _all = [.. paths.Select(p => new RepoRowViewModel(p, FolderWalker.Relative(folder, p)))];
        ApplyFilter();
        OnPropertyChanged(nameof(HasRepositories));
        if (_all.Count == 0)
        {
            Summary = $"No git repository under {folder}.";
            return;
        }

        await ForEachAsync(_all, async row =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            await RefreshRowAsync(row).ConfigureAwait(true);
        }).ConfigureAwait(true);
        Summarise();
    }

    /// <summary><c>git fetch --all --prune</c> in every repository, then their status again.</summary>
    [RelayCommand]
    private async Task FetchAllAsync()
    {
        if (IsBusy || _all.Count == 0)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var failed = 0;
            var done = 0;
            await ForEachAsync(_all, async row =>
            {
                var result = await git.FetchAsync(row.Path).ConfigureAwait(true);
                row.Note = result is { Success: true } ? null : "Fetch failed: " + (result?.FirstLine ?? "git isn't installed.");
                if (result is not { Success: true })
                {
                    Interlocked.Increment(ref failed);
                }
                await RefreshRowAsync(row).ConfigureAwait(true);
                Summary = $"Fetching... {Interlocked.Increment(ref done)} of {_all.Count}";
            }).ConfigureAwait(true);
            Summarise();
            if (failed > 0)
            {
                Host.Notifier.ShowError($"Fetched {_all.Count - failed} of {_all.Count} repositories; {failed} failed (see the rows).");
            }
            else
            {
                Host.Notifier.ShowInfo($"Fetched {_all.Count} repositories.");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Pulls (fast-forward only) every repository that is behind and has nothing of its own in the way.</summary>
    [RelayCommand]
    private async Task PullAllAsync()
    {
        if (IsBusy || _all.Count == 0)
        {
            return;
        }

        var candidates = _all.Where(r => r.CanPull).ToList();
        if (candidates.Count == 0)
        {
            Host.Notifier.ShowInfo("Nothing to pull: no repository is behind with a clean work tree. Fetch first to see what's new.");
            return;
        }

        IsBusy = true;
        try
        {
            var pulled = 0;
            await ForEachAsync(candidates, async row =>
            {
                var outcome = await git.PullAsync(row.Path, row.Status!).ConfigureAwait(true);
                row.Note = outcome.Message;
                if (outcome.Pulled)
                {
                    Interlocked.Increment(ref pulled);
                }
                await RefreshRowAsync(row).ConfigureAwait(true);
            }).ConfigureAwait(true);
            Summarise();
            var skipped = _all.Count(r => r.IsBehind);
            Host.Notifier.ShowInfo($"Pulled {pulled} of {candidates.Count} repositories." + (skipped > 0 ? $" {skipped} still behind: see why on their rows." : string.Empty));
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PullAsync(RepoRowViewModel? row)
    {
        if (row?.Status is not { } status || IsBusy)
        {
            return;
        }

        row.IsWorking = true;
        try
        {
            var outcome = await git.PullAsync(row.Path, status).ConfigureAwait(true);
            row.Note = outcome.Message;
            await RefreshRowAsync(row).ConfigureAwait(true);
            Summarise();
        }
        finally
        {
            row.IsWorking = false;
        }
    }

    [RelayCommand]
    private async Task RefreshRepositoryAsync(RepoRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        row.IsWorking = true;
        try
        {
            await RefreshRowAsync(row).ConfigureAwait(true);
            Summarise();
        }
        finally
        {
            row.IsWorking = false;
        }
    }

    private async Task RefreshRowAsync(RepoRowViewModel row)
    {
        var state = await git.StatusAsync(row.Path).ConfigureAwait(true);
        row.Status = state.Status;
        row.Error = state.Error;
        row.BranchRefs = state.BranchRefs;
        row.LastSubject = state.LastSubject ?? string.Empty;
        row.LastCommitText = state.LastCommit is { } when ? Ago(when) : string.Empty;
        if (row == SelectedRepository)
        {
            await LoadBranchesAsync(row).ConfigureAwait(true);
        }
    }

    private string Ago(DateTimeOffset when) => Ago(when, _clock);

    internal static string Ago(DateTimeOffset when, TimeProvider clock)
    {
        var age = clock.GetUtcNow() - when;
        return age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours} h ago"
            : age.TotalDays < 2 ? "1 day ago"
            : age.TotalDays < 60 ? $"{(int)age.TotalDays} days ago"
            : when.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }

    private void Summarise()
    {
        var changes = _all.Count(r => r.HasChanges);
        var behind = _all.Count(r => r.IsBehind);
        var ahead = _all.Count(r => r.IsAhead);
        var errors = _all.Count(r => r.HasError);
        Summary = $"{_all.Count} repositories · {changes} with changes · {behind} behind · {ahead} ahead"
                  + (errors > 0 ? $" · {errors} couldn't be read" : string.Empty)
                  + ". Ahead/behind is as of the last fetch.";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var text = FilterText.Trim();
        var shown = _all.Where(r => r.Matches(text)).Where(r => SelectedFilter switch
        {
            "With changes" => r.HasChanges,
            "Behind" => r.IsBehind,
            "Ahead" => r.IsAhead,
            "Not on main/master" => r.Status is { } s && s.Branch is not ("main" or "master"),
            "Problems" => r.HasError || r.HasNote,
            _ => true,
        }).ToList();
        if (shown.SequenceEqual(Repositories))
        {
            return;
        }

        // Clearing the list takes the selection with it: put it back, or show the first repository's branches.
        var selected = SelectedRepository;
        _isFiltering = true;
        try
        {
            Repositories.Clear();
            foreach (var row in shown)
            {
                Repositories.Add(row);
            }
        }
        finally
        {
            _isFiltering = false;
        }

        SelectedRepository = shown.FirstOrDefault(r => r == selected)
            ?? shown.FirstOrDefault(r => r.Path == selected?.Path)
            ?? shown.FirstOrDefault();
        if (SelectedRepository is null)
        {
            // The view may have cleared the selection above, so there was no change to react to.
            ClearBranches();
        }
    }

    // A few at a time: git is quick locally, and the network calls shouldn't all go at once.
    private static async Task ForEachAsync(IReadOnlyList<RepoRowViewModel> rows, Func<RepoRowViewModel, Task> action)
    {
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(rows.Select(async row =>
        {
            await gate.WaitAsync().ConfigureAwait(true);
            try
            {
                await action(row).ConfigureAwait(true);
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(true);
    }
}
