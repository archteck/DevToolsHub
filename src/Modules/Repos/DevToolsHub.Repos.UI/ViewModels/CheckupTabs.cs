using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>One of the choices over a list; the key stays when the count in the text changes.</summary>
public sealed record CheckupChoice(string Key, string Text)
{
    public override string ToString() => Text;
}

/// <summary>One question about every repository: its list, what filters it and what shows below for the selected line.</summary>
public abstract partial class CheckupTabViewModel : ObservableObject
{
    internal const string ByRepository = "repository";

    private bool _isFilling;

    protected CheckupTabViewModel(RepositoryCheckupViewModel tool, string title, string placeholder)
    {
        ArgumentNullException.ThrowIfNull(tool);
        (Tool, Title, Placeholder) = (tool, title, placeholder);
        Sort = new TableSort(() =>
        {
            Tool.KeepSort(this);
            Show();
        });
        Sort.Restore(tool.SortOf(title));
    }

    public RepositoryCheckupViewModel Tool { get; }

    public string Title { get; }

    public string Placeholder { get; }

    /// <summary>The column that orders the list.</summary>
    public TableSort Sort { get; }

    /// <summary>How many there are in all, whatever the filters show; empty until it is known.</summary>
    [ObservableProperty]
    private string _countText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<CheckupChoice> _choices = [];

    [ObservableProperty]
    private CheckupChoice? _selectedChoice;

    /// <summary>A second choice, for a list whose first one is about something else than the state.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStates))]
    private IReadOnlyList<CheckupChoice> _states = [];

    [ObservableProperty]
    private CheckupChoice? _selectedState;

    public bool HasStates => States.Count > 0;

    [ObservableProperty]
    private string _filterText = string.Empty;

    /// <summary>Why the list is empty.</summary>
    [ObservableProperty]
    private string _emptyText = string.Empty;

    /// <summary>What the list leaves out.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = string.Empty;

    [ObservableProperty]
    private string? _noteTip;

    public bool HasNote => Note.Length > 0;

    /// <summary>GitHub didn't answer yet.</summary>
    internal bool IsReading { get; set; }

    /// <summary>It didn't answer, or not with everything.</summary>
    internal bool HasFailed { get; set; }

    partial void OnSelectedChoiceChanged(CheckupChoice? value)
    {
        if (!_isFilling && value is not null)
        {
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

    /// <summary>Lists what the filters let through.</summary>
    public abstract void Show();

    protected void Offer(params (string Key, string Text, int Count)[] choices)
    {
        _isFilling = true;
        var key = SelectedChoice?.Key;
        Choices = Counted(choices);
        SelectedChoice = Choices.FirstOrDefault(c => c.Key == key) ?? Choices[0];
        _isFilling = false;
    }

    protected void OfferStates(params (string Key, string Text, int Count)[] states)
    {
        _isFilling = true;
        var key = SelectedState?.Key;
        States = Counted(states);
        SelectedState = States.FirstOrDefault(c => c.Key == key) ?? States[0];
        _isFilling = false;
    }

    private static IReadOnlyList<CheckupChoice> Counted((string Key, string Text, int Count)[] choices) =>
        [.. choices.Select(c => new CheckupChoice(c.Key, string.Create(CultureInfo.CurrentCulture, $"{c.Text} ({c.Count:N0})")))];

    protected string Choice => SelectedChoice?.Key ?? string.Empty;

    protected string State => SelectedState?.Key ?? string.Empty;

    protected bool Lets(string repository, params IEnumerable<string> words)
    {
        var text = FilterText.Trim();
        return Tool.SelectedOwner?.Has(repository) != false && (text.Length == 0 || words.Append(repository).Any(w => w.Contains(text, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The same list again keeps its lines, and with them the selection and the scroll.</summary>
    protected static void Fill<T>(ObservableCollection<T> list, IReadOnlyList<T> rows)
    {
        if (!list.SequenceEqual(rows))
        {
            list.Clear();
            foreach (var row in rows)
            {
                list.Add(row);
            }
        }
    }

    protected string NothingText(bool hasAny, string none) => IsReading ? "Asking GitHub..."
        : hasAny ? "Nothing here with these filters."
        : HasFailed ? "GitHub didn't give this list. Refresh to ask again."
        : none;
}

// ---------------------------------------------------------------- security alerts

/// <summary>A repository with the vulnerable package, below the list.</summary>
public sealed class VulnerableRepositoryRow(VulnerableRepository repository, bool areUpdatesKnown)
{
    public VulnerableRepository Repository { get; } = repository;

    public string Title => Repository.Repository;

    public string Files { get; } = string.Join(", ", repository.Alerts.Select(a => a.File + (a.Requirement is { Length: > 0 } r ? $" ({r.TrimStart('=', ' ')})" : string.Empty)
        + (a.IsDevelopmentOnly ? ", development only" : string.Empty)).Distinct());

    public string FixText { get; } = repository.Fix is { } fix ? $"#{fix.Number} open" + fix.Checks switch
        {
            PullRequestChecks.Passed => ", checks passed",
            PullRequestChecks.Failed => ", checks failed",
            PullRequestChecks.Running => ", checks running",
            PullRequestChecks.None => ", no checks",
            _ => string.Empty,
        }
        : repository.FixedIn is null ? "no fixed version yet"
        : areUpdatesKnown ? "no pull request" : "pull requests not read";

    public string OpenText => Repository.Fix is null ? "Open alert" : "Open pull request";

    public string Url => Repository.Fix?.Url ?? Repository.Alerts[0].Url;
}

/// <summary>A vulnerable package, in every repository that has it.</summary>
public sealed class AlertRow(PackageAlerts package, IReadOnlyList<VulnerableRepository> repositories, bool areUpdatesKnown, TimeProvider clock)
{
    public PackageAlerts Package { get; } = package;

    public string Name => Package.Name;

    public bool IsNuGet => Package.Ecosystem.Equals("NUGET", StringComparison.OrdinalIgnoreCase);

    /// <summary>The versions without any of the alerts; null while one of them has none.</summary>
    public string? SolvedIn { get; } = package.Alerts.Any(a => a.FixedIn is null) ? null : string.Join(", ", package.Alerts.Select(a => a.FixedIn).Distinct());

    public string Summary { get; } = package.Alerts[0].Summary + (package.Alerts.Select(a => a.Summary).Distinct().Count() - 1 is > 0 and var n ? $", and {n} more" : string.Empty);

    public string SummaryTip { get; } = string.Join('\n', package.Alerts.Select(a => $"{SeverityOf(a.Severity)}: {a.Summary}").Distinct());

    public string SeverityText => SeverityOf(Package.Severity);

    public bool IsBad => Package.Severity is AlertSeverity.Critical or AlertSeverity.High;

    public bool IsModerate => Package.Severity == AlertSeverity.Moderate;

    public bool IsLow => Package.Severity == AlertSeverity.Low;

    public bool HasNoFix { get; } = repositories.All(r => r.FixedIn is null);

    internal static IComparable? SortKey(AlertRow row, string column) => column switch
    {
        "package" => row.Name,
        "severity" => row.Package.Severity,
        "repositories" => row.Repositories.Count,
        "fix" => row.HasFixes ? 0 : row.HasNoFix ? 2 : 1,
        "oldest" => row.Package.Oldest,
        _ => null,
    };

    public string RepositoriesText { get; } = SolutionRowViewModel.Plural(repositories.Count, "repository", "repositories");

    public string FixText { get; } = repositories.Select(r => r.FixedIn).OfType<string>().Distinct().ToList() is { Count: > 0 } versions ? string.Join(", ", versions) : "none yet";

    public int Fixes { get; } = repositories.Count(r => r.Fix is not null);

    public bool HasFixes => Fixes > 0;

    public string FixInfo { get; } = (repositories.Count(r => r.Fix is not null), repositories.Count(r => r.Fix is null && r.FixedIn is not null)) switch
    {
        (0, 0) => "nothing to update to",
        (0, _) => areUpdatesKnown ? "no pull request" : "pull requests not read",
        (var with, 0) => SolutionRowViewModel.Plural(with, "pull request") + " open",
        var (with, without) => $"{SolutionRowViewModel.Plural(with, "pull request")} open, {without} without one",
    };

    public string Age { get; } = GitReposViewModel.Ago(package.Oldest, clock);

    public IReadOnlyList<VulnerableRepositoryRow> Repositories { get; } = [.. repositories.Select(r => new VulnerableRepositoryRow(r, areUpdatesKnown))];

    public string Info => $"{PullRequestRow.Capital(SeverityText)} · {RepositoriesText} · {(FixText == "none yet" ? "no fixed version yet" : "fixed in " + FixText)}";

    public string? AdvisoryUrl => Package.Alerts[0].AdvisoryUrl;

    public string ShowFixesText => Fixes == 1 ? "Show the pull request" : $"Show the {Fixes} pull requests";

    internal static string SeverityOf(AlertSeverity severity) => severity switch
    {
        AlertSeverity.Critical => "critical",
        AlertSeverity.High => "high",
        AlertSeverity.Moderate => "moderate",
        AlertSeverity.Low => "low",
        _ => "not known",
    };
}

/// <summary>The packages with known vulnerabilities, the worst first, with the pull requests that already solve them.</summary>
public sealed partial class CheckupAlertsViewModel(RepositoryCheckupViewModel tool, TimeProvider clock)
    : CheckupTabViewModel(tool, "Security alerts", "Filter by package, repository or alert")
{
    private IReadOnlyList<RepositoryState> _repositories = [];
    private IReadOnlyList<PackageAlerts> _all = [];
    private bool _areUpdatesKnown;

    public ObservableCollection<AlertRow> Items { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private AlertRow? _selected;

    public bool HasSelection => Selected is not null;

    internal void Load(IReadOnlyList<RepositoryState> repositories, IReadOnlyList<PullRequest>? updates)
    {
        _repositories = repositories;
        _areUpdatesKnown = updates is not null;
        _all = SecurityAlerts.Group(repositories.SelectMany(r => r.Alerts), updates ?? []);
        CountText = _all.Count.ToString("N0", CultureInfo.CurrentCulture);
        Offer(("all", "Every severity", _all.Count), ("worst", "Critical and high", _all.Count(p => p.Severity >= AlertSeverity.High)),
            ("moderate", "Moderate", _all.Count(p => p.Severity == AlertSeverity.Moderate)), ("low", "Low", _all.Count(p => p.Severity == AlertSeverity.Low)));
        Show();
    }

    public override void Show()
    {
        var key = Selected?.Package is { } p ? (p.Ecosystem, p.Name) : default;
        var rows = _all.Where(p => Choice switch { "worst" => p.Severity >= AlertSeverity.High, "moderate" => p.Severity == AlertSeverity.Moderate, "low" => p.Severity == AlertSeverity.Low, _ => true })
            .Select(p => (Package: p, Repositories: p.Repositories.Where(r => Lets(r.Repository, p.Alerts.Select(a => a.Summary).Append(p.Name))).ToList()))
            .Where(x => x.Repositories.Count > 0).Select(x => new AlertRow(x.Package, x.Repositories, _areUpdatesKnown, clock)).ToList();
        Items.Clear();
        foreach (var row in Sort.Order(rows, AlertRow.SortKey))
        {
            Items.Add(row);
        }

        Selected = Items.FirstOrDefault(r => (r.Package.Ecosystem, r.Package.Name) == key);
        var shown = _repositories.Where(r => Tool.SelectedOwner?.Has(r.Name) != false).ToList();
        var (off, hidden) = (Names(AlertAccess.Off), Names(AlertAccess.Hidden));
        Note = string.Join(" ", new[]
        {
            off.Count > 0 ? $"{SolutionRowViewModel.Plural(off.Count, "repository has", "repositories have")} Dependabot alerts turned off." : null,
            hidden.Count > 0 ? $"GitHub doesn't show you the alerts of {SolutionRowViewModel.Plural(hidden.Count, "repository", "repositories")}." : null,
        }.OfType<string>());
        Note += Note.Length > 0 ? " They may have some that aren't here." : string.Empty;
        NoteTip = string.Join("\n\n", new[] { off.Count > 0 ? "Turned off:\n" + string.Join('\n', off) : null, hidden.Count > 0 ? "Not shown to you:\n" + string.Join('\n', hidden) : null }.OfType<string>());
        EmptyText = NothingText(_all.Count > 0, shown.Exists(r => r.AlertAccess == AlertAccess.Read) ? "No open alert in the repositories that GitHub shows you the alerts of." : "GitHub shows you the alerts of no repository here.");

        List<string> Names(AlertAccess access) => [.. shown.Where(r => r.AlertAccess == access).Select(r => r.Name)];
    }

    [RelayCommand]
    private Task ReadAdvisoryAsync() => Tool.OpenPageAsync(Selected?.AdvisoryUrl ?? Selected?.Repositories[0].Repository.Alerts[0].Url);

    [RelayCommand]
    private Task OpenRepositoryAsync(VulnerableRepositoryRow? row) => Tool.OpenPageAsync(row?.Url);

    /// <summary>To the tool that finds a NuGet package in every branch, with the versions that solve the alerts.</summary>
    [RelayCommand]
    private Task ShowUsesAsync() => Selected is { IsNuGet: true } row
        ? Tool.ShowInAsync(new ToolTarget(WhoUsesViewModel.ToolId, string.Empty, row.Name, row.SolvedIn)) : Task.CompletedTask;

    /// <summary>To the tool that approves and merges them.</summary>
    [RelayCommand]
    private Task ShowFixesAsync() => Selected is { } row ? Tool.ShowInAsync(new ToolTarget(PullRequestsViewModel.ToolId, string.Empty, row.Name)) : Task.CompletedTask;
}

// ---------------------------------------------------------------- builds

/// <summary>A check of the selected build.</summary>
public sealed class CheckRow(CommitCheck check)
{
    public CommitCheck Check { get; } = check;

    public string StateText => MainBuildRow.TextOf(Check.State);

    public bool IsPassed => Check.State == BuildState.Passed;

    public bool IsFailed => Check.State == BuildState.Failed;

    public bool IsRunning => Check.State == BuildState.Running;

    public bool CanOpen => Check.Url?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>How the main branch of a repository builds.</summary>
public sealed class MainBuildRow(string repository, MainBranch main, TimeProvider clock)
{
    public string Repository { get; } = repository;

    public MainBranch Main { get; } = main;

    public BuildState State => Main.Build.State;

    public string StateText => TextOf(State);

    public bool IsPassed => State == BuildState.Passed;

    public bool IsFailed => State == BuildState.Failed;

    public bool IsRunning => State == BuildState.Running;

    public bool HasBuild => State != BuildState.NotReported;

    public string OpenTip => HasBuild ? "Open it where it ran" : "Nothing reports to GitHub how this branch builds";

    /// <summary>Only what failed, when something did.</summary>
    public string WhatText => Main.Build.Text;

    public string Age { get; } = GitReposViewModel.Ago(main.CommittedAt, clock);

    internal static IComparable? SortKey(MainBuildRow row, string column) => column switch
    {
        CheckupTabViewModel.ByRepository => row.Repository,
        "build" => row.State switch { BuildState.Failed => 0, BuildState.Running => 1, BuildState.NotReported => 2, _ => 3 },
        "what" => row.WhatText,
        "commit" => row.Main.Title,
        "when" => row.Main.CommittedAt,
        _ => null,
    };

    public string Info => $"The last commit of {Main.Name} · " + (Checks.Count == 0 ? "no build told GitHub how it went"
        : IsFailed ? $"{Checks.Count(c => c.IsFailed)} of {SolutionRowViewModel.Plural(Checks.Count, "check")} failed" : SolutionRowViewModel.Plural(Checks.Count, "check"));

    public IReadOnlyList<CheckRow> Checks { get; } = [.. main.Checks.Select(c => new CheckRow(c))];

    internal static string TextOf(BuildState state) => state switch
    {
        BuildState.Passed => "✓ passed",
        BuildState.Failed => "✗ failed",
        BuildState.Running => "running",
        _ => "no checks",
    };
}

/// <summary>The repositories whose main branch doesn't build. One where nothing reports to GitHub isn't one of them: it is said apart.</summary>
public sealed partial class CheckupBuildsViewModel(RepositoryCheckupViewModel tool, TimeProvider clock)
    : CheckupTabViewModel(tool, "Failing builds", "Filter by repository, check, commit or author")
{
    private List<MainBuildRow> _all = [];

    public ObservableCollection<MainBuildRow> Items { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private MainBuildRow? _selected;

    public bool HasSelection => Selected is not null;

    internal void Load(IReadOnlyList<RepositoryState> repositories)
    {
        _all = [.. repositories.Where(r => r.Main is not null).Select(r => new MainBuildRow(r.Name, r.Main!, clock)).OrderByDescending(r => r.State).ThenByDescending(r => r.Main.CommittedAt)];
        CountText = Count(BuildState.Failed).ToString("N0", CultureInfo.CurrentCulture);
        Offer((nameof(BuildState.Failed), "Failed", Count(BuildState.Failed)), (nameof(BuildState.Running), "Running", Count(BuildState.Running)),
            (nameof(BuildState.Passed), "Passed", Count(BuildState.Passed)), (nameof(BuildState.NotReported), "No checks", Count(BuildState.NotReported)), ("all", "Everything", _all.Count));
        Show();

        int Count(BuildState state) => _all.Count(r => r.State == state);
    }

    public override void Show()
    {
        var repository = Selected?.Repository;
        Fill(Items, [.. Sort.Order(_all.Where(r => (Choice == "all" || r.State.ToString() == Choice) && Lets(r.Repository, r.Main.Name, r.WhatText, r.Main.Title, r.Main.Author)), MainBuildRow.SortKey)]);
        Selected = Items.FirstOrDefault(r => r.Repository == repository);
        EmptyText = NothingText(_all.Exists(r => r.State.ToString() == Choice), Choice == nameof(BuildState.Failed) ? "No main branch is failing, of the ones that report to GitHub." : "None.");
    }

    /// <summary>The pipeline behind the ✓ or the ✗.</summary>
    [RelayCommand]
    private Task OpenBuildAsync(MainBuildRow? row) => Tool.OpenPageAsync((row ?? Selected)?.Main.Build.Url);

    [RelayCommand]
    private Task OpenCheckAsync(CheckRow? row) => Tool.OpenPageAsync(row?.Check.Url);

    [RelayCommand]
    private Task OpenCommitAsync() => Tool.OpenPageAsync(Selected?.Main.Url);
}

// ---------------------------------------------------------------- without Dependabot

/// <summary>A repository on GitHub without a dependabot.yml.</summary>
/// <param name="path">Where it is on this computer, or null.</param>
/// <param name="hasFileHere">The file is written, but isn't on GitHub yet.</param>
public sealed class NoDependabotRow(RepositoryState repository, string? path, string? shownPath, bool hasFileHere, TimeProvider clock)
{
    public RepositoryState Repository { get; } = repository;

    public string Name => Repository.Name;

    public string Branch => Repository.Main?.Name ?? string.Empty;

    public string LanguagesText { get; } = repository.Languages.Count > 0 ? string.Join(", ", repository.Languages) : "none";

    public string Age { get; } = repository.PushedAt is { } date ? GitReposViewModel.Ago(date, clock) : "never";

    public string? Path { get; } = path;

    public bool IsHere => Path is not null;

    public string PathText { get; } = shownPath ?? "no";

    public bool HasFileHere { get; } = hasFileHere;

    internal static IComparable? SortKey(NoDependabotRow row, string column) => column switch
    {
        CheckupTabViewModel.ByRepository => row.Name,
        "languages" => row.LanguagesText,
        "pushed" => row.Repository.PushedAt,
        "here" => row.HasFileHere ? 0 : row.IsHere ? 1 : 2,
        _ => null,
    };

    public string ActionText => !IsHere ? "On GitHub" : HasFileHere ? "Open..." : "Create...";

    public string ActionTip => !IsHere ? "It isn't in the workspace folder: clone it first to create the file here"
        : "Opens it in the Dependabot tool, which finds what it has and writes the file";

    public string Info => HasFileHere ? "The dependabot.yml is on this computer, and isn't on GitHub yet: commit and push it."
        : IsHere ? "The Dependabot tool finds what it has and writes the file. Commit and push it for GitHub to use it."
        : "It isn't in the workspace folder. Clone it there to create the file with the Dependabot tool, or write it on GitHub.";
}

/// <summary>The repositories that Dependabot doesn't look after.</summary>
public sealed partial class CheckupNoDependabotViewModel(RepositoryCheckupViewModel tool, TimeProvider clock)
    : CheckupTabViewModel(tool, "Without Dependabot", "Filter by repository or language")
{
    private List<NoDependabotRow> _all = [];

    public ObservableCollection<NoDependabotRow> Items { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private NoDependabotRow? _selected;

    public bool HasSelection => Selected is not null;

    internal void Load(IReadOnlyList<RepositoryState> repositories, IReadOnlyList<LocalRepository> local, string? folder)
    {
        _all =
        [
            .. repositories.Where(r => r is { Main: not null, HasDependabotFile: false }).OrderByDescending(r => r.PushedAt).Select(r =>
            {
                var path = local.FirstOrDefault(l => string.Equals(l.Repository, r.Name, StringComparison.OrdinalIgnoreCase))?.Path;
                var shown = path is null || folder is null ? null : Workspace.SamePath(path, folder) ? System.IO.Path.GetFileName(path) : FolderWalker.Relative(folder, path);
                return new NoDependabotRow(r, path, shown, path is not null && HasFile(path), clock);
            }),
        ];
        CountText = _all.Count.ToString("N0", CultureInfo.CurrentCulture);
        Offer(("all", "All of them", _all.Count), ("active", "Pushed in the last year", _all.Count(IsActive)));
        Show();
    }

    private bool IsActive(NoDependabotRow row) => row.Repository.PushedAt > clock.GetUtcNow().AddYears(-1);

    private static bool HasFile(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(Dependabot.Read(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public override void Show()
    {
        var name = Selected?.Name;
        Fill(Items, [.. Sort.Order(_all.Where(r => (Choice != "active" || IsActive(r)) && Lets(r.Name, r.Repository.Languages)), NoDependabotRow.SortKey)]);
        Selected = Items.FirstOrDefault(r => r.Name == name);
        EmptyText = NothingText(_all.Count > 0, "Every repository has a dependabot.yml.");
    }

    /// <summary>The Dependabot tool at the repository or, when it isn't on this computer, its page.</summary>
    [RelayCommand]
    private Task ActAsync(NoDependabotRow? row) => (row ?? Selected) is not { } r ? Task.CompletedTask
        : r.Path is { } path ? Tool.ShowInAsync(new ToolTarget("dependabot", path)) : Tool.OpenPageAsync(r.Repository.Url);

    [RelayCommand]
    private Task OpenOnGitHubAsync() => Tool.OpenPageAsync(Selected?.Repository.Url);
}

// ---------------------------------------------------------------- merged branches

/// <summary>A branch on GitHub that did its work.</summary>
public sealed partial class MergedBranchRow(MergedBranch branch, TimeProvider clock, Action picked) : ObservableObject
{
    internal const string Merged = "merged", OnlyElsewhere = "elsewhere", NewCommits = "new";

    public MergedBranch Branch { get; } = branch;

    /// <summary>Never picked without being asked: a branch that people still use may look like one that did its work.</summary>
    [ObservableProperty]
    private bool _isPicked;

    partial void OnIsPickedChanged(bool value) => picked();

    public string Name => Branch.PullRequest.HeadBranch;

    public string Repository => Branch.PullRequest.Repository;

    public string Author => Branch.PullRequest.Author;

    public string PullRequestText => $"#{Branch.PullRequest.Number} into {Branch.PullRequest.BaseBranch}";

    public string MergedTip => "Merged on " + Branch.MergedAt.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);

    internal string State => !CanPick ? NewCommits : IsDone ? Merged : OnlyElsewhere;

    public bool IsElsewhere => State == OnlyElsewhere;

    internal static IComparable? SortKey(MergedBranchRow row, string column) => column switch
    {
        "branch" => row.Name,
        CheckupTabViewModel.ByRepository => row.Repository,
        "into" => row.Branch.PullRequest.BaseBranch,
        "merged" => row.Branch.MergedAt,
        "state" => row.State switch { Merged => 0, OnlyElsewhere => 1, _ => 2 },
        _ => null,
    };

    public string Title => Branch.PullRequest.Title;

    public string Age { get; } = GitReposViewModel.Ago(branch.MergedAt, clock);

    public bool CanPick => !Branch.HasNewCommits;

    /// <summary>It went into the main branch, or was made only for the one it went into.</summary>
    public bool IsDone => CanPick && Branch.OnlyInto is null;

    public string PickTip => !CanPick ? "It has commits that came after the merge, so it stays"
        : Branch.OnlyInto is { } into ? $"It only went into {into}. Pick it if it doesn't have to go anywhere else" : "Pick it, to delete it with others";

    public string StateText => !CanPick ? "new commits" : Branch.OnlyInto is { } into ? $"only in {into}" : "merged";
}

/// <summary>The branches left on GitHub after their pull requests were merged, to delete many at once.</summary>
public sealed partial class CheckupBranchesViewModel(RepositoryCheckupViewModel tool, TimeProvider clock)
    : CheckupTabViewModel(tool, "Merged branches", "Filter by branch, repository, author or pull request")
{
    private List<MergedBranchRow> _all = [];
    private bool _isPicking;

    public ObservableCollection<MergedBranchRow> Items { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedText))]
    private MergedBranchRow? _selected;

    public bool HasSelection => Selected is not null;

    public string SelectedText => Selected is { } row ? $"{row.Name}: {row.Title}" : "Select a branch to open its pull request.";

    internal void Load(IReadOnlyList<MergedBranch> branches)
    {
        _all = [.. branches.DistinctBy(b => b.Key).OrderBy(b => b.MergedAt).Select(b => new MergedBranchRow(b, clock, OnPicked))];
        Refill();
    }

    /// <summary>The ones that are gone leave the list; asking for all of them again takes long.</summary>
    internal void Forget(IReadOnlySet<string> keys)
    {
        _all.RemoveAll(r => keys.Contains(r.Branch.Key));
        Refill();
    }

    private void Refill()
    {
        CountText = IsReading ? string.Empty : _all.Count.ToString("N0", CultureInfo.CurrentCulture);
        Offer(("all", "Merged at any time", _all.Count), ("old", "More than a month ago", _all.Count(IsOld)));
        OfferStates(("all", "Every state", _all.Count), Of(MergedBranchRow.Merged, "Merged"), Of(MergedBranchRow.OnlyElsewhere, "Not in the main branch"), Of(MergedBranchRow.NewCommits, "New commits"));
        Show();

        (string, string, int) Of(string state, string text) => (state, text, _all.Count(r => r.State == state));
    }

    private bool IsOld(MergedBranchRow row) => row.Branch.MergedAt < clock.GetUtcNow().AddMonths(-1);

    public override void Show()
    {
        var key = Selected?.Branch.Key;
        Fill(Items, [.. Sort.Order(_all.Where(r => (Choice != "old" || IsOld(r)) && (State is "" or "all" || r.State == State) && Lets(r.Repository, r.Name, r.Author, r.Title)), MergedBranchRow.SortKey)]);
        Selected = Items.FirstOrDefault(r => r.Branch.Key == key);
        EmptyText = NothingText(_all.Count > 0, "No branch is left from a merged pull request.");
        OnPicked();
    }

    /// <summary>Only what is on the list: what a filter hides is never deleted.</summary>
    internal IReadOnlyList<MergedBranchRow> Picked => [.. Items.Where(r => r.IsPicked && r.CanPick)];

    public bool HasPicked => Picked.Count > 0;

    public string DeleteText => Picked.Count is > 0 and var n ? $"Delete {SolutionRowViewModel.Plural(n, "branch", "branches")}..." : "Delete branches...";

    public string PickedText
    {
        get
        {
            var picked = Picked;
            var repositories = picked.Select(r => r.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var later = Items.Count(r => !r.CanPick);
            var elsewhere = Items.Count(r => r is { CanPick: true, IsDone: false });
            return $"{picked.Count:N0} picked in {SolutionRowViewModel.Plural(repositories, "repository", "repositories")}"
                + (later > 0 ? $" · {later} {(later == 1 ? "has" : "have")} commits that came after the merge and {(later == 1 ? "stays" : "stay")}" : string.Empty)
                + (elsewhere > 0 ? $" · {elsewhere} didn't go into the main branch" : string.Empty);
        }
    }

    /// <summary>The box over the list. Null when only some are picked. The ones that only went into qa, for one, are picked one by one.</summary>
    public bool? IsAllPicked
    {
        get => Picked.Count is var n && n == 0 ? false : n >= Items.Count(r => r.IsDone) ? true : null;
        set
        {
            _isPicking = true;
            foreach (var row in Items)
            {
                row.IsPicked = value == true && row.IsDone;
            }

            _isPicking = false;
            OnPicked();
        }
    }

    private void OnPicked()
    {
        if (!_isPicking)
        {
            OnPropertyChanged(nameof(HasPicked));
            OnPropertyChanged(nameof(DeleteText));
            OnPropertyChanged(nameof(PickedText));
            OnPropertyChanged(nameof(IsAllPicked));
        }
    }

    [RelayCommand]
    private Task OpenPullRequestAsync(MergedBranchRow? row) => Tool.OpenPageAsync((row ?? Selected)?.Branch.PullRequest.Url);
}
