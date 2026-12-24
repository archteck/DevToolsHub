using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Collector.Core.Models;
using DevToolsHub.Collector.Core.Services;
using DevToolsHub.Collector.Core.ViewModels;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Collector.UI.ViewModels;

/// <summary>A test project without a coverage package that works, and the ones that can be added to it.</summary>
public sealed record CoverageProblem(ProjectModel Project, string Text, IReadOnlyList<string> Packages)
{
    public bool CanAdd => Packages.Count > 0 && Project.FullPath is not null;
}

public partial class CollectorViewModel : ViewModelBase, IDisposable, IShowsTarget
{
    private static readonly FileFilter[] s_solutionFiles = [new("Solution files", ["*.sln", "*.slnx"])];
    private readonly IToolHost _host;
    private bool _initialized;

    private readonly ISelectionService _selectionService;
    private readonly IReportGeneratorService _reportGeneratorService;
    private readonly IPackageAdder _packageAdder;
    private readonly IGitRunner _git;
    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private CancellationTokenSource? _operationCts;

    [ObservableProperty] private string? _solutionPath;

    [ObservableProperty] private SolutionModel? _currentSolution;
    public void Dispose()
    {
        // Cancelling stops the test run; the operation then lets go of its token by itself.
        _operationCts?.Cancel();
        GC.SuppressFinalize(this);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestProjects))]
    [NotifyPropertyChangedFor(nameof(HasNoTestProjects))]
    [NotifyPropertyChangedFor(nameof(MissingCoverlet))]
    [NotifyPropertyChangedFor(nameof(MissingCoverletText))]
    [NotifyPropertyChangedFor(nameof(HasMissingCoverlet))]
    [NotifyPropertyChangedFor(nameof(CoverageSummaryText))]
    [NotifyPropertyChangedFor(nameof(HasCoverageSummary))]
    private ObservableCollection<ProjectModel> _testProjects = new();

    // Extra ReportGenerator outputs (Markdown summary for PRs/READMEs, SVG badges).
    [ObservableProperty] private bool _includeMarkdownSummary;

    [ObservableProperty] private bool _includeBadges;

    [ObservableProperty] private TestRunnerMode _runnerMode = TestRunnerMode.VSTest;

    public string RunnerModeText => RunnerMode == TestRunnerMode.MicrosoftTestingPlatform
        ? "Tests run on Microsoft.Testing.Platform (global.json)"
        : "Tests run on VSTest";

    partial void OnRunnerModeChanged(TestRunnerMode value) => OnPropertyChanged(nameof(RunnerModeText));

    /// <summary>The test projects whose coverage package can't work with the runner mode, or that have none.</summary>
    public IReadOnlyList<CoverageProblem> MissingCoverlet =>
    [
        .. TestProjects.Where(p => p.IsTestProject && p.HasCoverageSetupError)
            .Select(p => new CoverageProblem(p, $"{p.Name}: {p.CoverageSetupError}", CoveragePlanner.PackagesToAdd(p.CoverageTools, RunnerMode))),
    ];

    /// <summary>One line for each of them.</summary>
    public string MissingCoverletText => string.Join(Environment.NewLine, MissingCoverlet.Select(p => p.Text));

    public bool HasMissingCoverlet => MissingCoverlet.Count > 0;

    /// <summary>Asks which package, adds it with dotnet and reads the solution again.</summary>
    [RelayCommand]
    private async Task AddCoveragePackageAsync(CoverageProblem? problem)
    {
        if (problem is not { CanAdd: true, Project.FullPath: { } path } || IsBusy || SolutionPath is not { } solution)
        {
            return;
        }

        var choice = await _host.Dialogs.ChooseAsync("Add a coverage package?",
            $"Adds the newest stable version of the package you pick to {problem.Project.Name}, from its feeds, and restores it. These work with the way its tests run. The version goes in Directory.Packages.props if the repository keeps them there. Nothing is committed.",
            [.. problem.Packages, "Cancel"], defaultIndex: problem.Packages.Count);
        if (choice < 0 || choice >= problem.Packages.Count)
        {
            return;
        }

        var package = problem.Packages[choice];
        string? error;
        try
        {
            var cancellationToken = BeginCancelableOperation();
            IsBusy = true;
            StatusMessage = $"Adding {package} to {problem.Project.Name}...";
            error = await _packageAdder.AddAsync(path, package, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Operation canceled.";
            return;
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            EndCancelableOperation();
        }

        if (error is not null)
        {
            StatusMessage = $"{package} wasn't added: {error}";
            return;
        }

        await LoadSolutionAsync(solution);
        StatusMessage = $"Added {package} to {problem.Project.Name}.";
    }

    public string CoverageSummaryText
    {
        get
        {
            var withCoverage = TestProjects.Where(p => p.Coverage is not null).ToList();
            if (withCoverage.Count == 0)
            {
                return string.Empty;
            }

            var covered = withCoverage.Sum(p => p.Coverage!.LinesCovered);
            var valid = withCoverage.Sum(p => p.Coverage!.LinesValid);
            var parts = withCoverage.Select(p => $"{p.Name} {p.LineCoverageText}");
            var total = valid > 0 ? $"{100.0 * covered / valid:0.0}% of lines overall · " : string.Empty;
            return total + string.Join(" · ", parts);
        }
    }

    public bool HasCoverageSummary => !string.IsNullOrEmpty(CoverageSummaryText);

    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private string? _statusMessage;

    [ObservableProperty] private bool _canGenerateCoverage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelOperationCommand))]
    private bool _isOperationCancelable;

    public bool HasTestProjects => TestProjects.Count > 0;

    public bool HasNoTestProjects => !HasTestProjects;

    public CollectorViewModel(
        IToolHost host,
        ISelectionService? selectionService = null,
        IReportGeneratorService? reportGeneratorService = null,
        IPackageAdder? packageAdder = null,
        IGitRunner? git = null,
        Func<IReadOnlyList<CodeOpener>>? findEditors = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _selectionService = selectionService ?? new SelectionService();
        _reportGeneratorService = reportGeneratorService ?? new ReportGeneratorServiceWrapper();
        _packageAdder = packageAdder ?? new DotnetPackageAdder();
        _git = git ?? new GitRunner();
        _findEditors = findEditors ?? CodeOpener.Find;
        SolutionPath = "Please select a solution file (.sln/.slnx)";
    }

    /// <summary>Solutions with a report, newest first (the list on the left).</summary>
    public ObservableCollection<string> RecentSolutions { get; } = [];

    [RelayCommand]
    public async Task SelectSolutionAsync()
    {
        if (await _host.Dialogs.OpenFileAsync("Select Solution File", s_solutionFiles) is { } path)
        {
            await LoadSolutionAsync(path);
        }
    }

    /// <summary>Closes the solution: its test projects go; the history stays in the list.</summary>
    [RelayCommand]
    private void CloseSolution()
    {
        if (IsBusy)
        {
            return;
        }

        ClearResults();
        CurrentSolution = null;
        TestProjects = [];
        SolutionPath = "Please select a solution file (.sln/.slnx)";
        StatusMessage = "Solution closed.";
    }

    [RelayCommand]
    public async Task LoadSolutionAsync(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            StatusMessage = "Invalid solution file path";
            return;
        }

        try
        {
            var cancellationToken = BeginCancelableOperation();
            IsBusy = true;
            StatusMessage = "Loading solution...";
            SolutionPath = path;

            var parsed = await Task.Run(() => SolutionModel.ParseFromFile(path, cancellationToken), cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // Atribuições em thread da UI
            ClearResults();
            CurrentSolution = parsed;
            // Aplica estados desmarcados guardados por solução
            RunnerMode = CoveragePlanner.DetectRunnerMode(path);
            foreach (var project in parsed.TestProjects)
            {
                project.ApplyDeselectionStates(SolutionPath!, _selectionService);
                project.ApplyRunnerMode(RunnerMode);
            }

            // Only now: a project doesn't tell the view when these change.
            TestProjects = new ObservableCollection<ProjectModel>(parsed.TestProjects);

            LoadCoverageHistory();

            OnPropertyChanged(nameof(MissingCoverlet));
            OnPropertyChanged(nameof(MissingCoverletText));
            OnPropertyChanged(nameof(HasMissingCoverlet));

            StatusMessage = $"Loaded solution with {TestProjects.Count} test projects";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Operation canceled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error loading solution: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            EndCancelableOperation();
        }
    }

    /// <summary>Reopens the most recent solution and checks for updates without bothering the user.</summary>
    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        LoadRecentSolutions();
        try
        {
            var recent = _selectionService.GetRecentSolutions(1);
            var last = recent.Count > 0 ? recent[0] : null;
            if (!string.IsNullOrWhiteSpace(last) && File.Exists(last) && TestProjects.Count == 0)
            {
                await LoadSolutionAsync(last);
            }
        }
        catch (Exception)
        {
            // Reopening the last solution is a convenience only.
        }
    }

    /// <summary>The item is a solution: it is loaded, unless it is the one here.</summary>
    public async Task ShowAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.Item is not { } solution)
        {
            return;
        }

        // Instead of the last one, when the tool opens for this.
        if (!_initialized)
        {
            _initialized = true;
            LoadRecentSolutions();
        }

        if (Workspace.SamePath(SolutionPath, solution) && CurrentSolution is not null)
        {
            return;
        }

        if (IsBusy)
        {
            _host.Notifier.ShowInfo("The tests of another solution are running: stop them, or open this one when they end.");
            return;
        }

        await LoadSolutionAsync(solution);
    }

    /// <summary>Loads a .sln/.slnx dropped on the window.</summary>
    public async Task HandleDroppedPathAsync(string path)
    {
        if (path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            await LoadSolutionAsync(path);
            return;
        }

        StatusMessage = "Drop a .sln or .slnx file to load it.";
    }

    [RelayCommand]
    public void OpenReportFolder(ProjectModel? project)
    {
        var folder = Path.GetDirectoryName(project?.CoverageReportIndexPath);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            StatusMessage = "Report folder not found for this project.";
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = folder, UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to open folder: {ex.Message}";
        }
    }

    [RelayCommand]
    public void SelectAllProjects()
    {
        foreach (var project in TestProjects)
        {
            project.IsSelected = true;
        }

        // Força o ItemsControl a atualizar
        TestProjects = new ObservableCollection<ProjectModel>(TestProjects);
    }

    [RelayCommand]
    public void UnselectAllProjects()
    {
        foreach (var project in TestProjects)
        {
            project.IsSelected = false;
        }

        // Força o ItemsControl a atualizar
        TestProjects = new ObservableCollection<ProjectModel>(TestProjects);
    }

    [RelayCommand]
    public async Task GenerateCoverage()
    {
        try
        {
            var cancellationToken = BeginCancelableOperation();
            IsBusy = true;
            ClearResults();
            StatusMessage = "Generating coverage reports...";
            var options = new ReportOptions(IncludeMarkdownSummary, IncludeBadges);
            var result = await _reportGeneratorService.CreateReportAsync(SolutionPath, TestProjects.ToList(), options,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // Força o ItemsControl a atualizar para refletir HasCoverageReport/paths
            TestProjects = new ObservableCollection<ProjectModel>(TestProjects);

            // Persiste os últimos checks (desmarcados) por solução/projeto
            _selectionService.SaveDeselectedForSolution(SolutionPath!, TestProjects.Select(p =>
                (p.FullPath ?? string.Empty, p.GetDeselectedNamespaces())));

            // Atualiza a lista de recentes baseada em reports gerados
            if (!string.IsNullOrWhiteSpace(SolutionPath) && TestProjects.Any(p => p.HasCoverageReport))
            {
                _selectionService.UpsertSolutionReport(SolutionPath!);
                LoadRecentSolutions();
            }

            if (!string.IsNullOrWhiteSpace(SolutionPath) && TestProjects.Any(p => p.Coverage is not null))
            {
                RecordCoverageRuns();
            }

            await ShowResultsAsync(SolutionPath!, cancellationToken);
            StatusMessage = result;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Operation canceled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error generating coverage: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            EndCancelableOperation();
        }
    }

    // Stores this run's totals and reloads the trends.
    private void RecordCoverageRuns()
    {
        try
        {
            foreach (var project in TestProjects.Where(p => p is { IsSelected: true, Coverage: not null, HasRunProblem: false }))
            {
                _selectionService.AddCoverageRun(SolutionPath!, project.FullPath ?? string.Empty, project.Coverage!);
            }

            LoadCoverageHistory();
            TestProjects = new ObservableCollection<ProjectModel>(TestProjects);
        }
        catch (Exception)
        {
            // History is a convenience; a database problem must not hide the report.
        }
    }

    private void LoadCoverageHistory()
    {
        if (string.IsNullOrWhiteSpace(SolutionPath))
        {
            return;
        }

        try
        {
            foreach (var project in TestProjects)
            {
                project.CoverageHistory = _selectionService.GetLineCoverageHistory(SolutionPath,
                    project.FullPath ?? string.Empty);
            }
        }
        catch (Exception)
        {
            // Older databases or read errors just leave the trend empty.
        }
    }

    [RelayCommand(CanExecute = nameof(IsOperationCancelable))]
    public void CancelOperation()
    {
        if (_operationCts is null || _operationCts.IsCancellationRequested)
        {
            return;
        }

        StatusMessage = "Cancelling current operation...";
        _operationCts.Cancel();
    }

    private CancellationToken BeginCancelableOperation()
    {
        EndCancelableOperation();

        _operationCts = new CancellationTokenSource();
        IsOperationCancelable = true;

        return _operationCts.Token;
    }

    private void EndCancelableOperation()
    {
        IsOperationCancelable = false;

        if (_operationCts is null)
        {
            return;
        }

        _operationCts.Dispose();
        _operationCts = null;
    }

    partial void OnTestProjectsChanged(ObservableCollection<ProjectModel> value) => UpdateCanGenerateCoverage();

    partial void OnSolutionPathChanged(string? value) => UpdateCanGenerateCoverage();

    private void UpdateCanGenerateCoverage() => CanGenerateCoverage = TestProjects.Count > 0 &&
                                                                      !string.IsNullOrWhiteSpace(SolutionPath) &&
                                                                      (SolutionPath.EndsWith(".sln",
                                                                           StringComparison.OrdinalIgnoreCase) ||
                                                                       SolutionPath.EndsWith(".slnx",
                                                                           StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Propriedade auxiliar para expor a árvore de namespaces do projeto selecionado.
    /// </summary>
    public ObservableCollection<NamespaceNodeViewModel>? SelectedProjectNamespaceTree
    {
        get
        {
            var selected = TestProjects.FirstOrDefault(p => p.IsSelected);
            return selected is not null
                ? new ObservableCollection<NamespaceNodeViewModel>(selected.GetNamespaceTree())
                : null;
        }
    }

    [RelayCommand]
    public void OpenReport(ProjectModel? project)
    {
        if (project?.HasCoverageReport == true && File.Exists(project.CoverageReportIndexPath))
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = project.CoverageReportIndexPath, UseShellExecute = true
                });
                StatusMessage = $"Opened report for {project.Name}";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Failed to open report: {ex.Message}";
            }
        }
        else
        {
            StatusMessage = "Report not found for this project.";
        }
    }

    private void LoadRecentSolutions()
    {
        try
        {
            RecentSolutions.Clear();
            foreach (var path in _selectionService.GetRecentSolutions(20))
            {
                RecentSolutions.Add(path);
            }
        }
        catch (Exception)
        {
            // The list is a convenience; a database problem leaves it empty.
        }
    }

    /// <summary>Opens a recent solution, or offers to forget it when its file is gone.</summary>
    [RelayCommand]
    public async Task OpenRecentAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (File.Exists(path))
        {
            await LoadSolutionAsync(path);
            return;
        }

        if (await _host.Dialogs.ConfirmAsync("File not found",
                $"The solution file was not found:\n{path}\n\nRemove it from the recent list and its saved choices?", "Remove"))
        {
            _selectionService.RemoveSolutionRecords(path);
            LoadRecentSolutions();
            StatusMessage = "Removed the missing solution.";
        }
        else
        {
            StatusMessage = "Solution file not found.";
        }
    }

    /// <summary>Messages also show in the hub's status toast.</summary>
    partial void OnStatusMessageChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            _host.Notifier.ShowInfo(value);
        }
    }
}
