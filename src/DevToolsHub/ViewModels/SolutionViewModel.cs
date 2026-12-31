using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Collector.Core.Services;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;

namespace DevToolsHub.ViewModels;

/// <summary>A solution of the workspace, to pick.</summary>
public sealed record SolutionChoice(string Path, string Name, string Folder);

/// <summary>A check on the left of the page, with how many things it found. The first one stands for all of them.</summary>
public sealed partial class SolutionCheckRow(SolutionCheck? check, ToolItemViewModel? tool) : ObservableObject
{
    public SolutionCheck? Check { get; } = check;

    public ToolItemViewModel? Tool { get; } = tool;

    public string Title { get; } = tool?.Title ?? "Everything";

    public bool HasIcon => Tool is not null;

    /// <summary>When it ran, or why there is nothing.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = string.Empty;

    [ObservableProperty]
    private string _countText = string.Empty;

    [ObservableProperty]
    private bool _isReading;

    /// <summary>Some of it is to fix, not only to look at.</summary>
    [ObservableProperty]
    private bool _isBad;

    [ObservableProperty]
    private bool _isWarn;

    /// <summary>It was read whole, and there is nothing.</summary>
    [ObservableProperty]
    private bool _isGood;

    public bool HasNote => Note.Length > 0;
}

/// <summary>A project on the left of the page; the first one stands for all of them.</summary>
public sealed partial class SolutionProjectRow(string? path, string name) : ObservableObject
{
    public string? Path { get; } = path;

    public string Name { get; } = name;

    [ObservableProperty]
    private string _countText = string.Empty;
}

/// <summary>What the list on the right has: titles, things to look at, and how many more there are.</summary>
public abstract class SolutionEntry : ObservableObject
{
    public virtual bool IsSelectable => false;
}

public sealed class SolutionHeading(string title, string text) : SolutionEntry
{
    public string Title { get; } = title;

    public string Text { get; } = text;
}

public sealed class SolutionMore(SolutionCheckRow check, int count) : SolutionEntry
{
    public SolutionCheckRow Check { get; } = check;

    public string Text { get; } = $"{count} more in {check.Title}";
}

public sealed partial class SolutionFindingRow(SolutionFinding finding, SolutionCheckRow check, DateOnly? fineSince) : SolutionEntry
{
    public override bool IsSelectable => true;

    public SolutionFinding Finding { get; } = finding;

    public SolutionCheckRow Check { get; } = check;

    public string Title => Finding.Title;

    public string Detail => Finding.Detail;

    public string Why => Finding.Why;

    public bool CanOpenCode => Finding.File is not null;

    public string PlaceText => Finding.File is { } file ? $"{Path.GetFileName(file)}:{Finding.Line}" : string.Empty;

    public string OpenText { get; } = $"Open in {check.Title}";

    public bool IsFine { get; } = fineSince is not null;

    public bool CanMark => Finding.ReviewKey is not null && !IsFine;

    public string FineText { get; } = fineSince is { } day ? $"You marked it as fine on {day.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}. It shows again if it changes." : string.Empty;

    /// <summary>The row shows why, and what can be done.</summary>
    [ObservableProperty]
    private bool _isOpen;
}

/// <summary>
/// One solution, with what the tools find in it, worst first. Each finding opens in its own tool, which stays as it is: this
/// page only puts them together. It reads files and git, and goes nowhere on the network.
/// </summary>
public sealed partial class SolutionViewModel : ObservableObject, IDisposable
{
    /// <summary>How many of each check show while all of them do: one with hundreds would hide the rest.</summary>
    private const int MostOfEach = 5;

    private static readonly (SolutionCheck Check, string ToolId)[] s_tools =
    [
        (SolutionCheck.Migrations, "ef-migrations"), (SolutionCheck.Secrets, SecretScanViewModel.ToolId), (SolutionCheck.Packages, SettingsStore.ModuleId),
        (SolutionCheck.Injection, InjectionCheckViewModel.ToolId), (SolutionCheck.Endpoints, EndpointMapViewModel.ToolId), (SolutionCheck.Settings, "settings-matrix"),
        (SolutionCheck.Tests, "test-coverage"), (SolutionCheck.Support, "project-inventory"),
    ];

    private readonly IWorkspace _workspace;
    private readonly ISettingsStore _settings;
    private readonly IGitRunner _git;
    private readonly SolutionReader _reader;
    private readonly TimeProvider _clock;
    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private readonly Action<string?> _save;
    private readonly Dictionary<SolutionCheck, SolutionCheckResult> _results = [];
    private readonly Dictionary<SolutionCheck, ReviewedFindings> _reviewed = [];
    private IReadOnlyList<ToolItemViewModel> _tools = [];
    private SolutionProjects? _solution;
    private CancellationTokenSource? _reading;
    private CancellationTokenSource? _looking;
    private DateTimeOffset _readAt;
    private string? _stamp;
    private bool _filling;

    /// <param name="save">Keeps the solution for the next time the app opens.</param>
    public SolutionViewModel(IWorkspace workspace, ISettingsStore settings, string? solution, Action<string?> save, IGitRunner? git = null, SolutionReader? reader = null, TimeProvider? clock = null,
        Func<IReadOnlyList<CodeOpener>>? findEditors = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _settings = settings;
        _save = save;
        _git = git ?? new GitRunner();
        _clock = clock ?? TimeProvider.System;
        _reader = reader ?? new SolutionReader(_git, _clock, SettingsMatrixViewModel.SecretsRoot());
        _findEditors = findEditors ?? CodeOpener.Find;
        _path = string.IsNullOrWhiteSpace(solution) ? null : solution;
    }

    /// <summary>The host of the app: to open the tools, the editor and the file dialog.</summary>
    public IToolHost? Host { get; set; }

    public ObservableCollection<SolutionCheckRow> Checks { get; } = [];

    public ObservableCollection<SolutionProjectRow> Projects { get; } = [];

    public ObservableCollection<SolutionEntry> Entries { get; } = [];

    /// <summary>The solutions of the workspace, to pick one.</summary>
    public ObservableCollection<SolutionChoice> Choices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(HasSolution), nameof(SideText), nameof(SideTip), nameof(ShowsChoices))]
    private string? _path;

    public bool HasSolution => Path is not null;

    public string Name => Path is null ? string.Empty : System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>For the side bar.</summary>
    public string SideText => Path is null ? "Open a solution..." : System.IO.Path.GetFileName(Path);

    public string SideTip => Path is null ? "One solution with what the tools find in it: migrations, secrets, packages, dependency injection, endpoints, settings, tests and support"
        : $"{Path}\nWhat the tools find in this solution, worst first";

    /// <summary>Another solution is being picked.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsChoices))]
    private bool _isChoosing;

    public bool ShowsChoices => IsChoosing || Path is null;

    [ObservableProperty]
    private bool _isLooking;

    [ObservableProperty]
    private string _choicesText = string.Empty;

    [ObservableProperty]
    private string _choiceFilter = string.Empty;

    private IReadOnlyList<SolutionChoice> _found = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasBranch))]
    private string _branch = string.Empty;

    public bool HasBranch => Branch.Length > 0;

    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>What the solution lists and isn't there, or why it couldn't be read.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string _problem = string.Empty;

    public bool HasProblem => Problem.Length > 0;

    [ObservableProperty]
    private bool _isReading;

    [ObservableProperty]
    private SolutionCheckRow? _selectedCheck;

    [ObservableProperty]
    private SolutionProjectRow? _selectedProject;

    [ObservableProperty]
    private SolutionEntry? _selected;

    /// <summary>Shows the ones marked as fine, and only those.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FineText))]
    private bool _showsFine;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFine), nameof(FineText))]
    private int _fineCount;

    public bool HasFine => FineCount > 0;

    public string FineText => ShowsFine ? "Back to what is left" : $"{FineCount} marked as fine";

    /// <summary>What the empty list says; null while it has something.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private string? _emptyTitle;

    [ObservableProperty]
    private string _emptyText = string.Empty;

    public bool IsEmpty => EmptyTitle is not null;

    /// <summary>The check picked on the left can only be done in its tool.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNextStep))]
    private string? _nextStep;

    public bool HasNextStep => NextStep is not null;

    /// <summary>What the check picked on the left couldn't read or settle.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasUnsettled))]
    private string _unsettled = string.Empty;

    public bool HasUnsettled => Unsettled.Length > 0;

    /// <summary>The repository is there and so is the tool that checks it.</summary>
    [ObservableProperty]
    private bool _canCheckPr;

    // ------------------------------------------------------------ the shell

    /// <summary>The tools that are turned on: the checks of the others don't run.</summary>
    public void SetTools(IReadOnlyList<ToolItemViewModel> tools)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        var chosen = SelectedCheck?.Check;
        _filling = true;
        Checks.Clear();
        Checks.Add(new SolutionCheckRow(null, null));
        foreach (var (check, id) in s_tools)
        {
            if (tools.FirstOrDefault(t => t.Id == id) is { } tool)
            {
                Checks.Add(new SolutionCheckRow(check, tool));
            }
        }

        SelectedCheck = Checks.FirstOrDefault(c => c.Check == chosen) ?? Checks[0];
        _filling = false;

        // A tool turned on now has nothing read yet.
        _stamp = null;
        Show();
    }

    /// <summary>The page came into view: reads the solution the first time, and again when its files changed since.</summary>
    public async Task ShowAsync()
    {
        if (Path is null)
        {
            if (!await LookAsync().ConfigureAwait(true) || OnlyOne() is not { } only || Path is not null)
            {
                return;
            }

            Take(only);
        }

        ReadKept();
        Show();
        if (IsReading)
        {
            return;
        }

        if (_solution is { } solution && _stamp is { } stamp && File.Exists(Path))
        {
            var now = await Task.Run(() => SolutionReader.Stamp(solution)).ConfigureAwait(true);
            if (now == stamp || IsReading)
            {
                ShowSummary();
                return;
            }
        }

        await ReadAsync().ConfigureAwait(true);
    }

    public void Dispose()
    {
        _reading?.Cancel();
        _looking?.Cancel();
    }

    // ------------------------------------------------------------ picking a solution

    [RelayCommand]
    private async Task ChooseAsync()
    {
        IsChoosing = !IsChoosing;
        if (IsChoosing)
        {
            await LookAsync().ConfigureAwait(true);
        }
    }

    partial void OnChoiceFilterChanged(string value) => ShowChoices();

    private void ShowChoices()
    {
        Choices.Clear();
        foreach (var choice in _found.Where(c => ChoiceFilter.Trim().Length == 0 || System.IO.Path.Combine(c.Folder, c.Name).Contains(ChoiceFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            Choices.Add(choice);
        }
    }

    /// <summary>
    /// The workspace is another folder: the solution of the page was of the one before, and goes. The only solution in the new
    /// one takes its place; with several, the user picks.
    /// </summary>
    /// <param name="isShown">The page is in view: it reads the solution now, and not when it shows.</param>
    public async Task FollowWorkspaceAsync(Func<bool> isShown)
    {
        ArgumentNullException.ThrowIfNull(isShown);

        // Before looking in the folder, which can be a big one: nothing is left of the other one, on the page or in the settings.
        _found = [];
        ChoiceFilter = string.Empty;
        ShowChoices();
        SetPath(null);
        if (!await LookAsync().ConfigureAwait(true) || OnlyOne() is not { } only)
        {
            return;
        }

        Take(only);
        Host?.Notifier.ShowInfo($"Solution: {SideText}, the only one in the workspace.");
        if (isShown())
        {
            await ShowAsync().ConfigureAwait(true);
        }
    }

    /// <summary>The solution of the workspace when there is no other; its filters (.slnf) are parts of it, and don't count.</summary>
    private string? OnlyOne()
    {
        var whole = _found.Where(c => !c.Path.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase)).ToList();
        return whole.Count == 1 ? whole[0].Path : whole.Count == 0 && _found.Count == 1 ? _found[0].Path : null;
    }

    /// <summary>Lists the solutions of the workspace. False when it didn't get to the end, or there is no workspace.</summary>
    private async Task<bool> LookAsync()
    {
        _looking?.Cancel();
        if (_workspace.Folder is not { } folder || !Directory.Exists(folder))
        {
            _found = [];
            ShowChoices();
            ChoicesText = "Choose the workspace in the side bar to list its solutions, or browse for one.";
            return false;
        }

        using var looking = new CancellationTokenSource();
        _looking = looking;
        IsLooking = true;
        ChoicesText = $"Looking for solutions in {folder}...";
        try
        {
            _found = await Task.Run(() => (IReadOnlyList<SolutionChoice>)[.. SolutionProjects.In(folder, looking.Token)
                .Select(p => new SolutionChoice(p, System.IO.Path.GetFileName(p), FolderWalker.Relative(folder, System.IO.Path.GetDirectoryName(p)!)))], looking.Token).ConfigureAwait(true);
            ShowChoices();
            ChoicesText = _found.Count == 0 ? $"No .slnx, .sln or .slnf in {folder}." : $"{Plural(_found.Count, "solution")} in {folder}";
            return true;
        }
        catch (OperationCanceledException)
        {
            // Another search took its place, a solution was picked, or the app closes.
            return false;
        }
        finally
        {
            if (ReferenceEquals(_looking, looking))
            {
                _looking = null;
                IsLooking = false;
            }
        }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (Host is not null && await Host.Dialogs.OpenFileAsync("Open a solution", [new FileFilter("Solutions", ["*.slnx", "*.sln", "*.slnf"])]).ConfigureAwait(true) is { } path)
        {
            await OpenAsync(path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task PickAsync(SolutionChoice? choice) => choice is null ? Task.CompletedTask : OpenAsync(choice.Path);

    public async Task OpenAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Take(path);
        await ShowAsync().ConfigureAwait(true);
    }

    /// <summary>Makes it the solution of the page, with nothing read yet.</summary>
    private void Take(string path)
    {
        // A search still running would put another one in its place.
        _looking?.Cancel();
        IsChoosing = false;
        if (!Workspace.SamePath(path, Path))
        {
            SetPath(System.IO.Path.GetFullPath(path));
        }
    }

    /// <summary>The page is of another solution, or of none, with nothing read yet.</summary>
    private void SetPath(string? path)
    {
        // What was being read is of the other one: the page doesn't wait for it to stop.
        _reading?.Cancel();
        _reading = null;
        IsReading = false;
        foreach (var row in Checks)
        {
            row.IsReading = false;
        }

        IsChoosing = false;
        Path = path;
        _save(Path);
        _solution = null;
        _stamp = null;
        _results.Clear();
        Branch = Problem = Summary = string.Empty;
        CanCheckPr = false;
        _filling = true;
        Projects.Clear();
        SelectedProject = null;
        SelectedCheck = Checks.Count > 0 ? Checks[0] : null;
        ShowsFine = false;
        _filling = false;
        Show();
    }

    // ------------------------------------------------------------ reading

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshAsync()
    {
        if (!IsReading)
        {
            ReadKept();
            await ReadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void StopReading() => _reading?.Cancel();

    private async Task ReadAsync()
    {
        if (Path is not { } path)
        {
            return;
        }

        _reading?.Cancel();
        using var reading = new CancellationTokenSource();
        _reading = reading;
        var token = reading.Token;
        IsReading = true;
        Summary = "Reading...";
        try
        {
            var solution = await Task.Run(() => SolutionProjects.Read(path), token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _solution = solution;
            Problem = solution.Error is { } error ? $"This solution couldn't be read: {error}"
                : solution.Missing.Count == 0 ? string.Empty
                : $"It lists {Plural(solution.Missing.Count, "project")} that {(solution.Missing.Count == 1 ? "isn't" : "aren't")} there: {string.Join(", ", solution.Missing.Take(5))}{(solution.Missing.Count > 5 ? "..." : string.Empty)}";
            ShowProjects(solution);
            if (solution.Error is not null)
            {
                _results.Clear();
                Show();
                return;
            }

            ReadKept();
            var wanted = Checks.Where(c => c.Check is { } check && SolutionReader.Read.Contains(check)).ToList();
            foreach (var row in wanted)
            {
                row.IsReading = true;
            }

            Show();
            var stamp = await Task.Run(() => SolutionReader.Stamp(solution, token), token).ConfigureAwait(true);
            var repository = FolderWalker.RepositoryOf(solution.Folder);
            CanCheckPr = repository is not null && _tools.Any(t => t.Id == PrCheckViewModel.SettingsId);
            Branch = repository is null ? string.Empty : (await new GitRepositories(_git).StatusAsync(repository, token).ConfigureAwait(true)).Status?.Branch ?? string.Empty;

            // The results come from other threads: this brings them to this one, in order.
            var results = System.Threading.Channels.Channel.CreateUnbounded<SolutionCheckResult>();
            var work = Task.Run(async () =>
            {
                try
                {
                    await _reader.ReadAsync(solution, wanted.Select(c => c.Check!.Value).ToHashSet(), r => results.Writer.TryWrite(r), token).ConfigureAwait(false);
                }
                finally
                {
                    results.Writer.Complete();
                }
            }, token);
            await foreach (var result in results.Reader.ReadAllAsync(token).ConfigureAwait(true))
            {
                token.ThrowIfCancellationRequested();
                _results[result.Check] = result;
                if (Checks.FirstOrDefault(c => c.Check == result.Check) is { } row)
                {
                    row.IsReading = false;
                }

                Show();
            }

            await work.ConfigureAwait(true);
            _readAt = _clock.GetUtcNow();
            _stamp = stamp;
        }
        catch (OperationCanceledException)
        {
            // Stopped, or another solution: what shows is from before, and it is read again the next time.
            _stamp = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = "The solution couldn't be read: " + ex.Message;
            _stamp = null;
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                _reading = null;
                IsReading = false;
                foreach (var row in Checks)
                {
                    row.IsReading = false;
                }

                Show();
                ShowSummary();
            }
        }
    }

    /// <summary>What the tools kept, and what was marked as fine: they may have changed while the user was in a tool.</summary>
    private void ReadKept()
    {
        foreach (var check in new[] { SolutionCheck.Secrets, SolutionCheck.Injection, SolutionCheck.Endpoints })
        {
            _reviewed[check] = new ReviewedFindings(_settings, s_tools.First(t => t.Check == check).ToolId);
        }

        if (_solution is { Error: null } solution)
        {
            _results[SolutionCheck.Packages] = _reader.Packages(solution, new SettingsStore(_settings).LoadLastCheck());
            _results[SolutionCheck.Tests] = _reader.Tests(solution, new LastTestRuns(_settings).Of(solution.FullPath));
        }
    }

    private void ShowProjects(SolutionProjects solution)
    {
        var chosen = SelectedProject?.Path;
        _filling = true;
        Projects.Clear();
        Projects.Add(new SolutionProjectRow(null, "All projects"));
        foreach (var project in solution.Projects.OrderBy(System.IO.Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase))
        {
            Projects.Add(new SolutionProjectRow(project, System.IO.Path.GetFileNameWithoutExtension(project)));
        }

        SelectedProject = Projects.FirstOrDefault(p => p.Path == chosen) ?? Projects[0];
        _filling = false;
    }

    private void ShowSummary()
    {
        if (_solution is not { } solution)
        {
            Summary = string.Empty;
            return;
        }

        Summary = $"{Plural(solution.Projects.Count, "project")} · "
            + (_stamp is null ? "not all of it was read" : $"read {HomeViewModel.Ago(_clock.GetUtcNow() - _readAt)}");
    }

    // ------------------------------------------------------------ what shows

    partial void OnSelectedCheckChanged(SolutionCheckRow? value) => Show();

    partial void OnSelectedProjectChanged(SolutionProjectRow? value) => Show();

    partial void OnShowsFineChanged(bool value) => Show();

    partial void OnSelectedChanged(SolutionEntry? oldValue, SolutionEntry? newValue)
    {
        if (oldValue is SolutionFindingRow before)
        {
            before.IsOpen = false;
        }

        if (newValue is SolutionFindingRow now)
        {
            now.IsOpen = true;
        }
    }

    private DateOnly? FineSince(SolutionFinding finding) =>
        finding.ReviewKey is { } key && _reviewed.TryGetValue(finding.Check, out var reviewed) ? reviewed.Since(key) : null;

    private void Show()
    {
        if (_filling)
        {
            return;
        }

        var project = SelectedProject?.Path;
        var all = Checks.Where(c => c.Check is not null).SelectMany(c => (_results.GetValueOrDefault(c.Check!.Value)?.Findings ?? []).Select(f => (Row: c, Finding: f, Fine: FineSince(f)))).ToList();
        FineCount = all.Count(f => f.Fine is not null);
        if (FineCount == 0 && ShowsFine)
        {
            _filling = true;
            ShowsFine = false;
            _filling = false;
        }

        // Each side counts what the other one lets through.
        var left = all.Where(f => (f.Fine is not null) == ShowsFine).ToList();
        var check = SelectedCheck?.Check;
        var counted = left.Where(f => check is null || f.Finding.Check == check).ToList();

        // Once through the findings, and not once for each project: with thousands of them and hundreds of projects the app would stop answering.
        var byProject = counted.SelectMany(f => f.Finding.Projects.Distinct(StringComparer.OrdinalIgnoreCase)).CountBy(p => p, StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Projects)
        {
            var count = row.Path is null ? counted.Count : byProject.GetValueOrDefault(row.Path);
            row.CountText = count == 0 ? string.Empty : Number(count);
        }

        var here = left.Where(f => project is null || f.Finding.Projects.Contains(project, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var row in Checks)
        {
            ShowCheck(row, [.. here.Where(f => row.Check is null || f.Finding.Check == row.Check).Select(f => f.Finding)]);
        }

        var shown = here.Where(f => check is null || f.Finding.Check == check).ToList();
        var selected = (Selected as SolutionFindingRow)?.Finding;
        Selected = null;
        Entries.Clear();
        foreach (var (title, text, findings) in new[]
                 {
                     ("Fix first", "It fails, loses data or lets someone in", shown.Where(f => f.Finding.IsFirst).ToList()),
                     ("Worth a look", "It may be right: only you can tell", shown.Where(f => !f.Finding.IsFirst).ToList()),
                 })
        {
            if (findings.Count == 0)
            {
                continue;
            }

            Entries.Add(new SolutionHeading($"{title}  {Number(findings.Count)}", text));
            foreach (var group in findings.GroupBy(f => f.Row))
            {
                // One more than the most is shown: the line that says so would take the same room.
                var most = check is not null || group.Count() <= MostOfEach + 1 ? int.MaxValue : MostOfEach;
                foreach (var (row, finding, fine) in group.Take(most))
                {
                    Entries.Add(new SolutionFindingRow(finding, row, fine));
                }

                if (group.Count() > most)
                {
                    Entries.Add(new SolutionMore(group.Key, group.Count() - most));
                }
            }
        }

        Selected = selected is null ? null : Entries.OfType<SolutionFindingRow>().FirstOrDefault(e => Same(e.Finding, selected));
        ShowEmpty(all.Count - left.Count);
    }

    private static bool Same(SolutionFinding a, SolutionFinding b) => a.Check == b.Check && a.Title == b.Title && a.Detail == b.Detail && a.File == b.File && a.Line == b.Line;

    private void ShowCheck(SolutionCheckRow row, IReadOnlyList<SolutionFinding> findings)
    {
        var result = row.Check is { } check ? _results.GetValueOrDefault(check) : null;
        row.CountText = findings.Count == 0 ? string.Empty : Number(findings.Count);
        row.IsBad = findings.Any(f => f.IsFirst);
        row.IsWarn = !row.IsBad && findings.Count > 0;
        row.IsGood = findings.Count == 0 && !row.IsReading && result is { State: SolutionCheckState.Done, Unsettled.Length: 0 };
        row.Note = result?.Note is { Length: > 0 } note ? note : result?.Unsettled ?? string.Empty;
    }

    private void ShowEmpty(int fine)
    {
        var result = SelectedCheck?.Check is { } check ? _results.GetValueOrDefault(check) : null;
        var tool = SelectedCheck?.Title ?? string.Empty;
        Unsettled = result?.Unsettled is { Length: > 0 } unsettled ? $"{unsettled}." : string.Empty;
        NextStep = result?.State == SolutionCheckState.NotRun ? $"Open {tool}" : null;
        if (Entries.Count > 0 || _solution is null || _solution.Error is not null)
        {
            EmptyTitle = null;
            return;
        }

        (EmptyTitle, EmptyText) = result switch
        {
            _ when SelectedCheck is { Check: null } && IsReading || SelectedCheck?.IsReading == true => ("Reading the code...", "What the tools find shows here as they finish."),
            null when SelectedCheck?.Check is not null => ("Not read", "The reading stopped before this check. Press Refresh to read it."),
            { State: SolutionCheckState.NotRun, Check: SolutionCheck.Packages } => ("The packages weren't checked yet", $"{tool} asks your feeds which ones have known vulnerabilities. This page never goes on the network, so it shows what that tool finds."),
            { State: SolutionCheckState.NotRun } => ("The tests weren't run here yet", $"{tool} builds and runs them. This page runs nothing, so it shows how the last run went."),
            { State: SolutionCheckState.Nothing } => (result.Note, "There is nothing for this check to read in this solution."),
            { State: SolutionCheckState.Failed } => ("This check couldn't be done", result.Note),
            _ when SelectedProject?.Path is not null => ("Nothing to fix here", $"The checks that were read found nothing in {SelectedProject.Name}."),
            _ when fine > 0 => ("Nothing left to look at", "You marked the rest as fine."),
            _ => ("Nothing to fix here", result is null ? "The checks that were read found nothing in this solution." : $"{tool} found nothing in this solution."),
        };
    }

    private static string Number(int count) => count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [RelayCommand]
    private void ToggleFine() => ShowsFine = !ShowsFine;

    [RelayCommand]
    private void ShowMore(SolutionMore? more)
    {
        if (more is not null)
        {
            SelectedCheck = more.Check;
        }
    }

    // ------------------------------------------------------------ what a finding does

    [RelayCommand]
    private Task OpenInToolAsync(SolutionFindingRow? row) => row?.Check.Tool is { } tool ? OpenToolAsync(tool, row.Finding) : Task.CompletedTask;

    /// <summary>The button of a check with nothing to show yet, and of the check picked on the left.</summary>
    [RelayCommand]
    private Task OpenCheckAsync() => SelectedCheck?.Tool is { } tool ? OpenToolAsync(tool, null) : Task.CompletedTask;

    private Task OpenToolAsync(ToolItemViewModel tool, SolutionFinding? finding)
    {
        if (Host is null || _solution is not { } solution)
        {
            return Task.CompletedTask;
        }

        // A project outside the folder of the solution has its files somewhere else.
        var folder = finding?.Projects is [var project, ..] ? solution.Folders.LastOrDefault(f => Workspace.IsIn(project, f)) ?? solution.Folder : solution.Folder;
        var item = finding?.Item ?? (tool.Id == "test-coverage" ? solution.FullPath : null);
        return Host.Tools.OpenAsync(new ToolTarget(tool.Id, folder, item, finding?.Part));
    }

    [RelayCommand]
    private Task OpenCodeAsync(SolutionFindingRow? row) =>
        row?.Finding.File is not { } file || Host is null ? Task.CompletedTask : CodeEditors.OpenAtLineAsync(Host, file, row.Finding.Line, _findEditors);

    [RelayCommand]
    private Task CheckPrAsync() =>
        Host is null || _solution is null || FolderWalker.RepositoryOf(_solution.Folder) is not { } repository ? Task.CompletedTask
            : Host.Tools.OpenAsync(new ToolTarget(PrCheckViewModel.SettingsId, repository));

    [RelayCommand]
    private void MarkFine(SolutionFindingRow? row) => Mark(row, true);

    [RelayCommand]
    private void LookAgain(SolutionFindingRow? row) => Mark(row, false);

    private void Mark(SolutionFindingRow? row, bool fine)
    {
        if (row?.Finding is not { ReviewKey: { } key } finding || !_reviewed.TryGetValue(finding.Check, out var reviewed))
        {
            return;
        }

        var place = Entries.IndexOf(row);
        reviewed.Mark([key], fine);
        Show();

        // On to the next one, to go through a long list.
        Selected = Entries.Skip(place).OfType<SolutionFindingRow>().FirstOrDefault() ?? Entries.OfType<SolutionFindingRow>().LastOrDefault();
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
