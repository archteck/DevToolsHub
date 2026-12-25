using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A branch in the confirmation, and then what became of it.</summary>
public sealed partial class BranchRunRow(MergedBranchRow row) : ObservableObject
{
    public MergedBranch Branch => row.Branch;

    public string Title => row.Name;

    public string Info { get; } = $"{row.Repository} · {row.PullRequestText}, merged {row.Age}" + (row.IsDone ? string.Empty : $", and not into the main branch");

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasResult), nameof(ResultText), nameof(IsDeleted), nameof(IsKept))]
    private CleanResult? _result;

    public bool HasResult => Result is not null;

    public string ResultText => Result?.Text ?? string.Empty;

    public bool IsDeleted => Result is { Outcome: CleanOutcome.Deleted };

    public bool IsKept => Result is { Outcome: CleanOutcome.Kept };
}

/// <summary>Deletes the picked branches on GitHub: the question first, then what happens to each.</summary>
public sealed partial class CheckupBranchRunViewModel(IReadOnlyList<MergedBranchRow> rows, BranchCleaner cleaner, INotifier notifier) : ObservableObject, IDisposable
{
    private readonly string _title = $"Delete {SolutionRowViewModel.Plural(rows.Count, "branch", "branches")} in {SolutionRowViewModel.Plural(rows.Select(r => r.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "repository", "repositories")}";
    private CancellationTokenSource? _run;
    private bool _isClosed;

    public IReadOnlyList<BranchRunRow> Rows { get; } = [.. rows.Select(r => new BranchRunRow(r))];

    public string Title => IsAsking ? _title + "?" : _title;

    public string GoText { get; } = "Delete " + SolutionRowViewModel.Plural(rows.Count, "branch", "branches");

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAsking), nameof(Title))]
    private bool _isRunning;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsAsking), nameof(Title))]
    private bool _isFinished;

    public bool IsAsking => !IsRunning && !IsFinished;

    [ObservableProperty]
    private int _doneCount;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private bool _isStopping;

    public IReadOnlySet<string> Deleted => Rows.Where(r => r.IsDeleted).Select(r => r.Branch.Key).ToHashSet(StringComparer.Ordinal);

    [RelayCommand]
    private async Task GoAsync()
    {
        if (!IsAsking)
        {
            return;
        }

        IsRunning = true;
        ProgressText = $"0 of {Rows.Count}";
        _run = new CancellationTokenSource();
        var byKey = Rows.ToDictionary(r => r.Branch.Key, StringComparer.Ordinal);
        var progress = new Progress<CleanResult>(result =>
        {
            byKey[result.Branch.Key].Result = result;
            if (IsRunning)
            {
                DoneCount++;
                ProgressText = $"{DoneCount} of {Rows.Count}";
            }
        });
        IReadOnlyList<CleanResult> results;
        try
        {
            results = await cleaner.RunAsync(Rows.Select(r => r.Branch), ((IProgress<CleanResult>)progress).Report, _run.Token).ConfigureAwait(true);
        }
        finally
        {
            _run.Dispose();
            _run = null;
        }

        foreach (var result in results)
        {
            byKey[result.Branch.Key].Result = result;
        }

        IsRunning = false;
        IsFinished = true;
        DoneCount = Rows.Count;
        ProgressText = string.Join(" · ", new[] { Count(CleanOutcome.Deleted, "deleted"), Count(CleanOutcome.Kept, "kept: see why below"), Count(CleanOutcome.NotDone, "not tried") }.OfType<string>());
        if (!_isClosed)
        {
            notifier.ShowInfo(ProgressText);
        }

        string? Count(CleanOutcome outcome, string text) => results.Count(r => r.Outcome == outcome) is > 0 and var n ? $"{n} {text}" : null;
    }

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
