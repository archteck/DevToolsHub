using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A pull request in the confirmation, and then what became of it.</summary>
public sealed partial class RunRow(PullRequestRow row) : ObservableObject
{
    public PullRequest PullRequest => row.PullRequest;

    public string Title { get; } = $"{row.PullRequest.Repository} #{row.PullRequest.Number}";

    public string Info { get; } = row.HasPackages ? row.PackagesText : row.PullRequest.Title;

    public string Tip { get; } = row.Tip;

    /// <summary>What to think about before confirming.</summary>
    public string Note { get; } = string.Join(" · ", new[]
    {
        row.IsMajor ? row.ReadText : null,
        row.IsFailed ? "checks failed" : row.IsRunning ? "checks running" : row.HasChecks ? null : "no checks",
        row.Problem,
        row.IsUnreadUpgrade ? $"{row.PullRequest.UpgradesTo} by {row.PullRequest.Author}, not read" : row.PullRequest.Update is null && !row.IsRead ? "not every file read" : null,
    }.OfType<string>());

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasResult), nameof(ResultText), nameof(IsDone), nameof(IsWaiting), nameof(IsSkipped))]
    private PullRequestResult? _result;

    public bool HasResult => Result is not null;

    public string ResultText => Result?.Text ?? string.Empty;

    public bool IsDone => Result is { Outcome: PullRequestOutcome.Merged or PullRequestOutcome.Approved };

    public bool IsWaiting => Result is { Outcome: PullRequestOutcome.Waiting };

    public bool IsSkipped => Result is { Outcome: PullRequestOutcome.Skipped };
}

/// <summary>The build of a branch that something was merged into.</summary>
public sealed class BuildRow(BranchBuild build)
{
    public BranchBuild Build { get; } = build;

    public string Place => $"{Build.Branch.Repository} · {Build.Branch.Branch}";

    public string StateText => Build.State switch
    {
        BuildState.Passed => "✓ passed",
        BuildState.Failed => "✗ failed",
        BuildState.Running => "running",
        _ => "can't tell",
    };

    public bool IsPassed => Build.State == BuildState.Passed;

    public bool IsFailed => Build.State == BuildState.Failed;

    public bool IsRunning => Build.State == BuildState.Running;

    public bool CanOpen => Build.Url is not null;
}

/// <summary>Approves or merges the picked pull requests: the question first, then what happens, then the builds of what was merged.</summary>
public sealed partial class PullRequestRunViewModel : ObservableObject, IDisposable
{
    private readonly PullRequestMerger _merger;
    private readonly INotifier _notifier;
    private readonly Action<PullRequestRunViewModel> _confirmed;
    private CancellationTokenSource? _run;
    private bool _isClosed;

    public PullRequestRunViewModel(IReadOnlyList<PullRequestRow> rows, PullRequestMerger merger, INotifier notifier, MergeMethod method, bool deleteBranch, Action<PullRequestRunViewModel> confirmed)
    {
        ArgumentNullException.ThrowIfNull(rows);
        (_merger, _notifier, _confirmed) = (merger, notifier, confirmed);
        Rows = [.. PullRequestMerger.Order(rows.Select(r => r.PullRequest)).Select(p => new RunRow(rows.First(r => r.PullRequest == p)))];
        _method = method;
        _deleteBranch = deleteBranch;
        _isApproving = CanApprove;
        _isMerging = CanMerge;
        var repositories = rows.Select(r => r.PullRequest.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Title = rows.Count == 1 ? Rows[0].Title : $"{rows.Count} pull requests in {SolutionRowViewModel.Plural(repositories, "repository", "repositories")}";
        Warnings = string.Join(" · ", new[]
        {
            Count(r => r.IsMajor, "has a major version", "have major versions"),
            Count(r => r.IsFailed, "has checks that failed", "have checks that failed"),
            Count(r => r.IsRunning, "has checks still running", "have checks still running"),
            Count(r => !r.HasChecks, "has no checks", "have no checks"),
            Count(r => r.HasProblem, "can't be merged now", "can't be merged now"),
            Upgrades(rows),
            Count(r => r.IsUnreadUpgrade && r.PullRequest.ChangesBuild, "of them changes a pipeline or a Dockerfile", "of them change a pipeline or a Dockerfile"),
            Count(r => r.PullRequest is { Update: null, UpgradesTo: null } && !r.IsRead, "has files you didn't open", "have files you didn't open"),
        }.OfType<string>());

        string? Count(Func<PullRequestRow, bool> which, string one, string many) => rows.Count(which) switch
        {
            0 => null,
            1 => "1 " + one,
            var n => $"{n} {many}",
        };
    }

    /// <summary>With who opened them: the mark of an upgrade can be written by anyone who can write to the repository.</summary>
    private static string? Upgrades(IReadOnlyList<PullRequestRow> rows)
    {
        var unread = rows.Where(r => r.IsUnreadUpgrade).ToList();
        var authors = unread.GroupBy(r => r.PullRequest.Author, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} ({g.Count()})");
        return unread.Count == 0 ? null : $"{SolutionRowViewModel.Plural(unread.Count, ".NET upgrade")} you didn't read, opened by {string.Join(", ", authors)}";
    }

    public string Title { get; }

    public string Warnings { get; }

    public bool HasWarnings => Warnings.Length > 0;

    public IReadOnlyList<RunRow> Rows { get; }

    // ---------------------------------------------------------------- the question

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsSquash), nameof(IsMerge), nameof(IsRebase), nameof(MethodNote), nameof(HasMethodNote))]
    private MergeMethod _method;

    public bool IsSquash
    {
        get => Method == MergeMethod.Squash;
        set => Pick(value, MergeMethod.Squash);
    }

    public bool IsMerge
    {
        get => Method == MergeMethod.Merge;
        set => Pick(value, MergeMethod.Merge);
    }

    public bool IsRebase
    {
        get => Method == MergeMethod.Rebase;
        set => Pick(value, MergeMethod.Rebase);
    }

    private void Pick(bool isPicked, MergeMethod method)
    {
        if (isPicked)
        {
            Method = method;
        }
    }

    public string MethodNote
    {
        get
        {
            var changed = Rows.Select(r => r.PullRequest).Where(p => PullRequestRules.MethodFor(p, Method) != Method).ToList();
            var isPromotion = changed.ToLookup(p => PullRequestRules.IsPromotion(p) && PullRequestRules.MethodFor(p, Method) == MergeMethod.Merge);
            var promotions = isPromotion[true].Select(p => $"{p.HeadBranch} into {p.BaseBranch}").Distinct().ToList();
            var others = isPromotion[false].Select(p => p.Repository).Distinct().ToList();
            return string.Join(' ', new[]
            {
                promotions.Count == 0 ? null : $"{string.Join(", ", promotions)} always {(promotions.Count == 1 ? "gets" : "get")} a merge commit: with another kind, the next time would be a conflict.",
                others.Count == 0 ? null : OtherMethods(others),
            }.OfType<string>());

            static string OtherMethods(List<string> others) => $"{(others.Count == 1 ? others[0] + " doesn't" : $"{others.Count} repositories don't")} allow it, and {(others.Count == 1 ? "gets" : "get")} one that {(others.Count == 1 ? "it does" : "they do")}.";
        }
    }

    public bool HasMethodNote => MethodNote.Length > 0;

    [ObservableProperty]
    private bool _deleteBranch;

    public bool CanApprove => Rows.Any(r => PullRequestRules.WhyNotApprove(r.PullRequest) is null && !r.PullRequest.IsApprovedByMe);

    public bool CanMerge => Rows.Any(r => PullRequestRules.WhyNotMerge(r.PullRequest) is null);

    /// <summary>Ticked apart, to approve now and merge later. The approval goes first, so it counts for a repository that asks for a review.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(GoText))] [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    private bool _isApproving;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(GoText))] [NotifyCanExecuteChangedFor(nameof(GoCommand))]
    private bool _isMerging;

    public string GoText => ((IsApproving, IsMerging) switch
    {
        (true, true) => "Approve and merge",
        (true, false) => "Approve",
        _ => "Merge",
    }) + (Rows.Count > 1 ? $" {Rows.Count}" : string.Empty);

    private bool CanGo => IsApproving || IsMerging;

    // ---------------------------------------------------------------- the run

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAsking))]
    private bool _isRunning;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAsking), nameof(HasMerged))]
    private bool _isFinished;

    public bool HasMerged => IsFinished && MergedInto.Count > 0;

    public bool IsAsking => !IsRunning && !IsFinished;

    [ObservableProperty]
    private int _doneCount;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private bool _isStopping;

    /// <summary>Something was merged or approved: the list is out of date.</summary>
    public bool ChangedSomething => Rows.Any(r => r.HasResult);

    public IReadOnlyList<RepositoryBranch> MergedInto =>
        [.. Rows.Where(r => r.Result is { Outcome: PullRequestOutcome.Merged }).Select(r => new RepositoryBranch(r.PullRequest.Repository, r.PullRequest.BaseBranch)).Distinct()];

    [RelayCommand(CanExecute = nameof(CanGo))]
    private async Task GoAsync()
    {
        if (!IsAsking)
        {
            return;
        }

        IsRunning = true;
        ProgressText = $"0 of {Rows.Count}";
        _run = new CancellationTokenSource();
        var byKey = Rows.ToDictionary(r => r.PullRequest.Key);
        var progress = new Progress<PullRequestResult>(result =>
        {
            byKey[result.PullRequest.Key].Result = result;
            DoneCount++;
            ProgressText = $"{DoneCount} of {Rows.Count}";
        });
        IReadOnlyList<PullRequestResult> results;
        try
        {
            results = await _merger.RunAsync(Rows.Select(r => r.PullRequest), new MergePlan(IsApproving, IsMerging, Method, DeleteBranch), ((IProgress<PullRequestResult>)progress).Report, _run.Token).ConfigureAwait(true);
        }
        finally
        {
            _run.Dispose();
            _run = null;
        }

        foreach (var result in results)
        {
            byKey[result.PullRequest.Key].Result = result;
        }

        DoneCount = Rows.Count;
        ProgressText = Describe(results);
        IsRunning = false;
        IsFinished = true;
        if (!_isClosed)
        {
            _notifier.ShowInfo(ProgressText);
            _confirmed(this);
        }
    }

    private static string Describe(IReadOnlyList<PullRequestResult> results)
    {
        return string.Join(" · ", new[]
        {
            Count(PullRequestOutcome.Merged, "merged"), Count(PullRequestOutcome.Approved, "approved"),
            Count(PullRequestOutcome.Waiting, "waiting for someone else's review"), Count(PullRequestOutcome.Skipped, "not done: see why below"),
            Count(PullRequestOutcome.NotDone, "not tried"),
        }.OfType<string>());

        string? Count(PullRequestOutcome outcome, string text) => results.Count(r => r.Outcome == outcome) is > 0 and var n ? $"{n} {text}" : null;
    }

    /// <summary>The one in progress ends first: a half-done merge helps nobody.</summary>
    [RelayCommand]
    private void Stop()
    {
        if (_run is { } run)
        {
            IsStopping = true;
            run.Cancel();
        }
    }

    public void Dispose()
    {
        _isClosed = true;
        _run?.Cancel();
    }
}
