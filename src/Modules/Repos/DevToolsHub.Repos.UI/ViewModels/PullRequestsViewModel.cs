using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed class PullRequestSettings
{
    public string? List { get; set; }

    public string? Owner { get; set; }

    public MergeMethod Method { get; set; } = MergeMethod.Squash;

    public bool DeleteBranch { get; set; } = true;

    /// <summary>The commit at which every file of a pull request was read, newest last.</summary>
    public List<ReadPullRequest> Read { get; set; } = [];

    /// <summary>The branches of the last merges, to see how their builds went.</summary>
    public List<RepositoryBranch> MergedInto { get; set; } = [];
}

public sealed record ReadPullRequest(string Key, string Commit);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PullRequestSettings))]
internal sealed partial class PullRequestJsonContext : JsonSerializerContext;

/// <summary>Whose repositories to show.</summary>
/// <param name="Login">Null for everyone's.</param>
public sealed record OwnerChoice(string? Login, string Text)
{
    public override string ToString() => Text;
}

/// <summary>The pull requests waiting for the user on GitHub, read and merged with the gh the user is signed in to.</summary>
public sealed partial class PullRequestsViewModel : ObservableObject, IClosingGuard, IDisposable
{
    public const string ToolId = "pull-requests";
    private const int MaxRemembered = 500;

    private static readonly (string Text, PullRequestList List)[] s_lists =
    [
        ("Dependabot updates", PullRequestList.Dependabot),
        ("Waiting for my review", PullRequestList.WaitingForMe),
        ("Reviewed by me", PullRequestList.ReviewedByMe),
        ("Mine", PullRequestList.Mine),
        ("Every open one in the workspace", PullRequestList.Workspace),
    ];

    public static IReadOnlyList<string> Lists { get; } = [.. s_lists.Select(l => l.Text)];

    private readonly IToolHost _host;
    private readonly PullRequestClient _client;
    private readonly PullRequestMerger _merger;
    private readonly IGitRunner _git;
    private readonly TimeProvider _clock;
    private readonly PullRequestSettings _settings;
    private readonly Dictionary<string, HashSet<string>> _seenFiles = [];
    private List<PullRequestRow> _all = [];
    private List<PullRequestGroup> _groups = [];
    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _reading;
    private bool _isStarted;
    private bool _isClosed;
    private bool _isFilling;
    private bool _isPicking;
    private string _login = string.Empty;
    private string _found = string.Empty;

    public PullRequestsViewModel(IToolHost host, IGitHubCli gh, IGitRunner git, TimeProvider? clock = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        (_host, _git, _clock) = (host, git, clock ?? TimeProvider.System);
        _client = new PullRequestClient(gh);
        _merger = new PullRequestMerger(_client, wait);
        _settings = host.Settings.Load(ToolId, PullRequestJsonContext.Default.PullRequestSettings) ?? new PullRequestSettings();
        _selectedList = Lists.Contains(_settings.List) ? _settings.List! : Lists[0];
        Owners = [s_everyone];
        _selectedOwner = s_everyone;
        MergedInto = _settings.MergedInto;
    }

    private static readonly OwnerChoice s_everyone = new(null, "Every owner");

    // ---------------------------------------------------------------- the list

    public ObservableCollection<PullRequestLine> Items { get; } = [];

    [ObservableProperty]
    private string _selectedList;

    [ObservableProperty]
    private IReadOnlyList<OwnerChoice> _owners;

    [ObservableProperty]
    private OwnerChoice? _selectedOwner;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle), nameof(ShowsEmpty))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Why there is no list, or what is missing from it.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NeedsSetup), nameof(ShowsEmpty), nameof(SetupText), nameof(SetupTitle), nameof(SetupCommand))]
    private GitHubProblemKind? _setup;

    /// <summary>gh has to be installed or signed in first.</summary>
    public bool NeedsSetup => Setup is not null;

    public string SetupTitle => Setup == GitHubProblemKind.NotInstalled ? "Install the GitHub CLI" : "Sign in to GitHub";

    public string SetupCommand => Setup == GitHubProblemKind.NotInstalled ? InstallCommand : "gh auth login";

    private static string InstallCommand => OperatingSystem.IsWindows() ? "winget install --id GitHub.cli" : OperatingSystem.IsMacOS() ? "brew install gh" : "sudo apt install gh";

    public string SetupText => Setup == GitHubProblemKind.NotInstalled
        ? "This tool works through gh, GitHub's own command line. It isn't on this computer, or isn't on PATH. Install it, sign in with gh auth login, and open the app again."
        : "gh is installed but not signed in. Run this in a terminal and follow its steps: the app uses that login and never sees your token.";

    public bool HasItems => _all.Count > 0;

    public bool ShowsEmpty => !IsBusy && !HasItems && !NeedsSetup;

    async partial void OnSelectedListChanged(string value)
    {
        if (value is null)
        {
            return;
        }

        Save(s => s.List = value);
        if (_isStarted)
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    partial void OnSelectedOwnerChanged(OwnerChoice? value)
    {
        if (!_isFilling && value is not null)
        {
            Save(s => s.Owner = value.Login);
            Show();
        }
    }

    partial void OnFilterTextChanged(string value) => Show();

    /// <summary>The first time the tool is shown.</summary>
    public async Task StartAsync()
    {
        if (!_isStarted)
        {
            _isStarted = true;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_isClosed || Run is { IsRunning: true })
        {
            return;
        }

        var token = Restart(ref _loading);
        var list = s_lists.First(l => l.Text == SelectedList).List;
        IsBusy = true;
        Setup = null;
        Warning = null;
        Summary = "Asking GitHub...";
        try
        {
            var workspace = list is PullRequestList.Workspace or PullRequestList.Dependabot ? await WorkspaceRepositoriesAsync(token).ConfigureAwait(true) : [];
            var progress = new Progress<int>(n =>
            {
                if (IsBusy && !token.IsCancellationRequested)
                {
                    Summary = $"Asking GitHub... {n:N0} pull requests so far";
                }
            });
            var page = await _client.ListAsync(list, workspace, progress, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Setup = page.Problem is { Kind: GitHubProblemKind.NotInstalled or GitHubProblemKind.NotSignedIn } setup ? setup.Kind : null;
            Fill(page, list);
            Warning = NeedsSetup ? null
                : page.Problem is { } problem ? "Not everything could be read: " + problem.Message
                : page.Warning is { } warning ? "GitHub left something out: " + warning
                : page.Total > page.Items.Count ? $"GitHub found {page.Total:N0} and gave {page.Items.Count:N0}. Merge these and refresh to get the others."
                : list == PullRequestList.Workspace && workspace.Count == 0 ? "No repository of the workspace folder has its origin on GitHub. Pick the folder in the side bar."
                : null;
        }
        catch (OperationCanceledException)
        {
            // Another list took its place, or the tool was closed.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private async Task<IReadOnlyList<string>> WorkspaceRepositoriesAsync(CancellationToken cancellationToken)
    {
        if (_host.Workspace.Folder is not { } folder || !Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            var paths = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(true);
            var remotes = new List<string?>();
            foreach (var chunk in paths.Chunk(8))
            {
                remotes.AddRange(await Task.WhenAll(chunk.Select(async path =>
                    await _git.RunAsync(path, ["remote", "get-url", "origin"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false) is { Success: true } r ? r.Output : null)).ConfigureAwait(true));
            }

            return [.. remotes.Select(PullRequestReader.RepositoryOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Fill(PullRequestPage page, PullRequestList list)
    {
        _login = page.Login;
        var read = _settings.Read.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.Last().Commit);
        var isDependabot = list == PullRequestList.Dependabot;

        // Several packages in one pull request, as Dependabot groups them, are of that repository alone. A single package is
        // often the same update in many of them.
        var repeated = isDependabot ? page.Items.Select(UpdateKey).Where(k => k.Length > 0).GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        _all = [.. (isDependabot ? page.Items.OrderBy(p => p.Update is null).ThenBy(p => p.Update is { Majors: > 0 }).ThenBy(p => p.Repository, StringComparer.OrdinalIgnoreCase)
            : page.Items.OrderBy(p => p.CreatedAt)).Select(p =>
        {
            var before = read.GetValueOrDefault(p.Key);
            return new PullRequestRow(p, GitReposViewModel.Ago(p.CreatedAt, _clock), before == p.HeadCommit, before is not null && before != p.HeadCommit, OnPicked)
            {
                IsInGroup = repeated.Contains(UpdateKey(p)),
                IsByRepository = isDependabot && p.Update is not null,
            };
        })];
        _groups = [.. _all.Where(r => r.IsInGroup).GroupBy(r => UpdateKey(r.PullRequest), StringComparer.OrdinalIgnoreCase)
            .Select(g => new PullRequestGroup(g.Key, [.. g.OrderBy(r => r.PullRequest.Repository, StringComparer.OrdinalIgnoreCase)], _ => Show()))
            .OrderBy(g => g.IsMajor).ThenByDescending(g => g.Rows.Count).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)];
        FillOwners();
        Pick(isDependabot ? PullRequestRules.IsEasy : _ => false);
        Show();
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ShowsEmpty));
    }

    /// <summary>"Serilog 4.3.0 → 4.3.1"; empty when it isn't the update of a single package.</summary>
    private static string UpdateKey(PullRequest pr) => pr.Update is { Packages: [{ To: not null } package] } ? package.ToString() : string.Empty;

    private void FillOwners()
    {
        var counts = _all.GroupBy(r => OwnerOf(r.PullRequest), StringComparer.OrdinalIgnoreCase).OrderByDescending(g => IsMe(g.Key)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        _isFilling = true;
        Owners = [s_everyone with { Text = _all.Count > 0 ? $"Every owner ({_all.Count})" : "Every owner" }, .. counts.Select(g => new OwnerChoice(g.Key, $"{g.Key}{(IsMe(g.Key) ? ", yours" : string.Empty)} ({g.Count()})"))];
        SelectedOwner = Owners.FirstOrDefault(o => string.Equals(o.Login, _settings.Owner, StringComparison.OrdinalIgnoreCase)) ?? Owners[0];
        _isFilling = false;
    }

    private bool IsMe(string owner) => string.Equals(owner, _login, StringComparison.OrdinalIgnoreCase);

    private static string OwnerOf(PullRequest pr) => pr.Repository.Split('/')[0];

    private bool IsShown(PullRequestRow row) =>
        (SelectedOwner?.Login is not { } owner || string.Equals(OwnerOf(row.PullRequest), owner, StringComparison.OrdinalIgnoreCase)) && row.Matches(FilterText.Trim());

    private void Show()
    {
        // The list lets go of its selection when it is emptied: its files stay on screen if it is still there afterwards.
        var selected = Selected;
        _isFilling = true;
        Items.Clear();
        foreach (var group in _groups)
        {
            var shown = group.Rows.Where(IsShown).ToList();
            if (shown.Count == 0)
            {
                continue;
            }

            var line = shown.Count == group.Rows.Count ? group : new PullRequestGroup(group.Title, shown, g => group.IsExpanded = g.IsExpanded) { IsExpanded = group.IsExpanded };
            Items.Add(line);
            if (group.IsExpanded)
            {
                shown.ForEach(Items.Add);
            }
        }

        foreach (var row in _all.Where(r => !r.IsInGroup && IsShown(r)))
        {
            Items.Add(row);
        }

        Selected = selected is not null && Items.Contains(selected) ? selected : null;
        _isFilling = false;
        if (Selected is null && selected is not null)
        {
            _ = ShowFilesAsync(null);
        }

        Summarise();
    }

    private void Summarise()
    {
        var shown = _all.Where(IsShown).ToList();
        var repositories = shown.Select(r => r.PullRequest.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _found = NeedsSetup ? "gh isn't ready."
            : shown.Count == 0 ? "No pull request here."
            : $"{SolutionRowViewModel.Plural(shown.Count, "pull request")} in {SolutionRowViewModel.Plural(repositories, "repository", "repositories")} · {Picked.Count} picked";
        Summary = _found + (_login.Length > 0 ? $" · signed in as {_login}" : string.Empty);
        OnPropertyChanged(nameof(HasPicked));
        OnPropertyChanged(nameof(IsAllPicked));
        OnPropertyChanged(nameof(ReviewText));
    }

    // ---------------------------------------------------------------- picking

    /// <summary>Only what is on the list: what a filter hides is never merged.</summary>
    internal IReadOnlyList<PullRequestRow> Picked => [.. _all.Where(r => r.IsPicked && r.CanPick && IsShown(r))];

    public bool HasPicked => Picked.Count > 0;

    public string ReviewText => Picked.Count is > 0 and var n ? $"Approve or merge {n}..." : "Approve or merge...";

    private void OnPicked()
    {
        if (_isPicking)
        {
            return;
        }

        foreach (var group in _groups.Concat(Items.OfType<PullRequestGroup>()))
        {
            group.PicksChanged();
        }

        Summarise();
    }

    private void Pick(Func<PullRequest, bool> which)
    {
        _isPicking = true;
        foreach (var row in _all)
        {
            row.IsPicked = row.CanPick && IsShown(row) && which(row.PullRequest);
        }

        _isPicking = false;
        OnPicked();
    }

    /// <summary>The box over the list: everything on it that can be merged, whatever its size. Null when only some are picked.</summary>
    public bool? IsAllPicked
    {
        get => Picked.Count is var n && n == 0 ? false : n >= _all.Count(r => r.CanPick && !r.HasProblem && IsShown(r)) ? true : null;
        set => Pick(value == true ? p => PullRequestRules.WhyNotMerge(p) is null : _ => false);
    }

    [RelayCommand]
    private void PickEasy() => Pick(PullRequestRules.IsEasy);

    /// <summary>The major ones too, but none with checks that failed or didn't end.</summary>
    [RelayCommand]
    private void PickSound() => Pick(p => PullRequestRules.WhyNotMerge(p) is null && p.Checks is (PullRequestChecks.None or PullRequestChecks.Passed));

    [RelayCommand]
    private void PickAll() => Pick(p => PullRequestRules.WhyNotMerge(p) is null);

    [RelayCommand]
    private void PickNone() => Pick(_ => false);

    // ---------------------------------------------------------------- the selected one

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedPullRequest), nameof(SelectedInfo))]
    private PullRequestLine? _selected;

    public PullRequestRow? SelectedPullRequest => Selected as PullRequestRow;

    public bool HasSelection => SelectedPullRequest is not null;

    public string SelectedInfo => SelectedPullRequest is { PullRequest: var p } row
        ? string.Join(" · ", new[] { $"{p.Repository} #{p.Number}", $"{p.HeadBranch} into {p.BaseBranch}", SolutionRowViewModel.Plural(p.Commits, "commit"), row.Problem }.OfType<string>()) : string.Empty;

    [ObservableProperty]
    private IReadOnlyList<PullRequestFileRow> _files = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFile))]
    private PullRequestFileRow? _selectedFile;

    public bool HasFile => SelectedFile is not null;

    [ObservableProperty]
    private string _filesText = string.Empty;

    private bool _isComplete;

    async partial void OnSelectedChanged(PullRequestLine? value)
    {
        if (!_isFilling)
        {
            await ShowFilesAsync(value as PullRequestRow).ConfigureAwait(true);
        }
    }

    private async Task ShowFilesAsync(PullRequestRow? row)
    {
        var token = _isClosed ? CancellationToken.None : Restart(ref _reading);
        SelectedFile = null;
        Files = [];
        FilesText = string.Empty;
        if (row is null || _isClosed)
        {
            return;
        }

        FilesText = "Reading the files...";
        try
        {
            var found = await _client.FilesAsync(row.PullRequest, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            _isComplete = found.Error is null;
            var seen = SeenFiles(row.PullRequest);
            Files = [.. found.Files.Select(f => new PullRequestFileRow(f, row.IsRead || seen.Contains(f.File.Path)))];
            FilesText = found.Error ?? string.Empty;
            SelectedFile = Files.FirstOrDefault(f => !f.IsRead) ?? (Files.Count > 0 ? Files[0] : null);
        }
        catch (OperationCanceledException)
        {
            // Another one was selected.
        }
    }

    private HashSet<string> SeenFiles(PullRequest pr)
    {
        var key = pr.Key + "@" + pr.HeadCommit;
        if (!_seenFiles.TryGetValue(key, out var seen))
        {
            _seenFiles[key] = seen = new HashSet<string>(StringComparer.Ordinal);
        }

        return seen;
    }

    partial void OnSelectedFileChanged(PullRequestFileRow? value)
    {
        if (value is null || SelectedPullRequest is not { } row)
        {
            return;
        }

        value.IsRead = true;
        SeenFiles(row.PullRequest).Add(value.File.File.Path);
        if (!_isComplete)
        {
            return;
        }

        FilesText = $"{Files.Count(f => f.IsRead)} of {SolutionRowViewModel.Plural(Files.Count, "file")} read";
        if (!row.IsRead && Files.All(f => f.IsRead))
        {
            row.IsRead = true;
            Save(s =>
            {
                s.Read.RemoveAll(r => r.Key == row.PullRequest.Key);
                s.Read.Add(new ReadPullRequest(row.PullRequest.Key, row.PullRequest.HeadCommit));
                s.Read.RemoveRange(0, Math.Max(0, s.Read.Count - MaxRemembered));
            });
        }
    }

    [RelayCommand]
    private Task OpenOnGitHubAsync() => OpenAsync(SelectedPullRequest?.PullRequest.Url);

    /// <summary>The pipeline behind the ✓ or the ✗.</summary>
    [RelayCommand]
    private Task OpenChecksAsync(PullRequestRow? row) => OpenAsync(row?.PullRequest.ChecksUrl);

    [RelayCommand]
    private Task OpenBuildAsync(BuildRow? row) => OpenAsync(row?.Build.Url);

    private async Task OpenAsync(string? url)
    {
        // The address of a check comes from whoever reported it: only web pages open.
        if (url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true && !await _host.Dialogs.OpenInSystemAsync(url).ConfigureAwait(true))
        {
            _host.Notifier.ShowError($"Couldn't open {url}");
        }
    }

    [RelayCommand]
    private Task OpenSetupAsync() => OpenAsync("https://cli.github.com");

    [RelayCommand]
    private async Task CopySetupAsync()
    {
        await _host.Clipboard.SetTextAsync(SetupCommand).ConfigureAwait(true);
        _host.Notifier.ShowInfo($"Copied {SetupCommand}");
    }

    // ---------------------------------------------------------------- approve and merge

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsList))]
    private PullRequestRunViewModel? _run;

    public bool ShowsList => Run is null && !ShowsBuilds;

    /// <summary>The question about the picked ones. Nothing is sent before it is answered.</summary>
    [RelayCommand]
    private void ReviewPicked() => Ask(Picked);

    [RelayCommand]
    private void ReviewSelected()
    {
        if (SelectedPullRequest is { } row)
        {
            Ask([row]);
        }
    }

    private void Ask(IReadOnlyList<PullRequestRow> rows)
    {
        if (rows.Count > 0 && !IsBusy && Run is null)
        {
            Run = new PullRequestRunViewModel(rows, _merger, _host.Notifier, _settings.Method, _settings.DeleteBranch, OnRunFinished);
        }
    }

    private async void OnRunFinished(PullRequestRunViewModel run)
    {
        var merged = run.MergedInto;
        Save(s =>
        {
            (s.Method, s.DeleteBranch) = (run.Method, run.DeleteBranch);
            if (merged.Count > 0)
            {
                s.MergedInto = [.. merged];
            }
        });
        if (merged.Count > 0)
        {
            MergedInto = merged;
            await ReadBuildsAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Back to the list, read again when something changed.</summary>
    [RelayCommand]
    private async Task CloseRunAsync()
    {
        if (ShowsBuilds)
        {
            ShowsBuilds = false;
            return;
        }

        if (Run is not { IsRunning: false } run)
        {
            return;
        }

        var changed = run.ChangedSomething;
        Run = null;
        run.Dispose();
        if (changed)
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    // ---------------------------------------------------------------- the builds after the merge

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasMerged))]
    private IReadOnlyList<RepositoryBranch> _mergedInto;

    public bool HasMerged => MergedInto.Count > 0;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsList))]
    private bool _showsBuilds;

    [ObservableProperty]
    private IReadOnlyList<BuildRow> _builds = [];

    [ObservableProperty]
    private string _buildsText = string.Empty;

    [ObservableProperty]
    private bool _isReadingBuilds;

    [RelayCommand]
    private async Task ShowBuildsAsync()
    {
        if (Run is null)
        {
            ShowsBuilds = true;
            await ReadBuildsAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ReadBuildsAsync()
    {
        if (IsReadingBuilds || _isClosed)
        {
            return;
        }

        IsReadingBuilds = true;
        try
        {
            var (builds, problem) = await _client.BuildsAsync(MergedInto).ConfigureAwait(true);
            Builds = [.. builds.OrderBy(b => b.State switch { BuildState.Failed => 0, BuildState.Running => 1, BuildState.NotReported => 2, _ => 3 })
                .ThenBy(b => b.Branch.Repository, StringComparer.OrdinalIgnoreCase).Select(b => new BuildRow(b))];
            BuildsText = problem is not null ? problem.Message : string.Join(" · ", new[]
            {
                Count(BuildState.Failed, "failed"), Count(BuildState.Running, "still running"), Count(BuildState.Passed, "passed"), Count(BuildState.NotReported, "that GitHub knows nothing about"),
            }.OfType<string>());
            string? Count(BuildState state, string text) => builds.Count(b => b.State == state) is > 0 and var n ? $"{n} {text}" : null;
        }
        finally
        {
            IsReadingBuilds = false;
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => Run is { IsFinished: true } || ShowsBuilds ? ReadBuildsAsync() : Run is null ? LoadAsync() : Task.CompletedTask;

    // ----------------------------------------------------------------

    private void Save(Action<PullRequestSettings> change)
    {
        change(_settings);
        _host.Settings.Save(ToolId, _settings, PullRequestJsonContext.Default.PullRequestSettings);
    }

    public async Task<bool> CanCloseAsync() => Run is not { IsRunning: true }
        || await _host.Dialogs.ConfirmAsync("Stop merging?", "Pull requests are still being merged. What was merged stays merged; the others stay open.", "Stop and close").ConfigureAwait(true);

    private static CancellationToken Restart(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        source = new CancellationTokenSource();
        return source.Token;
    }

    public void Dispose()
    {
        _isClosed = true;
        foreach (var source in new[] { _loading, _reading })
        {
            source?.Cancel();
            source?.Dispose();
        }

        (_loading, _reading) = (null, null);
        Run?.Dispose();
    }
}
