using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>An upgrade in progress: every branch with its state, and what to do about the one that failed.</summary>
public sealed partial class MassUpgradeRunViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan s_lineInterval = TimeSpan.FromMilliseconds(200);

    private readonly IToolHost _host;
    private readonly MassUpgrade _upgrade;
    private readonly MassUpgradeRunner _runner;
    private readonly UpgradeFeeds _feeds;
    private readonly Dictionary<UpgradeJob, UpgradeJobRow> _rows;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private CancellationTokenSource? _run;
    private CancellationTokenSource? _reading;
    private bool _isClosed;

    internal MassUpgradeRunViewModel(IToolHost host, MassUpgrade upgrade, MassUpgradeRunner runner, UpgradeFeeds feeds)
    {
        _host = host;
        _upgrade = upgrade;
        _runner = runner;
        _feeds = feeds;
        Rows = [.. upgrade.Jobs.Select((j, i) => new UpgradeJobRow(j) { IsFirst = i == 0 || upgrade.Jobs[i - 1].Repository != j.Repository })];
        _rows = Rows.ToDictionary(r => r.Job);
        runner.Changed = job => Post(() => OnJobChanged(job));
        runner.Line = LineReporter();
        Verdict = upgrade.IsOver ? DoneText() : upgrade.Jobs.Exists(j => j.State != UpgradeJobState.Waiting) ? "It stopped before the end. Go on when you are ready: what was done isn't done again." : string.Empty;
        _selected = Rows.FirstOrDefault(r => r.IsFailed) ?? Rows.FirstOrDefault(r => !r.Job.IsOver) ?? (Rows.Count > 0 ? Rows[0] : null);
        ShowSelected();
    }

    public MassUpgrade Upgrade => _upgrade;

    public IReadOnlyList<UpgradeJobRow> Rows { get; }

    public string Title => $"To .NET {_upgrade.Target}, in {_upgrade.Prefix}/...";

    public string Folder => _upgrade.Root;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanContinue), nameof(CanAct), nameof(CanCheckBefore), nameof(CanClose), nameof(ShowsLine))]
    private bool _isRunning;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanStop))]
    private bool _isStopping;

    /// <summary>How the last run ended.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasVerdict))]
    private string _verdict = string.Empty;

    public bool HasVerdict => Verdict.Length > 0;

    /// <summary>What a command is writing now.</summary>
    [ObservableProperty]
    private string _currentLine = string.Empty;

    [ObservableProperty]
    private UpgradeJobRow? _selected;

    public int DoneCount => Rows.Count(r => r.Job.IsOver);

    public string ProgressText
    {
        get
        {
            var opened = Rows.Count(r => r.Job.State == UpgradeJobState.PullRequest);
            var failed = Rows.Count(r => r.IsFailed);
            return $"{DoneCount} of {SolutionRowViewModel.Plural(Rows.Count, "branch", "branches")} done · {SolutionRowViewModel.Plural(opened, "pull request")}" + (failed > 0 ? $" · {failed} {(failed == 1 ? "needs" : "need")} you" : string.Empty);
        }
    }

    public bool CanStop => IsRunning && !IsStopping;

    public bool CanContinue => !IsRunning && _upgrade.Jobs.Exists(j => j.State == UpgradeJobState.Waiting);

    public bool HasFailed => Rows.Any(r => r.IsFailed);

    public string ContinueText => HasFailed ? "Go on with the others" : _upgrade.Jobs.Exists(j => j.State != UpgradeJobState.Waiting) ? "Continue" : "Start";

    public bool CanClose => !IsRunning;

    // ---------------------------------------------------------------- running

    [RelayCommand]
    public Task ContinueAsync() => IsRunning || !CanContinue ? Task.CompletedTask : BusyAsync(async token =>
    {
        Verdict = string.Empty;
        var end = await Task.Run(() => _runner.RunAsync(_upgrade, token), CancellationToken.None).ConfigureAwait(true);
        if (_isClosed)
        {
            return;
        }

        var failed = Rows.LastOrDefault(r => r.IsFailed);
        Verdict = end switch
        {
            UpgradeEnd.Stopped => "Stopped. Go on whenever you want, also after closing the app.",
            UpgradeEnd.AfterFirst => "The first repository is done, and nothing else was started. Look at its pull requests, then continue.",
            UpgradeEnd.CannotGoOn => "It can't go on: the next branches would fail the same way.",
            UpgradeEnd.NeedsUser => _upgrade.Jobs.Exists(j => j.State == UpgradeJobState.Waiting) ? "It stopped here. Correct it in its folder and try again, or leave it out: the others go on after that."
                : $"The others are done. {SolutionRowViewModel.Plural(Rows.Count(r => r.IsFailed), "branch needs", "branches need")} you.",
            _ => DoneText(),
        };
        if (end is UpgradeEnd.NeedsUser or UpgradeEnd.CannotGoOn && failed is not null)
        {
            Selected = end == UpgradeEnd.CannotGoOn || !_upgrade.GoesOnAfterErrors ? failed : Rows.First(r => r.IsFailed);
        }

        if (end != UpgradeEnd.Stopped)
        {
            _host.Notifier.ShowInfo(end == UpgradeEnd.Finished ? DoneText() : $"The .NET upgrade is waiting for you: {ProgressText}.");
        }
    });

    private string DoneText()
    {
        var opened = Rows.Count(r => r.Job.State == UpgradeJobState.PullRequest);
        var left = Rows.Count(r => r.Job.State == UpgradeJobState.Skipped);
        var untested = Rows.Count(r => r.Job is { State: UpgradeJobState.PullRequest, HasTests: false });
        return $"Done: {SolutionRowViewModel.Plural(opened, "pull request")} opened" + (left > 0 ? $", {SolutionRowViewModel.Plural(left, "branch", "branches")} left out" : string.Empty) + "."
            + (untested > 0 ? $" {untested} of them without tests: only the build says they work." : string.Empty);
    }

    private async Task BusyAsync(Func<CancellationToken, Task> work)
    {
        using var run = new CancellationTokenSource();
        _run = run;
        IsRunning = true;
        try
        {
            await work(run.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The notes couldn't be written: a full disk, or a folder that is gone.
            Verdict = $"It can't go on: {ex.Message}";
        }
        finally
        {
            _run = null;
            CurrentLine = string.Empty;
            (IsRunning, IsStopping) = (false, false);
            RefreshAll();
        }
    }

    [RelayCommand]
    public void Stop()
    {
        if (CanStop)
        {
            IsStopping = true;
            _run?.Cancel();
        }
    }

    private void OnJobChanged(UpgradeJob job)
    {
        if (_isClosed)
        {
            return;
        }

        var row = _rows[job];
        row.Refresh();
        if (job.State == UpgradeJobState.Working && Selected?.Job.IsOver == true)
        {
            // Follows the work, unless the user is looking at something that needs them.
            Selected = row;
        }

        if (row == Selected)
        {
            ShowSelected();
        }

        RefreshAll();
    }

    private void RefreshAll()
    {
        OnPropertyChanged(nameof(DoneCount));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(CanContinue));
        OnPropertyChanged(nameof(HasFailed));
        OnPropertyChanged(nameof(ContinueText));
        RefreshActions();
    }

    /// <summary>Shows what a command writes as it writes it, a few times a second.</summary>
    private Action<string> LineReporter()
    {
        var sinceLine = Stopwatch.StartNew();
        return line =>
        {
            if (sinceLine.Elapsed > s_lineInterval && !string.IsNullOrWhiteSpace(line))
            {
                sinceLine.Restart();
                Post(() => CurrentLine = IsRunning ? line.Trim() : string.Empty);
            }
        };
    }

    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    // ---------------------------------------------------------------- the selected one

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFindings))]
    private IReadOnlyList<PrFindingViewModel> _findings = [];

    public bool HasFindings => Findings.Count > 0;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasChanges), nameof(ChangesTitle))]
    private IReadOnlyList<FileChangeRowViewModel> _changes = [];

    [ObservableProperty]
    private FileChangeRowViewModel? _selectedChange;

    public bool HasChanges => Changes.Count > 0;

    public string ChangesTitle => HasChanges ? $"Changes ({Changes.Count})" : "Changes";

    /// <summary>What a question about the selected branch found out.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = string.Empty;

    public bool HasNote => Note.Length > 0;

    public string EmptyFindings => Selected?.Job.State switch
    {
        UpgradeJobState.Failed => "Nothing more is known about it here. The output may say more, and trying again shows it from the start.",
        UpgradeJobState.PullRequest => "It is in a pull request. Nothing to correct.",
        UpgradeJobState.Working => "Nothing went wrong so far.",
        UpgradeJobState.Skipped => "Left out. Its folder stays until you delete the upgrade.",
        UpgradeJobState.NothingToDo => "There was nothing to change.",
        _ => "Its turn didn't come yet.",
    };

    /// <summary>The user can decide about the selected one. Also while another is being built.</summary>
    public bool CanAct => Selected?.IsFailed == true;

    public bool ShowsLine => IsRunning && Selected?.Job.State == UpgradeJobState.Working;

    public bool CanLeaveOut => Selected?.Job.State is UpgradeJobState.Failed or UpgradeJobState.Waiting;

    public bool CanStartOver => CanAct && Selected!.Job.PushedCommit is null && (Selected.Job.IsPrepared || HasFolder);

    /// <summary>It builds too, so it waits for the others.</summary>
    public bool CanCheckBefore => CanAct && !IsRunning && Selected!.Job.UpgradeCommit is not null;

    public bool CanApplyFix => CanAct && MassUpgradeRunner.FixFor(_upgrade, Selected!.Job) is not null;

    public string ApplyFixText => CanApplyFix ? $"Use the correction of {MassUpgradeRunner.FixFor(_upgrade, Selected!.Job)!.Branch}" : string.Empty;

    public bool CanSignIn => CanAct && _feeds.NeedSignIn.Count > 0;

    public bool HasFolder => Selected is { } row && Directory.Exists(_upgrade.FolderOf(row.Job));

    public bool HasPullRequest => Selected?.Job.PullRequestUrl is not null;

    partial void OnSelectedChanged(UpgradeJobRow? value)
    {
        Note = string.Empty;
        ShowSelected();
    }

    private void RefreshActions()
    {
        foreach (var name in (string[])[nameof(EmptyFindings), nameof(CanAct), nameof(ShowsLine), nameof(CanLeaveOut), nameof(CanStartOver), nameof(CanCheckBefore), nameof(CanApplyFix), nameof(ApplyFixText), nameof(CanSignIn), nameof(HasFolder), nameof(HasPullRequest)])
        {
            OnPropertyChanged(name);
        }
    }

    private async void ShowSelected()
    {
        var job = Selected?.Job;
        var folder = job is null ? string.Empty : _upgrade.FolderOf(job);
        var failure = job is null ? null : _runner.FailureOf(job);
        Findings = job?.State == UpgradeJobState.Failed && failure is not null ? [.. failure.Findings.Select(f => new PrFindingViewModel(f, folder))] : [];
        Output = job?.State == UpgradeJobState.Failed ? failure?.Output ?? string.Empty : string.Empty;
        RefreshActions();

        _reading?.Cancel();
        _reading?.Dispose();
        _reading = null;
        if (job?.State != UpgradeJobState.Failed)
        {
            Changes = [];
            return;
        }

        var reading = _reading = new CancellationTokenSource();
        try
        {
            var changes = await Task.Run(() => _runner.ChangesAsync(_upgrade, job, reading.Token), reading.Token).ConfigureAwait(true);
            if (_reading == reading)
            {
                var keep = SelectedChange?.Change.Path;
                Changes = [.. changes.Select(c => new FileChangeRowViewModel(c, folder))];
                SelectedChange = Changes.FirstOrDefault(c => c.Change.Path == keep) ?? (Changes.Count > 0 ? Changes[0] : null);
            }
        }
        catch (OperationCanceledException)
        {
            // Another one was selected.
        }
    }

    // ---------------------------------------------------------------- what the user decides

    [RelayCommand]
    private Task RetryAsync() => Decide(CanAct, job => _runner.Retry(_upgrade, job));

    [RelayCommand]
    private Task SkipBranchAsync() => Decide(CanLeaveOut, job => _runner.Skip(_upgrade, job));

    [RelayCommand]
    private Task SkipRepositoryAsync() => Decide(CanLeaveOut, job =>
    {
        foreach (var other in _upgrade.Jobs.Where(j => j.Repository == job.Repository && j.State is UpgradeJobState.Failed or UpgradeJobState.Waiting).ToList())
        {
            _runner.Skip(_upgrade, other);
        }
    });

    /// <summary>Notes the decision and goes on with the others, unless it is running or never started.</summary>
    private Task Decide(bool isAllowed, Action<UpgradeJob> decide)
    {
        if (!isAllowed || Selected is not { } row)
        {
            return Task.CompletedTask;
        }

        var goesOn = row.IsFailed && !IsRunning;
        try
        {
            decide(row.Job);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _host.Notifier.ShowError(ex.Message);
            return Task.CompletedTask;
        }

        RefreshAll();
        if (_upgrade.IsOver)
        {
            Verdict = DoneText();
        }

        return goesOn && CanContinue ? ContinueAsync() : Task.CompletedTask;
    }

    [RelayCommand]
    private async Task StartOverAsync()
    {
        if (!CanStartOver || Selected is not { } row || !await _host.Dialogs.ConfirmAsync($"Start {row.Job.Branch} over?",
                $"What you changed in its folder is lost, and the branch is upgraded again from what is on GitHub now.\n\n{_upgrade.FolderOf(row.Job)}", "Start over").ConfigureAwait(true) || !CanStartOver)
        {
            return;
        }

        try
        {
            await Task.Run(() => _runner.StartOverAsync(_upgrade, row.Job)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _host.Notifier.ShowError($"Its folder couldn't be deleted. Close what has it open and try again. {ex.Message}");
            return;
        }

        if (!IsRunning)
        {
            await ContinueAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Whether the branch already failed without the upgrade.</summary>
    [RelayCommand]
    private Task CheckBeforeAsync() => !CanCheckBefore || Selected is not { } row ? Task.CompletedTask : BusyAsync(async token =>
    {
        Note = $"Building {row.Job.Branch} as it is on GitHub, without the upgrade...";
        try
        {
            var before = await Task.Run(() => _runner.CheckBeforeAsync(_upgrade, row.Job, cancellationToken: token), CancellationToken.None).ConfigureAwait(true);
            if (Selected == row)
            {
                Note = before is null ? $"Without the upgrade, {row.Job.Branch} builds and passes its tests: the new version broke it."
                    : $"It failed before too, so it may not be the upgrade. Without it: {before.Message}{(before.Findings.Count > 0 ? $" {before.Findings[0].Title}: {before.Findings[0].Detail}" : string.Empty)}";
            }
        }
        catch (OperationCanceledException)
        {
            Note = string.Empty;
        }
    });

    [RelayCommand]
    private async Task ApplyFixAsync()
    {
        if (!CanApplyFix || Selected is not { } row || MassUpgradeRunner.FixFor(_upgrade, row.Job) is not { } from)
        {
            return;
        }

        if (await Task.Run(() => _runner.ApplyFixAsync(_upgrade, from, row.Job)).ConfigureAwait(true) is { } reason)
        {
            Note = $"The correction of {from.Branch} wasn't used: {reason}. Nothing changed.";
            return;
        }

        await RetryAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (!CanSignIn)
        {
            return;
        }

        Note = "Signing in... A browser window may open; otherwise follow what shows here.";
        var failed = await _feeds.SignInAsync(line => Post(() => Note = line), CancellationToken.None).ConfigureAwait(true);
        if (failed.Count > 0)
        {
            Note = $"Signing in to {string.Join(", ", failed)} didn't work. Try dotnet restore --interactive in its folder.";
            return;
        }

        Note = string.Empty;
        await RetryAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private Task OpenFolderAsync() => Selected is { } row ? OpenAsync(_upgrade.FolderOf(row.Job)) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenRepositoryAsync() => Selected is { } row ? OpenAsync("https://github.com/" + row.Repository) : Task.CompletedTask;

    /// <summary>The pull request of a row, or of the selected one.</summary>
    [RelayCommand]
    private Task OpenPullRequestAsync(UpgradeJobRow? row) => (row ?? Selected)?.Job.PullRequestUrl is { } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? OpenAsync(url) : Task.CompletedTask;

    private async Task OpenAsync(string path)
    {
        if (!await _host.Dialogs.OpenInSystemAsync(path).ConfigureAwait(true))
        {
            _host.Notifier.ShowError($"Couldn't open {path}.");
        }
    }

    [RelayCommand]
    private Task OpenFindingAsync(PrFindingViewModel? finding) => finding?.Finding is { File: { } file } item && Selected is { } row
        ? CodeEditors.OpenAtLineAsync(_host, Path.GetFullPath(file, _upgrade.FolderOf(row.Job)), item.Line ?? 1, CodeOpener.Find) : Task.CompletedTask;

    public void Dispose()
    {
        _isClosed = true;
        _runner.Changed = null;
        _runner.Line = null;
        _run?.Cancel();
        _reading?.Cancel();
        _reading?.Dispose();
        _reading = null;
    }
}
