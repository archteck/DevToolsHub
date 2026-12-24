using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed class PrCheckSettings
{
    /// <summary>The checks left out, by name.</summary>
    public List<string> Skipped { get; set; } = [];

    public string? Configuration { get; set; }
}

[JsonSerializable(typeof(PrCheckSettings))]
internal sealed partial class PrCheckJsonContext : JsonSerializerContext;

/// <summary>A repository, solution or project to pick, shown by its path from the folder above it.</summary>
public sealed record PrChoice(string Path, string Name)
{
    public override string ToString() => Name;
}

public sealed class PrFindingViewModel(PrFinding finding, string root)
{
    public PrFinding Finding { get; } = finding;

    public string Title => Finding.Title;

    public string Detail => Finding.Detail;

    public bool HasDetail => Finding.Detail.Length > 0;

    public bool IsWarning => Finding.IsWarning;

    public string Place => Finding.File is not { } file ? string.Empty
        : (System.IO.Path.IsPathFullyQualified(file) ? FolderWalker.Relative(root, file) : file) + (Finding.Line is { } line ? ":" + line.ToString(CultureInfo.InvariantCulture) : string.Empty);

    public bool HasPlace => Finding.File is not null;

    public bool HasLink => Finding.Link is not null;

    /// <summary>NuGet packages can update it: a project sets its version.</summary>
    public bool CanUpdate => Finding.PackageId is not null;

    /// <summary>User secrets is where the value belongs while developing.</summary>
    public bool CanMoveToSecrets => Finding.SecretsProject is not null;

    /// <summary>Settings matrix can put it in the file, with an empty value.</summary>
    public bool CanAddSetting => Finding.SettingsFile is not null;
}

/// <summary>One check: whether it is wanted, and how it went.</summary>
public sealed partial class PrCheckRowViewModel(PrCheckKind kind, string title, string tip, bool isSelected, Action changed) : ObservableObject
{
    public PrCheckKind Kind { get; } = kind;

    public string Title { get; } = title;

    public string Tip { get; } = tip;

    [ObservableProperty]
    private bool _isSelected = isSelected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateClass), nameof(HasState), nameof(EmptyText))]
    private PrCheckState _state;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _durationText = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFindings))]
    private IReadOnlyList<PrFindingViewModel> _findings = [];

    [ObservableProperty]
    private string _output = string.Empty;

    /// <summary>The code changed after this ran: the result is about the code from before.</summary>
    [ObservableProperty]
    private bool _isStale;

    public bool HasFindings => Findings.Count > 0;

    public bool HasState => State != PrCheckState.Waiting;

    /// <summary>What shows in place of an empty list.</summary>
    public string EmptyText => State switch
    {
        PrCheckState.Waiting => "Press Check to start.",
        PrCheckState.Running => "Checking...",
        PrCheckState.NotRun => "Not checked. Output has what the command wrote, when it ran.",
        _ => "Nothing to fix here.",
    };

    public string StateText => State switch
    {
        PrCheckState.Running => "Checking",
        PrCheckState.Passed => "OK",
        PrCheckState.Warnings => "Warnings",
        PrCheckState.Failed => "To fix",
        PrCheckState.NotRun => "Not checked",
        _ => string.Empty,
    };

    public string StateClass => State switch
    {
        PrCheckState.Passed => "good",
        PrCheckState.Warnings => "warn",
        PrCheckState.Failed => "bad",
        _ => "info",
    };

    partial void OnIsSelectedChanged(bool value) => changed();

    public void Reset()
    {
        State = PrCheckState.Waiting;
        Summary = string.Empty;
        DurationText = string.Empty;
        Findings = [];
        Output = string.Empty;
        IsStale = false;
    }

    public void Show(PrCheckResult result, string root)
    {
        IsStale = false;
        State = result.State;
        Summary = result.Summary;
        DurationText = result.Duration < TimeSpan.FromSeconds(0.1) ? string.Empty
            : result.Duration.TotalMinutes >= 1 ? string.Create(CultureInfo.InvariantCulture, $"{(int)result.Duration.TotalMinutes} min {result.Duration.Seconds} s")
            : string.Create(CultureInfo.InvariantCulture, $"{result.Duration.TotalSeconds:0.0} s");
        Findings = [.. result.Findings.Select(f => new PrFindingViewModel(f, root))];
        Output = result.Output;
    }
}

/// <summary>One button that does to a repository what a pull request build would, and lists what is left to fix.</summary>
public sealed partial class PrCheckViewModel : FileWritingToolViewModel, IShowsTarget
{
    public const string SettingsId = "pr-check";
    private static readonly TimeSpan s_lineInterval = TimeSpan.FromMilliseconds(150);

    private readonly PrChecker _checker;
    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private readonly PrCheckSettings _settings;
    private readonly string? _secretsRoot;
    private readonly Dictionary<PrCheckKind, PrCheckResult> _results = [];
    private CancellationTokenSource? _run;
    private bool _closed;
    private string? _wanted;
    private PrChoice? _checkedTarget;

    // Where the format was fixed, for Undo, and what the checks said before it.
    private string? _formatted;
    private PrCheckReport? _beforeFormat;

    /// <param name="secretsRoot">The folder of the user secrets; the current user's by default.</param>
    public PrCheckViewModel(IToolHost host, PrChecker checker, Func<IReadOnlyList<CodeOpener>>? findEditors = null, string? secretsRoot = null)
        : base(host)
    {
        _checker = checker;
        _findEditors = findEditors ?? CodeOpener.Find;
        _secretsRoot = secretsRoot ?? SettingsMatrixViewModel.SecretsRoot();
        _settings = host.Settings.Load(SettingsId, PrCheckJsonContext.Default.PrCheckSettings) ?? new PrCheckSettings();
        _configuration = Configurations.FirstOrDefault(c => c == _settings.Configuration) ?? Configurations[0];
        Checks =
        [
            Row(PrCheckKind.Build, "Build", "dotnet build of the solution"),
            Row(PrCheckKind.Tests, "Tests", "dotnet test of the solution"),
            Row(PrCheckKind.Format, "Formatting", "dotnet format --verify-no-changes: compares the code with the .editorconfig, and changes nothing"),
            Row(PrCheckKind.Packages, "Vulnerable packages", "dotnet list package --vulnerable, with the packages that come with others"),
            Row(PrCheckKind.Secrets, "Forgotten secrets", "Passwords, keys and tokens in the configuration files that go in the pull request"),
            Row(PrCheckKind.UserSecrets, "Settings left in user secrets", "Settings the code reads that your user secrets have and no appsettings file does. An empty value in the file is enough."),
        ];
        _selected = Checks[0];
    }

    private PrCheckRowViewModel Row(PrCheckKind kind, string title, string tip) =>
        new(kind, title, tip, !_settings.Skipped.Contains(kind.ToString()), OnChoiceChanged);

    public IReadOnlyList<PrCheckRowViewModel> Checks { get; }

    public IReadOnlyList<string> Configurations { get; } = ["Debug", "Release"];

    public ObservableCollection<PrChoice> Repositories { get; } = [];

    public ObservableCollection<PrChoice> Targets { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanRun), nameof(CanUndoFormat))]
    private PrChoice? _repository;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FormatCommandText))]
    private PrChoice? _target;

    [ObservableProperty]
    private string _configuration;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanFixFormat), nameof(ShowsFormat))]
    private PrCheckRowViewModel _selected;

    [ObservableProperty]
    private bool _isRunning;

    /// <summary>The branch, and what isn't committed.</summary>
    [ObservableProperty]
    private string _workTreeText = string.Empty;

    [ObservableProperty]
    private string _verdict = string.Empty;

    [ObservableProperty]
    private string _verdictClass = "info";

    /// <summary>Files of the repository that the run itself changed (a test that writes a snapshot).</summary>
    [ObservableProperty]
    private string? _changedText;

    /// <summary>What the command in progress is writing.</summary>
    [ObservableProperty]
    private string _currentLine = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanFixFormat), nameof(ShowsFormat), nameof(FormatCommandText))]
    private bool _hasReport;

    /// <summary>What is left after dotnet format ran: it has no automatic fix for it.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanFixFormat), nameof(FormatHint))]
    private bool _isFormatLeft;

    /// <summary>For the solution that was checked, also when another one is picked now.</summary>
    public string FormatCommandText => $"dotnet format \"{(_checkedTarget ?? Target)?.Name}\"";

    /// <summary>The list has files to format.</summary>
    public bool ShowsFormat => HasReport && Selected is { Kind: PrCheckKind.Format, State: PrCheckState.Failed };

    /// <summary>The only thing here that changes the code, and only when this is pressed.</summary>
    public bool CanFixFormat => ShowsFormat && !IsFormatLeft;

    public string FormatHint => IsFormatLeft
        ? "dotnet format already ran: what is left has no automatic fix. Open each file and change it."
        : "Fix formatting runs dotnet format, which changes these files.";

    /// <summary>The files formatted last are of the repository that shows.</summary>
    public bool CanUndoFormat => CanUndo && Repository?.Path == _formatted;

    public bool HasRepositories => Repositories.Count > 0;

    public bool CanRun => IsIdle && Repository is not null && Checks.Any(c => c.IsSelected);

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsIdle))
        {
            OnPropertyChanged(nameof(CanRun));
        }
        else if (e.PropertyName == nameof(CanUndo))
        {
            OnPropertyChanged(nameof(CanUndoFormat));
        }
    }

    partial void OnConfigurationChanged(string value) => OnChoiceChanged();

    private void OnChoiceChanged()
    {
        _settings.Skipped = [.. Checks.Where(c => !c.IsSelected).Select(c => c.Kind.ToString())];
        _settings.Configuration = Configuration;
        Host.Settings.Save(SettingsId, _settings, PrCheckJsonContext.Default.PrCheckSettings);
        OnPropertyChanged(nameof(CanRun));
    }

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for repositories under {folder}...";
        var found = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(true);
        if (found.Count == 0 && FolderWalker.RepositoryOf(folder) is { } above)
        {
            found = [above];
        }

        var before = Repository?.Path;
        Repository = null;
        Repositories.Clear();
        foreach (var repository in found)
        {
            Repositories.Add(new PrChoice(repository, FolderWalker.Relative(folder, repository)));
        }

        OnPropertyChanged(nameof(HasRepositories));
        Summary = found.Count == 0 ? $"No git repository under {folder}." : "Pick a repository and press Check. It builds and tests the code as it is on disk; nothing is changed, committed or pushed.";
        before = _wanted ?? before;
        _wanted = null;
        Repository = Repositories.FirstOrDefault(r => Workspace.SamePath(r.Path, before)) ?? (Repositories.Count > 0 ? Repositories[0] : null);
    }

    /// <summary>Another tool sends the user here to check a repository it changed.</summary>
    public async Task ShowAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsRunning)
        {
            Host.Notifier.ShowInfo("A check is running: stop it, or pick the other repository when it ends.");
        }
        else if (Repositories.FirstOrDefault(r => Workspace.SamePath(r.Path, target.Folder)) is { } repository)
        {
            // What was checked before was the code from before.
            if (Repository == repository)
            {
                ClearResults();
            }

            Repository = repository;
        }
        else
        {
            // The first scan, still to come or in progress, picks it.
            _wanted = target.Folder;
            if (HasScanned && IsIdle)
            {
                await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
            }
        }
    }

    partial void OnRepositoryChanged(PrChoice? value) => Loading = LoadRepositoryAsync(value);

    /// <summary>The solutions and branch of the repository just picked being read; tests wait for it.</summary>
    internal Task Loading { get; private set; } = Task.CompletedTask;

    private async Task LoadRepositoryAsync(PrChoice? repository)
    {
        ClearResults();
        Target = null;
        Targets.Clear();
        WorkTreeText = string.Empty;
        if (repository is null)
        {
            return;
        }

        var targets = await Task.Run(() => PrChecker.Targets(repository.Path)).ConfigureAwait(true);
        if (Repository != repository)
        {
            return;
        }

        foreach (var target in targets)
        {
            Targets.Add(new PrChoice(target, FolderWalker.Relative(repository.Path, target)));
        }

        Target = Targets.Count > 0 ? Targets[0] : null;
        await ShowWorkTreeAsync(repository).ConfigureAwait(true);
    }

    private async Task ShowWorkTreeAsync(PrChoice repository)
    {
        var tree = await _checker.WorkTreeAsync(repository.Path).ConfigureAwait(true);
        if (Repository != repository)
        {
            return;
        }

        WorkTreeText = tree is null ? "git couldn't read this repository."
            : $"On {tree.Status.Branch}. " + (tree.Uncommitted.Count == 0 ? "Everything is committed."
                : $"{SolutionRowViewModel.Plural(tree.Uncommitted.Count, "file")} not committed: checked too, but only in the pull request once you commit {(tree.Uncommitted.Count == 1 ? "it" : "them")}.");
    }

    private void ClearResults()
    {
        foreach (var check in Checks)
        {
            check.Reset();
        }

        Verdict = string.Empty;
        ChangedText = null;
        HasReport = false;
        IsFormatLeft = false;
        _results.Clear();
        _checkedTarget = null;
        _beforeFormat = null;
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        if (!CanRun || Repository is not { } repository)
        {
            return;
        }

        // The solutions and the branch may still be on their way.
        IsBusy = true;
        IsRunning = true;
        await Loading.ConfigureAwait(true);
        ClearResults();
        if (_closed)
        {
            IsRunning = false;
            IsBusy = false;
            return;
        }

        var wanted = Checks.Where(c => c.IsSelected).Select(c => c.Kind).ToHashSet();
        Selected = Checks.First(c => c.IsSelected);
        _checkedTarget = Target;
        Verdict = "Checking...";
        VerdictClass = "info";
        _run = new CancellationTokenSource();

        // Results come from other threads: this brings them to this one.
        IProgress<PrCheckResult> onResult = new Progress<PrCheckResult>(r => ShowProgress(r, repository.Path));
        try
        {
            var reviewed = new ReviewedFindings(Host.Settings, SecretScanViewModel.ToolId);
            var request = new PrCheckRequest(repository.Path, Target?.Path, Configuration, wanted) { IsFine = f => reviewed.Since(ReviewedFindings.KeyOf(f)) is not null, SecretsRoot = _secretsRoot };
            var token = _run.Token;
            var onLine = LineReporter();
            var report = await Task.Run(() => _checker.RunAsync(request, onResult.Report, onLine, token), token).ConfigureAwait(true);
            foreach (var result in report.Results)
            {
                Show(result, repository.Path);
            }

            Finish(report);
            await ShowWorkTreeAsync(repository).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            Verdict = "Stopped: only a part was checked.";
            VerdictClass = "info";
            foreach (var check in Checks.Where(c => c.State == PrCheckState.Running))
            {
                check.Reset();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Verdict = "The check stopped: " + ex.Message;
            VerdictClass = "bad";
            Host.Notifier.ShowError(Verdict);
        }
        finally
        {
            _run.Dispose();
            _run = null;
            CurrentLine = string.Empty;
            IsRunning = false;
            IsBusy = false;
        }
    }

    /// <summary>Shows what a command writes as it writes it, a few times a second.</summary>
    private Action<string> LineReporter()
    {
        IProgress<string> onLine = new Progress<string>(l => CurrentLine = IsRunning ? l : string.Empty);
        var sinceLine = Stopwatch.StartNew();
        return line =>
        {
            if (sinceLine.Elapsed > s_lineInterval && !string.IsNullOrWhiteSpace(line))
            {
                sinceLine.Restart();
                onLine.Report(line.Trim());
            }
        };
    }

    // ---------------------------------------------------------------- fixing the formatting

    [RelayCommand]
    private async Task FixFormatAsync()
    {
        if (!CanFixFormat || !IsIdle || Repository is not { } repository || _checkedTarget is not { } target)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var files = Selected.Findings.Select(f => f.Finding.File).OfType<string>().ToList();
            if (!await ConfirmFormatAsync(repository, target, files).ConfigureAwait(true) || _closed)
            {
                return;
            }

            IsRunning = true;
            Verdict = "Formatting...";
            VerdictClass = "info";
            _run = new CancellationTokenSource();
            await FormatAsync(repository, target, files, _run.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Stopped before dotnet format started.
            ShowVerdict();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowVerdict();
            Host.Notifier.ShowError("Couldn't format: " + ex.Message);
        }
        finally
        {
            _run?.Dispose();
            _run = null;
            CurrentLine = string.Empty;
            IsRunning = false;
            IsBusy = false;
        }
    }

    private async Task<bool> ConfirmFormatAsync(PrChoice repository, PrChoice target, List<string> files)
    {
        var tree = await _checker.WorkTreeAsync(repository.Path).ConfigureAwait(true);
        var uncommitted = tree is null ? 0
            : files.Count(f => tree.Uncommitted.ContainsKey(Path.GetRelativePath(repository.Path, Path.GetFullPath(f, repository.Path)).Replace('\\', '/')));
        var mixed = tree is null ? " Git couldn't tell whether there are changes in them that aren't committed."
            : uncommitted == 0 ? $" {(files.Count == 1 ? "It has" : "They have")} no other changes waiting to be committed."
            : $" {(uncommitted == files.Count ? files.Count == 1 ? "It has" : "They all have" : uncommitted == 1 ? "1 of them has" : $"{uncommitted} of them have")} changes that aren't committed: git will show both together.";
        return await Host.Dialogs.ConfirmAsync($"Format {SolutionRowViewModel.Plural(files.Count, "file")}?",
            $"Runs dotnet format on {target.Name} in {repository.Name}, which changes the files in the list.{mixed} Nothing is committed, and Undo puts the files back while the tool is open.",
            "Fix formatting").ConfigureAwait(true);
    }

    private async Task FormatAsync(PrChoice repository, PrChoice target, List<string> files, CancellationToken cancellationToken)
    {
        var onLine = LineReporter();
        var fix = await Task.Run(() => _checker.FixFormatAsync(repository.Path, target.Path, files, onLine, cancellationToken), cancellationToken).ConfigureAwait(true);
        var before = new PrCheckReport([.. _results.Values], []);
        if (fix.Written is not null)
        {
            _formatted = repository.Path;
            LastWrite = fix.Written;
            OnPropertyChanged(nameof(CanUndoFormat));
            _beforeFormat = before;
            MarkStale();
        }

        var changed = fix.Written is null ? "No file changed." : $"{SolutionRowViewModel.Plural(fix.Written.Count, "file")} changed, and Undo puts {(fix.Written.Count == 1 ? "it" : "them")} back.";
        var format = Row(PrCheckKind.Format);
        if (fix.Stopped || !fix.Success)
        {
            format.Output = fix.Output;
            format.IsStale = fix.Written is not null;
            ShowVerdict();
            Host.Notifier.ShowError((fix.Stopped ? "Stopped. " : $"dotnet format failed: {fix.LastLine} ") + changed);
            return;
        }

        await CheckFormatAsync(repository, target, fix.Output + "\n\n", cancellationToken).ConfigureAwait(true);
        IsFormatLeft = format.State == PrCheckState.Failed;
        Host.Notifier.ShowInfo(IsFormatLeft ? $"{changed} What is left has no automatic fix." : $"Formatted. {changed}");
        await ShowWorkTreeAsync(repository).ConfigureAwait(true);
    }

    /// <summary>Only the formatting, again: the other results stay as they are.</summary>
    private async Task CheckFormatAsync(PrChoice repository, PrChoice target, string outputBefore, CancellationToken cancellationToken)
    {
        var format = Row(PrCheckKind.Format);
        format.State = PrCheckState.Running;
        format.Summary = "Checking the formatting again...";
        try
        {
            var request = new PrCheckRequest(repository.Path, target.Path, Configuration, new HashSet<PrCheckKind> { PrCheckKind.Format });
            var onLine = LineReporter();
            var report = await Task.Run(() => _checker.RunAsync(request, null, onLine, cancellationToken), cancellationToken).ConfigureAwait(true);
            foreach (var result in report.Results)
            {
                Show(result with { Output = outputBefore + result.Output }, repository.Path);
            }
        }
        catch (OperationCanceledException)
        {
            Show(new PrCheckResult(PrCheckKind.Format, PrCheckState.NotRun, "Stopped before the formatting was checked again.") { Output = outputBefore }, repository.Path);
        }

        OnPropertyChanged(nameof(ShowsFormat));
        OnPropertyChanged(nameof(CanFixFormat));
        ShowVerdict();
    }

    /// <summary>The build and the tests ran on the code from before.</summary>
    private void MarkStale()
    {
        foreach (var check in Checks.Where(c => c.Kind is PrCheckKind.Build or PrCheckKind.Tests && _results.ContainsKey(c.Kind)))
        {
            check.IsStale = true;
        }
    }

    /// <summary>The files are back: so is what the checks said about them, unless there was another check since.</summary>
    protected override async Task AfterUndoAsync()
    {
        if (LastWrite is not null || Repository is not { } repository)
        {
            return;
        }

        if (_beforeFormat is { } before)
        {
            _beforeFormat = null;
            IsFormatLeft = false;
            foreach (var result in before.Results)
            {
                Show(result, repository.Path);
            }

            OnPropertyChanged(nameof(ShowsFormat));
            OnPropertyChanged(nameof(CanFixFormat));
            ShowVerdict();
        }
        else
        {
            ClearResults();
        }

        await ShowWorkTreeAsync(repository).ConfigureAwait(true);
    }

    // ---------------------------------------------------------------- the tools that fix the rest

    [RelayCommand]
    private Task UpdatePackageAsync(PrFindingViewModel? finding) =>
        finding?.Finding.PackageId is { } id && Repository is { } repository
            ? Host.Tools.OpenAsync(new ToolTarget("nuget-packages", repository.Path, id)) : Task.CompletedTask;

    [RelayCommand]
    private Task OpenSecretsAsync(PrFindingViewModel? finding) =>
        finding?.Finding.SecretsProject is { } project && Repository is { } repository
            ? Host.Tools.OpenAsync(new ToolTarget("user-secrets", repository.Path, project)) : Task.CompletedTask;

    [RelayCommand]
    private Task AddSettingAsync(PrFindingViewModel? finding) =>
        finding?.Finding is { SettingsFile: { } file, Title: var key } && Repository is { } repository
            ? Host.Tools.OpenAsync(new ToolTarget("settings-matrix", repository.Path, file, key)) : Task.CompletedTask;

    // ---------------------------------------------------------------- results

    private void Show(PrCheckResult result, string root)
    {
        _results[result.Kind] = result;
        Row(result.Kind).Show(result, root);
    }

    private PrCheckRowViewModel Row(PrCheckKind kind) => Checks.First(c => c.Kind == kind);

    private void ShowProgress(PrCheckResult result, string root)
    {
        // A report that arrives after the end has nothing new.
        if (!IsRunning || _run is null || _run.IsCancellationRequested || HasReport)
        {
            return;
        }

        Row(result.Kind).Show(result, root);
    }

    /// <summary>What the results say together. Returns the check to look at first.</summary>
    private PrCheckRowViewModel? ShowVerdict()
    {
        var results = _results.Values.OrderBy(r => r.Kind).ToList();
        var toFix = results.Where(r => r.State == PrCheckState.Failed).Select(r => Row(r.Kind)).ToList();
        var notRun = results.Where(r => r.State == PrCheckState.NotRun).Select(r => Row(r.Kind)).ToList();
        var stale = Checks.Where(c => c.IsStale).ToList();
        var left = Checks.Where(c => !c.IsSelected && !_results.ContainsKey(c.Kind)).ToList();
        var missing = notRun.Count > 0 ? $" Not checked: {Names(notRun)}." : string.Empty;
        (Verdict, VerdictClass) = toFix.Count > 0 ? ($"To fix before the pull request: {Names(toFix)}." + missing, "bad")
            : notRun.Count > 0 ? ("Nothing to fix in what was checked." + missing, "warn")
            : stale.Count > 0 ? ($"Nothing to fix, but {Names(stale)} ran on the code from before: press Check once more.", "warn")
            : left.Count > 0 ? ($"Nothing to fix. You left out: {Names(left)}.", "good")
            : PrChecker.IsReady(results) ? ("Ready for the pull request.", "good")
            : ("Nothing was checked.", "info");
        return toFix.Concat(notRun).FirstOrDefault();
    }

    private void Finish(PrCheckReport report)
    {
        var first = ShowVerdict();
        ChangedText = report.ChangedFiles.Count == 0 ? null
            : $"{SolutionRowViewModel.Plural(report.ChangedFiles.Count, "file")} of the repository changed while this ran, usually written by a test or by the build. Look before you commit: "
              + string.Join(", ", report.ChangedFiles.Take(5)) + (report.ChangedFiles.Count > 5 ? "..." : ".");
        HasReport = true;
        Selected = first ?? Selected;
        Host.Notifier.ShowInfo(Verdict);
    }

    private static string Names(IEnumerable<PrCheckRowViewModel> checks) =>
        string.Join(", ", checks.Select(c => c.Title.ToLowerInvariant()));

    [RelayCommand]
    private void Stop() => _run?.Cancel();

    /// <summary>What is left to fix, as text for a task or a message. Secrets are masked here too.</summary>
    [RelayCommand]
    private async Task CopyReportAsync()
    {
        if (!HasReport || Repository is not { } repository)
        {
            return;
        }

        var text = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"{repository.Name}: {Verdict}");
        foreach (var check in Checks.Where(c => c.HasState))
        {
            text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"{check.Title}: {check.StateText}. {check.Summary}");
            foreach (var finding in check.Findings)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"- {(finding.HasPlace ? finding.Place + " " : string.Empty)}{finding.Title}{(finding.HasDetail ? ": " + finding.Detail.ReplaceLineEndings(" ") : string.Empty)}");
            }
        }

        await Host.Clipboard.SetTextAsync(text.ToString()).ConfigureAwait(true);
        Host.Notifier.ShowInfo("Copied what was checked and what is left to fix.");
    }

    /// <summary>Opens the finding's file at its line, in the editor picked in Stack trace or the first one found, or its web page.</summary>
    [RelayCommand]
    private async Task OpenFindingAsync(PrFindingViewModel? finding)
    {
        if (finding?.Finding is not { } item || (item.File ?? item.Link) is not { } path)
        {
            return;
        }

        if (item.File is { } file && File.Exists(file))
        {
            var editors = await Task.Run(_findEditors).ConfigureAwait(true);
            var wanted = Host.Settings.Load(StackTraceViewModel.SettingsId, StackTraceJsonContext.Default.StackTraceToolSettings)?.Editor;
            var editor = editors.FirstOrDefault(e => e.Name == wanted) ?? (wanted is null && editors.Count > 0 ? editors[0] : null);
            if (editor?.Open(file, item.Line ?? 1) == true)
            {
                return;
            }
        }

        if (!await Host.Dialogs.OpenInSystemAsync(path).ConfigureAwait(true))
        {
            Host.Notifier.ShowError($"Couldn't open {path}.");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closed = true;
            _run?.Cancel();
        }

        base.Dispose(disposing);
    }
}
