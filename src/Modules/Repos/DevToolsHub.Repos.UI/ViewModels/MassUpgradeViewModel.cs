using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DotnetStream = DevToolsHub.DotnetEnv.Core.Services.IDotnetCli;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed class MassUpgradeSettings
{
    public string? Owner { get; set; }

    public string? Target { get; set; }

    public string? Prefix { get; set; }

    /// <summary>Where the repositories are cloned.</summary>
    public string? WorkFolder { get; set; }

    /// <summary>The column that orders the repositories.</summary>
    public string? Sort { get; set; }

    /// <summary>The folder of the upgrade that was open.</summary>
    public string? RunFolder { get; set; }

    /// <summary>Branch names the user picked, or took out of the ones that come picked.</summary>
    public List<string> Picked { get; set; } = [];

    public List<string> Unpicked { get; set; } = [];

    public bool KeepOlderFrameworks { get; set; } = true;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MassUpgradeSettings))]
internal sealed partial class MassUpgradeSettingsJsonContext : JsonSerializerContext;

/// <summary>An upgrade in the work folder that didn't get to the end.</summary>
public sealed record UnfinishedUpgrade(MassUpgrade Upgrade)
{
    public string Text => $"Go on with {Path.GetFileName(Upgrade.Root)} ({Upgrade.Jobs.Count(j => j.IsOver)} of {Upgrade.Jobs.Count} done)";
}

/// <summary>The question before anything is cloned.</summary>
public sealed partial class MassUpgradeQuestion(string title, string warnings, bool keepsOlder) : ObservableObject
{
    public string Title { get; } = title;

    public string Warnings { get; } = warnings;

    public bool HasWarnings => Warnings.Length > 0;

    [ObservableProperty]
    private bool _stopsAfterFirst = true;

    [ObservableProperty]
    private bool _goesOnAfterErrors;

    [ObservableProperty]
    private bool _keepsOlder = keepsOlder;
}

/// <summary>
/// Moves the repositories of an organization to a newer .NET: finds the branches that are behind without cloning them, and
/// then, one by one, upgrades, builds, tests and opens the pull request into the branch it came from.
/// </summary>
public sealed partial class MassUpgradeViewModel : GitHubToolViewModel, IClosingGuard, IDisposable
{
    public const string ToolId = "mass-upgrade";

    private const int MostBranchNames = 40;

    /// <summary>In the order to do them: what fails shows before production.</summary>
    private static readonly string[] s_environments = [.. PullRequestRules.Environments];

    private readonly IGitHubCli _gh;
    private readonly IGitRunner _git;
    private readonly DotnetStream _dotnet;
    private readonly IPackageSource _packages;
    private readonly TimeProvider _clock;
    private readonly Func<string, string>? _remoteOf;
    private readonly Func<TimeSpan, CancellationToken, Task>? _wait;
    private readonly MassUpgradeClient _client;
    private readonly MassUpgradeSettings _settings;
    private readonly HashSet<string> _unpicked = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, RemoteFrameworks> _frameworks = [];
    private IReadOnlyList<RemoteRepository> _repositories = [];
    private CancellationTokenSource? _loading;
    private CancellationTokenSource? _reading;
    private string _login = string.Empty;
    private bool _isStarted;
    private bool _isFilling;
    private bool _isClosed;

    public MassUpgradeViewModel(IToolHost host, IGitHubCli gh, IGitRunner git, DotnetStream dotnet, IPackageSource packages, TimeProvider? clock = null,
        Func<string, string>? remoteOf = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
        : base(host)
    {
        (_gh, _git, _dotnet, _packages, _clock, _remoteOf, _wait) = (gh, git, dotnet, packages, clock ?? TimeProvider.System, remoteOf, wait);
        _client = new MassUpgradeClient(gh);
        _settings = host.Settings.Load(ToolId, MassUpgradeSettingsJsonContext.Default.MassUpgradeSettings) ?? new MassUpgradeSettings();
        _prefix = _settings.Prefix ?? string.Empty;
        _workFolder = _settings.WorkFolder;
        Sort = new TableSort(() =>
        {
            Save(s => s.Sort = Sort!.Text);
            Filter();
        });
        Sort.Restore(_settings.Sort);
        _targets = Offer([]);
        _target = _targets[0];
    }

    // ---------------------------------------------------------------- what to upgrade

    [ObservableProperty]
    private IReadOnlyList<UpgradeTargetChoice> _targets;

    [ObservableProperty]
    private UpgradeTargetChoice? _target;

    [ObservableProperty]
    private IReadOnlyList<string> _owners = [];

    [ObservableProperty]
    private string? _selectedOwner;

    [ObservableProperty]
    private string _prefix;

    [ObservableProperty]
    private string? _workFolder;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    /// <summary>The repositories of the owner were read.</summary>
    [ObservableProperty]
    private bool _hasRepositories;

    [ObservableProperty]
    private IReadOnlyList<BranchChoiceViewModel> _branches = [];

    [ObservableProperty]
    private IReadOnlyList<CheckupChoice> _choices = [];

    [ObservableProperty]
    private CheckupChoice? _selectedChoice;

    /// <summary>The column that orders the repositories.</summary>
    public TableSort Sort { get; }

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<MassRepositoryRow> _rows = [];

    private List<MassRepositoryRow> _allRows = [];

    [ObservableProperty]
    private string _emptyText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<UnfinishedUpgrade> _unfinished = [];

    /// <summary>What still has to be filled in before it can start.</summary>
    public string StartHint
    {
        get
        {
            var count = PickedBranches().Count;
            return !HasRepositories ? string.Empty
                : MassUpgrade.WhyNotPrefix(Prefix) is { } reason ? $"Prefix: {reason}"
                : Target?.Sdk is null ? $"Install the .NET {Target?.Major} SDK first: without it nothing can be built."
                : string.IsNullOrWhiteSpace(WorkFolder) ? "Choose the folder where the repositories are cloned."
                : count == 0 ? (IsBusy ? "Reading..." : "Pick at least one repository that is behind.")
                : $"New branches: {string.Join(", ", PickedBranches().Select(b => MassUpgrade.NewBranchName(Prefix, b.Branch)).Distinct().Take(3))}{(PickedBranches().Select(b => b.Branch).Distinct().Count() > 3 ? "..." : string.Empty)}";
        }
    }

    public bool CanStart => HasRepositories && !IsBusy && MassUpgrade.WhyNotPrefix(Prefix) is null && Target?.Sdk is not null && !string.IsNullOrWhiteSpace(WorkFolder) && PickedBranches().Count > 0;

    public string StartText => PickedBranches().Count is > 0 and var count ? $"Upgrade {SolutionRowViewModel.Plural(count, "branch", "branches")}..." : "Upgrade...";

    /// <summary>Every repository of the filtered list that can be: true, none: false, some: null.</summary>
    public bool? IsAllPicked
    {
        get
        {
            var picked = Rows.Count(r => r.IsPicked);
            return picked == 0 ? false : picked == Rows.Count(r => r.CanPick) ? true : null;
        }

        set
        {
            _isFilling = true;
            foreach (var row in Rows.Where(r => r.CanPick))
            {
                row.IsPicked = value == true;
            }

            _isFilling = false;
            RefreshStart();
        }
    }

    partial void OnTargetChanged(UpgradeTargetChoice? value)
    {
        if (!_isFilling && value is not null)
        {
            Save(s => s.Target = value.Framework);
            Show();
        }
    }

    partial void OnSelectedOwnerChanged(string? value)
    {
        if (!_isFilling && value is not null)
        {
            Save(s => s.Owner = value);
            Forget();
        }
    }

    partial void OnPrefixChanged(string value)
    {
        Save(s => s.Prefix = value);
        Show();
    }

    partial void OnWorkFolderChanged(string? value)
    {
        Save(s => s.WorkFolder = value);
        FindUnfinished();
        RefreshStart();
    }

    partial void OnIsBusyChanged(bool value) => RefreshStart();

    partial void OnSelectedChoiceChanged(CheckupChoice? value) => Filter();

    partial void OnFilterTextChanged(string value) => Filter();

    // ---------------------------------------------------------------- reading GitHub

    /// <summary>The first time the tool is shown.</summary>
    public async Task StartAsync()
    {
        if (_isStarted)
        {
            return;
        }

        _isStarted = true;
        if (MassUpgrade.Load(_settings.RunFolder) is { } upgrade)
        {
            Open(upgrade);
        }

        await LoadAsync().ConfigureAwait(true);
    }

    /// <summary>The SDKs here and the organizations of the user. The repositories only when asked: it takes hundreds of questions.</summary>
    public override async Task LoadAsync()
    {
        if (_isClosed)
        {
            return;
        }

        var token = Restart(ref _loading);
        IsBusy = true;
        Setup = null;
        Summary = "Asking GitHub...";
        FindUnfinished();
        try
        {
            var sdks = _dotnet.RunAsync(Path.GetTempPath(), ["--list-sdks"], token);
            var (login, owners, problem) = await _client.OwnersAsync(token).ConfigureAwait(true);
            var installed = CentralPackages.ParseSdkList(await sdks.ConfigureAwait(true) is { Succeeded: true } list ? list.Output : null);
            token.ThrowIfCancellationRequested();
            _isFilling = true;
            Targets = Offer(installed);
            Target = Targets.FirstOrDefault(t => t.Framework == _settings.Target) ?? Targets.FirstOrDefault(t => t.Sdk is not null) ?? Targets[0];
            _isFilling = false;
            Setup = SetupFor(problem);
            if (problem is not null)
            {
                Summary = NeedsSetup ? "gh isn't ready." : problem.Message;
                return;
            }

            _login = login;
            _isFilling = true;
            Owners = owners;
            SelectedOwner = owners.FirstOrDefault(o => o.Equals(_settings.Owner, StringComparison.OrdinalIgnoreCase)) ?? owners.FirstOrDefault(o => !o.Equals(login, StringComparison.OrdinalIgnoreCase)) ?? login;
            _isFilling = false;
            Summary = $"Signed in as {login}";
        }
        catch (OperationCanceledException)
        {
            // Asked again, or closed.
        }
        finally
        {
            _isFilling = false;
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>The fixed list the other tools offer, and any newer .NET whose SDK is installed.</summary>
    private IReadOnlyList<UpgradeTargetChoice> Offer(IReadOnlyList<string> installed)
    {
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().Date);
        return [.. CentralPackages.FrameworkSuggestions.Concat(installed.Where(v => !v.Contains('-', StringComparison.Ordinal)).Select(v => $"net{v.Split('.')[0]}.0"))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(f => (Framework: f, CentralPackages.FrameworkVersion(f)!.Major)).Where(f => f.Major >= 8).OrderByDescending(f => f.Major)
            .Select(f => new UpgradeTargetChoice(f.Framework, f.Major, installed.FirstOrDefault(v => v.StartsWith($"{f.Major}.", StringComparison.Ordinal) && !v.Contains('-', StringComparison.Ordinal)),
                DotnetSupport.Describe(f.Framework, today).StateText + "."))];
    }

    private void Forget()
    {
        _reading?.Cancel();
        (_repositories, _frameworks) = ([], []);
        _unpicked.Clear();
        HasRepositories = false;
        Branches = [];
        Warning = null;
        Show();
    }

    /// <summary>Reads the repositories of the owner and the .NET of their branches.</summary>
    [RelayCommand]
    public async Task FindAsync()
    {
        if (_isClosed || SelectedOwner is not { } owner || Run is not null || Question is not null)
        {
            return;
        }

        var token = Restart(ref _loading);
        Forget();
        IsBusy = true;
        try
        {
            Summary = $"Reading the repositories of {owner}...";
            var (repositories, warning, problem) = await _client.RepositoriesAsync(owner, Counting(n => $"Reading the repositories of {owner}... {n:N0} so far", token), token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Setup = SetupFor(problem);
            if (NeedsSetup)
            {
                Summary = "gh isn't ready.";
                return;
            }

            Warning = problem is not null ? $"Not every repository could be read: {problem.Message}" : warning is not null ? $"GitHub left something out: {warning}." : null;
            _repositories = repositories;
            FillBranches();
            HasRepositories = true;
            Show();
            await ReadAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Asked again, or closed.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private Progress<int> Counting(Func<int, string> text, CancellationToken token) => new(n =>
    {
        if (IsBusy && !token.IsCancellationRequested)
        {
            Summary = text(n);
        }
    });

    /// <summary>The branch names worth offering: the ones of environments, the main ones, and those that several repositories have.</summary>
    private void FillBranches()
    {
        var mains = _repositories.Select(r => r.DefaultBranch).OfType<string>().ToHashSet(StringComparer.Ordinal);
        Branches = [.. _repositories.SelectMany(r => r.Branches).GroupBy(b => b.Name, StringComparer.Ordinal)
            .Select(g => (Name: g.Key, Count: g.Count(), IsKnown: s_environments.Contains(g.Key, StringComparer.OrdinalIgnoreCase) || mains.Contains(g.Key) || _settings.Picked.Contains(g.Key)))
            .Where(b => b.IsKnown || (b.Count > 1 && !b.Name.StartsWith("dependabot/", StringComparison.Ordinal)))
            .OrderByDescending(b => b.IsKnown).ThenByDescending(b => b.Count).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).Take(MostBranchNames)
            .Select(b => new BranchChoiceViewModel(b.Name, b.Count, b.IsKnown && !_settings.Unpicked.Contains(b.Name), OnBranchPicked))];
    }

    private async void OnBranchPicked(BranchChoiceViewModel branch)
    {
        Save(s =>
        {
            s.Picked.Remove(branch.Name);
            s.Unpicked.Remove(branch.Name);
            (branch.IsPicked ? s.Picked : s.Unpicked).Add(branch.Name);
        });
        Show();
        await ReadAsync().ConfigureAwait(true);
    }

    /// <summary>The .NET of the picked branches that weren't read yet.</summary>
    private async Task ReadAsync()
    {
        var token = Restart(ref _reading);
        var names = PickedNames();
        var wanted = _repositories.Select(r => (r.Name, Commits: (IReadOnlyList<string>)[.. r.Branches.Where(b => names.Contains(b.Name) && !_frameworks.ContainsKey(b.Commit)).Select(b => b.Commit)]))
            .Where(r => r.Commits.Count > 0).ToList();
        IsBusy = true;
        try
        {
            if (wanted.Count > 0)
            {
                Summary = "Reading the project files...";
                var (found, problem) = await _client.FrameworksAsync(wanted, Counting(n => $"Reading the project files... {n:N0} of {wanted.Count:N0} repositories", token), token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                foreach (var (commit, frameworks) in found)
                {
                    _frameworks[commit] = frameworks;
                }

                if (problem is not null)
                {
                    Warning = $"It stopped before the end: {problem.Message} Find the repositories again later.";
                    foreach (var commit in wanted.SelectMany(w => w.Commits))
                    {
                        _frameworks.TryAdd(commit, RemoteFrameworks.Unread);
                    }
                }
            }

            Show();
            Summary = $"{SolutionRowViewModel.Plural(_repositories.Count, "repository", "repositories")} of {SelectedOwner} · signed in as {_login}";
        }
        catch (OperationCanceledException)
        {
            // The picked branches changed, or the owner.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private HashSet<string> PickedNames() => Branches.Where(b => b.IsPicked).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>The rows, from what is known now.</summary>
    private void Show()
    {
        var names = PickedNames();
        var target = Target?.Major ?? 0;
        var hasPrefix = MassUpgrade.WhyNotPrefix(Prefix) is null;
        _allRows = [.. _repositories.Select(r => new MassRepositoryRow(r, [.. r.Branches.Where(b => names.Contains(b.Name)).OrderBy(b => OrderOf(b.Name, r.DefaultBranch)).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).Select(b =>
            {
                var frameworks = _frameworks.GetValueOrDefault(b.Commit);
                var blocked = !r.CanWrite ? "you can't push to this repository"
                    : hasPrefix ? MassUpgrade.WhyNotBranch(MassUpgrade.NewBranchName(Prefix, b.Name), r.Branches.Select(o => o.Name)) : null;
                return new BranchPill(b.Name, frameworks?.StateFor(target), frameworks, blocked);
            })], !_unpicked.Contains(r.Name), OnRowPicked)).Where(r => r.Branches.Count > 0)];

        var kept = SelectedChoice?.Key ?? MassRepositoryRow.Ready;
        Choices = [Choice(MassRepositoryRow.Ready, "To upgrade"), Choice(MassRepositoryRow.Blocked, "Behind, left out"), Choice(MassRepositoryRow.Unknown, "Not known"),
            Choice(MassRepositoryRow.Done, "Up to date"), Choice(MassRepositoryRow.Other, "Without a modern .NET")];
        SelectedChoice = Choices.First(c => c.Key == kept);
        Filter();

        CheckupChoice Choice(string key, string text) => new(key, $"{text} ({_allRows.Count(r => r.Kind == key)})");
    }

    private static int OrderOf(string branch, string? main)
    {
        var at = Array.FindIndex(s_environments, e => e.Equals(branch, StringComparison.OrdinalIgnoreCase));
        return branch == main ? int.MaxValue : at < 0 ? s_environments.Length : at;
    }

    private void Filter()
    {
        var text = FilterText.Trim();
        Rows = [.. Sort.Order(_allRows.Where(r => r.Kind == SelectedChoice?.Key && r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)), MassRepositoryRow.SortKey)];
        EmptyText = text.Length > 0 ? "No repository here has that in its name."
            : IsBusy ? "Reading..."
            : SelectedChoice?.Key switch
            {
                MassRepositoryRow.Ready => Branches.Any(b => b.IsPicked) ? $"No picked branch is behind {Target?.Framework} and free to upgrade." : "Pick the branches to upgrade, over the list.",
                MassRepositoryRow.Blocked => "No repository that is behind was left out.",
                MassRepositoryRow.Unknown => "The version of every repository could be read.",
                _ => "None.",
            };
        RefreshStart();
    }

    /// <summary>The page of a repository, to look at it before upgrading it.</summary>
    [RelayCommand]
    private Task OpenRepositoryAsync(MassRepositoryRow? row) => OpenAsync(row?.Url);

    private void OnRowPicked(MassRepositoryRow row)
    {
        if (row.IsPicked)
        {
            _unpicked.Remove(row.Name);
        }
        else
        {
            _unpicked.Add(row.Name);
        }

        if (!_isFilling)
        {
            RefreshStart();
        }
    }

    private void RefreshStart()
    {
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(StartHint));
        OnPropertyChanged(nameof(IsAllPicked));
    }

    /// <summary>Also the ones that the filter hides.</summary>
    private List<(string Repository, string Branch)> PickedBranches() =>
        [.. _allRows.Where(r => r.IsPicked).SelectMany(r => r.Branches.Where(b => b.IsReady).Select(b => (r.Name, b.Name)))];

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await Host.Dialogs.PickFolderAsync("The folder where the repositories are cloned", WorkFolder).ConfigureAwait(true) is { } folder)
        {
            WorkFolder = folder;
        }
    }

    // ---------------------------------------------------------------- the question

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsLists), nameof(ShowsQuestion))]
    private MassUpgradeQuestion? _question;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsLists), nameof(ShowsQuestion), nameof(ShowsRun))]
    private MassUpgradeRunViewModel? _run;

    public bool ShowsLists => Run is null && Question is null;

    public bool ShowsQuestion => Run is null && Question is not null;

    public bool ShowsRun => Run is not null;

    /// <summary>Nothing is cloned or changed before it is answered.</summary>
    [RelayCommand]
    private void Ask()
    {
        if (!CanStart)
        {
            return;
        }

        if (!Path.IsPathFullyQualified(WorkFolder!) || File.Exists(WorkFolder))
        {
            Host.Notifier.ShowError("The work folder has to be the full path of a folder.");
            return;
        }

        var branches = PickedBranches();
        var warnings = new List<string>();
        var untested = _allRows.Count(r => r is { IsPicked: true, HasNoTests: true });
        if (untested > 0)
        {
            warnings.Add($"{SolutionRowViewModel.Plural(untested, "repository has", "repositories have")} no test project: only the build will say whether {(untested == 1 ? "it works" : "they work")}.");
        }

        if (MassUpgrade.FilesAbove(WorkFolder!) is { Count: > 0 } above)
        {
            warnings.Add($".NET would also apply {string.Join(", ", above)} to these builds, because the work folder is under it. Another work folder avoids that.");
        }

        Question = new MassUpgradeQuestion($"Upgrade {SolutionRowViewModel.Plural(branches.Count, "branch", "branches")} of {SolutionRowViewModel.Plural(branches.Select(b => b.Repository).Distinct().Count(), "repository", "repositories")} to .NET {Target!.Major}?",
            string.Join("\n", warnings), _settings.KeepOlderFrameworks);
    }

    [RelayCommand]
    private void CancelQuestion() => Question = null;

    [RelayCommand]
    private async Task GoAsync()
    {
        if (Question is not { } question || !CanStart)
        {
            return;
        }

        Save(s => s.KeepOlderFrameworks = question.KeepsOlder);
        MassUpgrade upgrade;
        try
        {
            upgrade = MassUpgrade.Create(WorkFolder!, Target!.Major, Prefix, Target.Sdk!, PickedBranches());
            upgrade.StopsAfterFirst = question.StopsAfterFirst;
            upgrade.GoesOnAfterErrors = question.GoesOnAfterErrors;
            upgrade.KeepOlderFrameworks = question.KeepsOlder;
            upgrade.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError($"Couldn't write in the work folder: {ex.Message}");
            return;
        }

        Question = null;
        Open(upgrade);
        await Run!.ContinueAsync().ConfigureAwait(true);
    }

    // ---------------------------------------------------------------- the upgrade in progress

    private void Open(MassUpgrade upgrade)
    {
        var feeds = new UpgradeFeeds(_packages);
        Run = new MassUpgradeRunViewModel(Host, upgrade, new MassUpgradeRunner(_git, _gh, _dotnet, feeds.FindAsync, _remoteOf, _wait), feeds);
        Save(s => s.RunFolder = upgrade.Root);
    }

    private void FindUnfinished() => Unfinished = [.. MassUpgrade.Unfinished(WorkFolder).Select(u => new UnfinishedUpgrade(u))];

    [RelayCommand]
    private void Resume(UnfinishedUpgrade? unfinished)
    {
        if (unfinished is not null && Run is null && MassUpgrade.Load(unfinished.Upgrade.Root) is { } upgrade)
        {
            Question = null;
            Open(upgrade);
        }
    }

    /// <summary>Back to the list. The folders that are left stay, unless the user says so.</summary>
    [RelayCommand]
    private async Task CloseRunAsync()
    {
        if (Run is not { IsRunning: false } run)
        {
            return;
        }

        var kept = run.Upgrade.Jobs.Count(j => Directory.Exists(run.Upgrade.FolderOf(j)));
        var deletes = run.Upgrade.IsOver && kept == 0;
        if (!deletes)
        {
            var answer = await Host.Dialogs.ChooseAsync("Keep its folders?", (run.Upgrade.IsOver ? string.Empty : "It isn't finished: with its folders you can go on later. ")
                + $"{SolutionRowViewModel.Plural(kept, "branch has", "branches have")} files here that aren't in a pull request. Deleting them can't be undone. Nothing on GitHub changes either way.\n\n{run.Upgrade.Root}",
                ["Keep them", "Delete them", "Cancel"], defaultIndex: 0, accentIndex: 0).ConfigureAwait(true);
            if (answer is not (0 or 1) || Run != run || run.IsRunning)
            {
                return;
            }

            deletes = answer == 1;
        }

        if (deletes)
        {
            try
            {
                await Task.Run(() => MassUpgradeRunner.DeleteAll(run.Upgrade)).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Host.Notifier.ShowError($"Not everything could be deleted. Close what has it open and try again. {ex.Message}");
                return;
            }
        }

        run.Dispose();
        Run = null;
        Save(s => s.RunFolder = null);
        FindUnfinished();

        // The branches that were done aren't behind any more, and have a pull request.
        Forget();
    }

    // ----------------------------------------------------------------

    private void Save(Action<MassUpgradeSettings> change)
    {
        change(_settings);
        Host.Settings.Save(ToolId, _settings, MassUpgradeSettingsJsonContext.Default.MassUpgradeSettings);
    }

    public async Task<bool> CanCloseAsync() => Run is not { IsRunning: true }
        || await Host.Dialogs.ConfirmAsync("Stop the upgrade?", "A branch is being upgraded. What was done stays, and next time it goes on from there.", "Stop and close").ConfigureAwait(true);

    public void Dispose()
    {
        _isClosed = true;
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        _reading?.Cancel();
        _reading?.Dispose();
        _reading = null;
        Run?.Dispose();
        (_packages as IDisposable)?.Dispose();
    }
}
