using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed class PullRequestSettings
{
    public string? List { get; set; }

    public string? Owner { get; set; }

    /// <summary>The column that orders the list, as <see cref="TableSort.Text"/> writes it.</summary>
    public string? Sort { get; set; }

    public MergeMethod Method { get; set; } = MergeMethod.Squash;

    /// <summary>Not "deleteBranch", which older versions saved as true without anyone having asked for it.</summary>
    public bool DeletesMergedBranch { get; set; }

    /// <summary>The commit at which every file of a pull request was read, newest last.</summary>
    public List<ReadPullRequest> Read { get; set; } = [];

    /// <summary>The branches of the last merges, to see how their builds went.</summary>
    public List<RepositoryBranch> MergedInto { get; set; } = [];
}

public sealed record ReadPullRequest(string Key, string Commit);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PullRequestSettings))]
internal sealed partial class PullRequestJsonContext : JsonSerializerContext;

/// <summary>The pull requests waiting for the user on GitHub, read and merged with the gh the user is signed in to.</summary>
public sealed partial class PullRequestsViewModel : GitHubToolViewModel, IClosingGuard, IDisposable, IShowsTarget
{
    public const string ToolId = "pull-requests";
    private const int MaxRemembered = 500;

    private static readonly (string Text, PullRequestList List)[] s_lists =
    [
        ("Dependabot updates", PullRequestList.Dependabot),
        ("Everyone's, except Dependabot's", PullRequestList.Everyone),
        ("Waiting for my review", PullRequestList.WaitingForMe),
        ("Reviewed by me", PullRequestList.ReviewedByMe),
        ("Mine", PullRequestList.Mine),
        ("Every open one in the workspace", PullRequestList.Workspace),
    ];

    // Only what doesn't change while the list is on screen: a pull request that left it for being read couldn't be picked.
    private static readonly (string Key, string Text, Func<PullRequest, bool> Has)[] s_states =
    [
        ("all", "Every state", _ => true),
        ("ready", "Ready to merge", p => PullRequestRules.WhyNotMerge(p) is null && p.Checks is PullRequestChecks.None or PullRequestChecks.Passed && p.ReviewDecision is null or "APPROVED"),
        ("review", "Needs a review", p => p is { ReviewDecision: "REVIEW_REQUIRED", IsApprovedByMe: false }),
        ("failed", "Checks failed", p => p.Checks == PullRequestChecks.Failed),
        ("running", "Checks running", p => p.Checks == PullRequestChecks.Running),
        ("blocked", "Can't be merged now", p => PullRequestRules.WhyNotMerge(p) is not null),
    ];

    public static IReadOnlyList<string> Lists { get; } = [.. s_lists.Select(l => l.Text)];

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
        : base(host)
    {
        (_git, _clock) = (git, clock ?? TimeProvider.System);
        _client = new PullRequestClient(gh);
        _merger = new PullRequestMerger(_client, wait);
        _settings = host.Settings.Load(ToolId, PullRequestJsonContext.Default.PullRequestSettings) ?? new PullRequestSettings();
        _selectedList = Lists.Contains(_settings.List) ? _settings.List! : Lists[0];
        Sort = new TableSort(OnSorted);
        Sort.Restore(_settings.Sort);
        FillStates();
        Owners = [OwnerChoice.Everyone];
        _selectedOwner = OwnerChoice.Everyone;
        MergedInto = _settings.MergedInto;
    }

    // ---------------------------------------------------------------- the list

    public ObservableCollection<PullRequestLine> Items { get; } = [];

    [ObservableProperty]
    private string _selectedList;

    [ObservableProperty]
    private IReadOnlyList<OwnerChoice> _owners;

    [ObservableProperty]
    private OwnerChoice? _selectedOwner;

    [ObservableProperty]
    private IReadOnlyList<CheckupChoice> _states = [];

    [ObservableProperty]
    private CheckupChoice? _selectedState;

    [ObservableProperty]
    private string _filterText = string.Empty;

    /// <summary>The column that orders the list. Without one, the easy updates come first, or the ones that wait the longest.</summary>
    public TableSort Sort { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle), nameof(ShowsEmpty))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>Why there is no list, or what is missing from it.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    public bool HasItems => _all.Count > 0;

    public bool ShowsEmpty => !IsBusy && !HasItems && !NeedsSetup;

    /// <summary>There are pull requests, and the filters leave all of them out.</summary>
    public bool ShowsNoMatch => HasItems && Items.Count == 0;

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

    partial void OnSelectedStateChanged(CheckupChoice? value)
    {
        if (!_isFilling && value is not null)
        {
            Show();
        }
    }

    partial void OnFilterTextChanged(string value) => Show();

    private void OnSorted()
    {
        Save(s => s.Sort = Sort.Text);
        Show();
    }

    /// <summary>The first time the tool is shown.</summary>
    public async Task StartAsync()
    {
        if (!_isStarted)
        {
            _isStarted = true;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Another tool sends the user here, to the Dependabot updates of a package.</summary>
    public async Task ShowAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Run is not null)
        {
            Host.Notifier.ShowInfo("Finish here first: the pull requests you were at are still open.");
            return;
        }

        ShowsBuilds = false;
        _isFilling = true;
        SelectedOwner = Owners[0];
        SelectedState = States[0];
        _isFilling = false;
        _settings.Owner = null;
        FilterText = target.Item ?? string.Empty;
        if (SelectedList != Lists[0])
        {
            SelectedList = Lists[0];
        }
        else if (_isStarted && !IsBusy)
        {
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public override async Task LoadAsync()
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
            var workspace = list is PullRequestList.Workspace or PullRequestList.Dependabot or PullRequestList.Everyone ? await WorkspaceRepositoriesAsync(token).ConfigureAwait(true) : [];
            var progress = new Progress<int>(n =>
            {
                if (IsBusy && !token.IsCancellationRequested)
                {
                    Summary = $"Asking GitHub... {n:N0} pull requests so far";
                }
            });
            var page = await _client.ListAsync(list, workspace, progress, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Setup = SetupFor(page.Problem);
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

    private async Task<IReadOnlyList<string>> WorkspaceRepositoriesAsync(CancellationToken cancellationToken) =>
        [.. (await GitHubWorkspace.FindAsync(Host.Workspace.Folder, _git, cancellationToken).ConfigureAwait(true)).Select(r => r.Repository).Distinct(StringComparer.OrdinalIgnoreCase)];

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
        FillStates();
        Pick(isDependabot ? PullRequestRules.IsEasy : _ => false);
        Show();
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ShowsEmpty));
    }

    /// <summary>"Serilog 4.3.0 → 4.3.1"; empty when it isn't the update of a single package.</summary>
    private static string UpdateKey(PullRequest pr) => pr.Update is { Packages: [{ To: not null } package] } ? package.ToString() : string.Empty;

    private void FillOwners()
    {
        _isFilling = true;
        Owners = OwnerChoice.Of([.. _all.Select(r => r.PullRequest.Repository)], _login);
        SelectedOwner = Owners.FirstOrDefault(o => string.Equals(o.Login, _settings.Owner, StringComparison.OrdinalIgnoreCase)) ?? Owners[0];
        _isFilling = false;
    }

    private void FillStates()
    {
        var wasFilling = _isFilling;
        _isFilling = true;
        var key = SelectedState?.Key;
        States = [.. s_states.Select(s => new CheckupChoice(s.Key, $"{s.Text} ({_all.Count(r => s.Has(r.PullRequest)):N0})"))];
        SelectedState = States.FirstOrDefault(s => s.Key == key) ?? States[0];
        _isFilling = wasFilling;
    }

    private bool IsShown(PullRequestRow row) =>
        SelectedOwner?.Has(row.PullRequest.Repository) != false && row.Matches(FilterText.Trim())
        && (SelectedState is not { } state || s_states.First(s => s.Key == state.Key).Has(row.PullRequest));

    private void Show()
    {
        // The list lets go of its selection when it is emptied: its files stay on screen if it is still there afterwards.
        var selected = Selected;
        _isFilling = true;
        Items.Clear();

        // A group goes where the first of its pull requests would.
        var lines = _groups.Select(g => (Group: (PullRequestGroup?)g, Rows: Ordered(g.Rows.Where(IsShown)))).Where(l => l.Rows.Count > 0)
            .Concat(_all.Where(r => !r.IsInGroup && IsShown(r)).Select(r => (Group: (PullRequestGroup?)null, Rows: (List<PullRequestRow>)[r])));
        foreach (var (group, shown) in Sort.Order(lines, (l, column) => PullRequestRow.SortKey(l.Rows[0], column)))
        {
            if (group is not null)
            {
                Items.Add(shown.Count == group.Rows.Count ? group : new PullRequestGroup(group.Title, shown, g => group.IsExpanded = g.IsExpanded) { IsExpanded = group.IsExpanded });
            }

            if (group is not { IsExpanded: false })
            {
                shown.ForEach(Items.Add);
            }
        }

        List<PullRequestRow> Ordered(IEnumerable<PullRequestRow> rows) => [.. Sort.Order(rows, PullRequestRow.SortKey)];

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
        OnPropertyChanged(nameof(ShowsNoMatch));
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

    /// <summary>The .NET upgrades that the app made, but none with checks that failed or didn't end.</summary>
    [RelayCommand]
    private void PickUpgrades() => Pick(p => p.UpgradesTo is not null && PullRequestRules.WhyNotMerge(p) is null && p.Checks is (PullRequestChecks.None or PullRequestChecks.Passed));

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

    /// <summary>In the order of the tree.</summary>
    [ObservableProperty]
    private IReadOnlyList<PullRequestFileRow> _files = [];

    private List<PullRequestTreeLine> _tree = [];

    /// <summary>The files by folder, without what is in a closed one.</summary>
    public ObservableCollection<PullRequestTreeLine> FileLines { get; } = [];

    /// <summary>A folder can be selected, to go through the list with the keyboard: the file on screen stays.</summary>
    [ObservableProperty]
    private PullRequestTreeLine? _selectedLine;

    partial void OnSelectedLineChanged(PullRequestTreeLine? value)
    {
        if (!_isFolding && value is PullRequestFileRow file)
        {
            SelectedFile = file;
        }
    }

    private bool _isFolding;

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
        FillFiles([], _ => false);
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
            FillFiles(found.Files, path => row.IsRead || seen.Contains(path));
            FilesText = found.Error ?? string.Empty;
            SelectedFile = Files.FirstOrDefault(f => !f.IsRead) ?? (Files.Count > 0 ? Files[0] : null);
        }
        catch (OperationCanceledException)
        {
            // Another one was selected.
        }
    }

    private void FillFiles(IReadOnlyList<PullRequestFile> files, Func<string, bool> isRead)
    {
        var lines = FileTree.Build([.. files.Select(f => f.File.Path)]);
        var rows = lines.Select(l => l.IsFolder ? null : new PullRequestFileRow(files[l.Index], l.Name, l.Depth, isRead(l.Path))).ToList();
        Files = [.. rows.OfType<PullRequestFileRow>()];
        _tree = [.. lines.Select((l, i) => rows[i] ?? (PullRequestTreeLine)new PullRequestFolderRow(l.Path, l.Name, l.Depth,
            [.. rows.Skip(i + 1).Zip(lines.Skip(i + 1)).TakeWhile(x => x.Second.Depth > l.Depth).Select(x => x.First).OfType<PullRequestFileRow>()], ShowLines))];
        ShowLines();
    }

    private void ShowLines()
    {
        // The list lets go of its selection when it is emptied.
        var selected = SelectedLine;
        _isFolding = true;
        FileLines.Clear();
        int? closed = null;
        foreach (var line in _tree)
        {
            if (line.Depth > closed)
            {
                continue;
            }

            closed = line is PullRequestFolderRow { IsExpanded: false } ? line.Depth : null;
            FileLines.Add(line);
        }

        SelectedLine = selected is not null && FileLines.Contains(selected) ? selected : null;
        _isFolding = false;
    }

    [RelayCommand]
    private void Fold() => SetFolder(false);

    [RelayCommand]
    private void Unfold() => SetFolder(true);

    private void SetFolder(bool isExpanded)
    {
        if (SelectedLine is PullRequestFolderRow folder)
        {
            folder.IsExpanded = isExpanded;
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

        SelectedLine = value;
        value.IsRead = true;
        foreach (var folder in _tree.OfType<PullRequestFolderRow>())
        {
            folder.ReadChanged();
        }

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
            Run = new PullRequestRunViewModel(rows, _merger, Host.Notifier, _settings.Method, _settings.DeletesMergedBranch, OnRunFinished);
        }
    }

    private async void OnRunFinished(PullRequestRunViewModel run)
    {
        var merged = run.MergedInto;
        Save(s =>
        {
            (s.Method, s.DeletesMergedBranch) = (run.Method, run.DeleteBranch);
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
        Host.Settings.Save(ToolId, _settings, PullRequestJsonContext.Default.PullRequestSettings);
    }

    public async Task<bool> CanCloseAsync() => Run is not { IsRunning: true }
        || await Host.Dialogs.ConfirmAsync("Stop merging?", "Pull requests are still being merged. What was merged stays merged; the others stay open.", "Stop and close").ConfigureAwait(true);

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
