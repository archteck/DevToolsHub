using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A solution that still has .NET Framework projects.</summary>
public sealed class MigrationSolutionRowViewModel(MigrationSolution solution, string workspace)
{
    public MigrationSolution Solution { get; } = solution;

    public string Name { get; } = solution.IsLoose ? "In no solution" : Path.GetFileName(solution.Path);

    public string FolderText { get; } = FolderWalker.Relative(workspace, solution.IsLoose ? solution.Path : Path.GetDirectoryName(solution.Path)!);

    public string CountText { get; } = SolutionRowViewModel.Plural(solution.Projects.Count, "project") + (solution.Modern.Count > 0 ? $", {solution.Modern.Count} modern" : string.Empty);
}

/// <summary>Something in the way of a project.</summary>
public sealed class MigrationFindingViewModel(MigrationFinding finding, string root)
{
    private const int MostSpots = 6;

    public MigrationFinding Finding { get; } = finding;

    public string Title => Finding.Title;

    public string Advice => Finding.Advice;

    public string? Url => Finding.Url;

    public bool HasUrl => Finding.Url is not null;

    public string LevelText => FrameworkMigration.LevelText(Finding.Level);

    public string LevelClass => MigrationProjectRowViewModel.ClassOf(Finding.Level);

    public string LevelTip => Finding.Level switch
    {
        MigrationLevel.Rewrite => "Modern .NET has nothing like it: this part is designed again",
        MigrationLevel.Change => "The code changes, but there is a direct replacement",
        _ => "Project and configuration files take another format; the code stays, or almost",
    };

    public string BecauseText => string.Join(Environment.NewLine, Finding.Because);

    public bool HasBecause => Finding.Because.Count > 0;

    public IReadOnlyList<FileSpotViewModel> Spots { get; } = [.. finding.Spots.Take(MostSpots).Select(s => new FileSpotViewModel(s, root))];

    public bool HasMore => Finding.Spots.Count > MostSpots;

    public string MoreText => $"and {Finding.Spots.Count - MostSpots} more";
}

/// <summary>A numbered step.</summary>
public sealed record MigrationStepViewModel(string Number, string Text);

/// <summary>A project in its place in the order.</summary>
public sealed class MigrationProjectRowViewModel(MigrationProject project, int number, string root, int target)
{
    public MigrationProject Project { get; } = project;

    public string Number { get; } = $"{number}";

    public string Name => Project.Name;

    public string KindText { get; } = project.Kind switch
    {
        MigrationKind.Tests => "Tests",
        MigrationKind.WebForms => "Web Forms site",
        MigrationKind.Web => "ASP.NET site",
        MigrationKind.WcfService => "WCF service",
        MigrationKind.WindowsService => "Windows service",
        MigrationKind.Desktop => "Desktop app",
        MigrationKind.Console => "Console app",
        _ => "Library",
    };

    public string InfoText => $"{KindText} · {Project.Framework}" + (Project.FilesToChange > 0 ? $" · {SolutionRowViewModel.Plural(Project.FilesToChange, "file")} to change" : string.Empty);

    public string LevelText => FrameworkMigration.LevelText(Project.Level);

    public string LevelTip => Project.Level switch
    {
        MigrationLevel.Rewrite => "Some parts have to be rewritten",
        MigrationLevel.Change => "Some code has to change",
        _ => "Only project and configuration files change",
    };

    public string LevelClass => ClassOf(Project.Level);

    public string RelativePath { get; } = FolderWalker.Relative(root, project.Path);

    public string TargetText { get; } = $"{project.Framework} → {FrameworkMigration.TargetFor(project, target)}";

    public string DependsOnText => Project.DependsOn.Count == 0 ? "Depends on no other .NET Framework project." : $"Depends on {string.Join(", ", Project.DependsOn.Select(p => p.Name))}.";

    public string UsedByText => Project.UsedBy.Count == 0 ? "No other project waits for it." : $"Used by {string.Join(", ", Project.UsedBy.Select(p => p.Name))}.";

    public IReadOnlyList<MigrationStepViewModel> Steps { get; } = [.. FrameworkMigration.StepsFor(project, target).Select((s, i) => new MigrationStepViewModel($"{i + 1}.", s))];

    public IReadOnlyList<MigrationFindingViewModel> Findings { get; } = [.. project.Findings.Select(f => new MigrationFindingViewModel(f, root))];

    public string FindingsTitle => $"IN THE WAY · {Findings.Count}";

    internal static string ClassOf(MigrationLevel level) => level switch
    {
        MigrationLevel.Rewrite => "bad",
        MigrationLevel.Change => "warn",
        _ => "info",
    };
}

/// <summary>
/// What stands between the .NET Framework projects of a solution and modern .NET, and in which order to move them.
/// It only reads: the .NET upgrade tool is the one that writes, once a project is on modern .NET.
/// </summary>
public sealed partial class FrameworkMigrationViewModel(IToolHost host) : WorkspaceToolViewModel(host)
{
    private static readonly int s_target = CentralPackages.FrameworkVersion(CentralPackages.FrameworkSuggestions[0])!.Major;

    private CodeOpener? _editor;
    private bool _editorKnown;

    public ObservableCollection<MigrationSolutionRowViewModel> Solutions { get; } = [];

    public ObservableCollection<MigrationProjectRowViewModel> Projects { get; } = [];

    [ObservableProperty]
    private MigrationSolutionRowViewModel? _selected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProject))]
    private MigrationProjectRowViewModel? _selectedProject;

    /// <summary>Start with Shop.Core</summary>
    [ObservableProperty]
    private string _startText = string.Empty;

    /// <summary>It doesn't depend on...</summary>
    [ObservableProperty]
    private string _whyText = string.Empty;

    [ObservableProperty]
    private string _totalsText = string.Empty;

    /// <summary>Projects of the solution this tool can't read.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNotRead))]
    private string _notReadText = string.Empty;

    public bool HasNotRead => NotReadText.Length > 0;

    public bool HasSolutions => Solutions.Count > 0;

    public bool HasProject => SelectedProject is not null;

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the .NET Framework projects under {folder}...";
        var found = await Task.Run(() => FrameworkMigration.Scan(folder, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(true);
        var solution = Selected?.Solution.Path;
        var project = SelectedProject?.Project.Path;
        Solutions.Clear();
        foreach (var item in found)
        {
            Solutions.Add(new MigrationSolutionRowViewModel(item, folder));
        }

        OnPropertyChanged(nameof(HasSolutions));
        var projects = found.SelectMany(s => s.Projects).Distinct().ToList();
        Summary = projects.Count == 0 ? $"No .NET Framework projects under {folder}."
            : $"{SolutionRowViewModel.Plural(projects.Count, "project")} on .NET Framework: {projects.Count(p => p.Level == MigrationLevel.Convert)} only to convert, "
              + $"{projects.Count(p => p.Level == MigrationLevel.Change)} with code to change, {projects.Count(p => p.Level == MigrationLevel.Rewrite)} with parts to rewrite.";
        Selected = Solutions.FirstOrDefault(s => s.Solution.Path == solution) ?? Solutions.FirstOrDefault();
        SelectedProject = Projects.FirstOrDefault(p => p.Project.Path == project) ?? SelectedProject;
    }

    partial void OnSelectedChanged(MigrationSolutionRowViewModel? value)
    {
        Projects.Clear();
        if (value?.Solution is not { } solution)
        {
            StartText = WhyText = TotalsText = NotReadText = string.Empty;
            SelectedProject = null;
            return;
        }

        foreach (var (index, project) in solution.Projects.Index())
        {
            Projects.Add(new MigrationProjectRowViewModel(project, index + 1, solution.Root, s_target));
        }

        var why = FrameworkMigration.WhyFirst(solution);
        StartText = $"Start with {solution.First.Name}";
        WhyText = $"{char.ToUpperInvariant(why[0])}{why[1..]}.";
        TotalsText = $"{SolutionRowViewModel.Plural(solution.Projects.Count, "project")} on .NET Framework"
            + (solution.Modern.Count > 0 ? $", {solution.Modern.Count} on modern .NET or .NET Standard" : string.Empty) + ".";
        NotReadText = solution.NotRead.Count == 0 ? string.Empty : $"Not analysed (another kind of project, or one that isn't there): {string.Join(", ", solution.NotRead)}.";
        SelectedProject = Projects[0];
    }

    /// <summary>Opens the file at the line in Visual Studio, VS Code or Rider, or in the system's editor when there is none.</summary>
    [RelayCommand]
    private async Task OpenSpotAsync(FileSpotViewModel? spot)
    {
        if (spot is null)
        {
            return;
        }

        if (!_editorKnown)
        {
            var editors = await Task.Run(CodeOpener.Find).ConfigureAwait(true);
            _editor = editors.Count > 0 ? editors[0] : null;
            _editorKnown = true;
        }

        if (_editor?.Open(spot.Spot.Path, spot.Spot.Line) != true)
        {
            await OpenPathCommand.ExecuteAsync(spot.Spot.Path).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task CopyPlanAsync()
    {
        if (Selected is { } row)
        {
            await Host.Clipboard.SetTextAsync(FrameworkMigration.ToMarkdown(row.Solution, s_target)).ConfigureAwait(true);
            Host.Notifier.ShowInfo("Copied the plan as a Markdown checklist.");
        }
    }
}
