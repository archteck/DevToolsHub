using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Collector.Core.Models;
using DevToolsHub.Collector.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI;

namespace DevToolsHub.Collector.UI.ViewModels;

/// <summary>What the card under the solution shows.</summary>
public enum CoverageView
{
    Projects,
    FailedTests,
    Changes,
}

/// <summary>A test that failed in the last run.</summary>
public sealed class FailedTestViewModel(FailedTest test, string project)
{
    public string Name => test.Name;

    public string Message => test.Message;

    public string Project { get; } = project;

    public string? File => test.File;

    public int Line => test.Line ?? 1;

    public bool HasPlace => test.File is not null;

    public string PlaceText => test.File is { } file ? $"{file[(file.LastIndexOfAny(['/', '\\']) + 1)..]}:{Line}" : string.Empty;
}

/// <summary>What the last run says besides the percentages: the tests that failed, and the changed lines that none runs.</summary>
public partial class CollectorViewModel
{
    private const int MostFailures = 500;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjects), nameof(IsFailedTests), nameof(IsChanges))]
    private CoverageView _view;

    public bool IsProjects
    {
        get => View == CoverageView.Projects;
        set => Choose(value, CoverageView.Projects);
    }

    public bool IsFailedTests
    {
        get => View == CoverageView.FailedTests;
        set => Choose(value, CoverageView.FailedTests);
    }

    public bool IsChanges
    {
        get => View == CoverageView.Changes;
        set => Choose(value, CoverageView.Changes);
    }

    /// <summary>The tests ran since the solution was opened.</summary>
    [ObservableProperty]
    private bool _hasRun;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailedTests))]
    private IReadOnlyList<FailedTestViewModel> _failedTests = [];

    public bool HasFailedTests => FailedTests.Count > 0;

    [ObservableProperty]
    private string _failedTestsTitle = "Failed tests";

    [ObservableProperty]
    private string _failedTestsText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChangedFiles))]
    private IReadOnlyList<ChangedFileCoverage> _changedFiles = [];

    public bool HasChangedFiles => ChangedFiles.Count > 0;

    [ObservableProperty]
    private string _changesTitle = "Your changes";

    [ObservableProperty]
    private string _changesText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotMeasured))]
    private string _notMeasuredText = string.Empty;

    public bool HasNotMeasured => NotMeasuredText.Length > 0;

    [RelayCommand]
    private Task OpenTestAsync(FailedTestViewModel? test) =>
        test?.File is not { } file ? Task.CompletedTask : CodeEditors.OpenAtLineAsync(_host, file, test.Line, _findEditors);

    [RelayCommand]
    private Task OpenLinesAsync(LineRange? lines) =>
        lines is null ? Task.CompletedTask : CodeEditors.OpenAtLineAsync(_host, lines.File, lines.From, _findEditors);

    private void Choose(bool chosen, CoverageView view)
    {
        if (chosen)
        {
            View = view;
        }
    }

    private void ClearResults()
    {
        HasRun = false;
        View = CoverageView.Projects;
        FailedTests = [];
        ChangedFiles = [];
        ChangesText = NotMeasuredText = FailedTestsText = string.Empty;
        ChangesTitle = "Your changes";
        FailedTestsTitle = "Failed tests";
    }

    private async Task ShowResultsAsync(string solution, CancellationToken cancellationToken)
    {
        var ran = TestProjects.Where(p => p is { IsSelected: true, Tests: not null }).ToList();
        var covered = TestProjects.Where(p => p is { IsSelected: true, CoberturaPath: not null }).ToList();
        if (ran.Count == 0 && covered.Count == 0)
        {
            return;
        }

        HasRun = true;
        var failures = ran.SelectMany(p => p.Tests!.Failures.Select(f => new FailedTestViewModel(f, p.Name ?? string.Empty))).ToList();
        var failed = Math.Max(failures.Count, ran.Sum(p => p.Tests!.Failed));
        FailedTests = [.. failures.Take(MostFailures)];
        FailedTestsTitle = failed > 0 ? $"Failed tests ({failed:N0})" : "Failed tests";
        FailedTestsText = failed == 0
            ? $"The {ran.Sum(p => p.Tests!.Passed):N0} tests passed."
            : $"{failed:N0} of {Math.Max(failed, ran.Sum(p => p.Tests!.Total)):N0} tests failed." + (failures.Count > MostFailures ? $" These are the first {MostFailures:N0}." : string.Empty);
        if (failed > 0)
        {
            View = CoverageView.FailedTests;
        }

        if (ran.Count > 0)
        {
            new LastTestRuns(_host.Settings).Save(new LastTestRun
            {
                Solution = solution,
                RanAt = DateTimeOffset.Now,
                Passed = ran.Sum(p => p.Tests!.Passed),
                Failed = failed,
                Failures = [.. ran.SelectMany(p => p.Tests!.Failures.Select(f => new LastFailedTest { Name = f.Name, Project = p.FullPath ?? string.Empty, File = f.File, Line = f.Line ?? 0 })).Take(LastTestRuns.MostFailures)],
            });
        }

        await ShowChangesAsync(solution, covered, cancellationToken);
    }

    private async Task ShowChangesAsync(string solution, List<ProjectModel> covered, CancellationToken cancellationToken)
    {
        if (covered.Count == 0)
        {
            ChangesText = "No project gave its coverage in this run.";
            return;
        }

        try
        {
            var changes = await new ChangedCodeReader(_git).ReadAsync(Path.GetDirectoryName(Path.GetFullPath(solution))!, cancellationToken);
            if (changes.Error is not null)
            {
                ChangesText = changes.Error;
                return;
            }

            var reports = covered.Select(p => p.CoberturaPath!).ToList();
            var folders = TestProjects.Where(p => p.FullPath is not null).Select(p => Path.GetDirectoryName(p.FullPath)!).ToList();
            var result = await Task.Run(() => ChangeCoverage.Of(changes, reports, folders), cancellationToken);
            var against = changes.Base.Length > 0 ? $"changed since {changes.Base}" : "not committed yet";
            ChangedFiles = result.Files;
            ChangesTitle = result.Missing > 0 ? $"Your changes ({result.Missing:N0} not tested)" : "Your changes";
            ChangesText = changes.Files.Count == 0 ? $"There is no code {against}."
                : result.Measured == 0 ? $"None of the code {against} is in the coverage of these tests."
                : result.Missing == 0 ? $"The tests run every line of the code {against}: {result.Measured:N0} in all."
                : $"No test runs {result.Missing:N0} of the {result.Measured:N0} lines of code {against}. Pick the numbers to go there.";
            NotMeasuredText = result.NotMeasured.Count == 0 ? string.Empty
                : $"Not in the coverage: {string.Join(", ", result.NotMeasured.Take(8).Select(f => f.Name))}{(result.NotMeasured.Count > 8 ? $" and {result.NotMeasured.Count - 8:N0} more" : string.Empty)}. They have no code that runs, no test project uses them, or you left them out.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            ChangesText = $"The coverage couldn't be compared with your changes: {ex.Message}";
        }
    }
}
