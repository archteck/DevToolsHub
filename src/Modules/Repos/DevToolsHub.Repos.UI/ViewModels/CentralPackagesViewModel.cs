using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A repository of the workspace, with what moving it to central package management would do.</summary>
public sealed class CentralRepoRowViewModel(CentralPackagesAnalysis analysis, string root)
{
    public CentralPackagesAnalysis Analysis { get; } = analysis;

    public string Name => FolderWalker.Relative(root, Analysis.Root);

    private int ToMove => Analysis.Packages.Sum(p => p.Uses.Count);

    public string CountsText => $"{SolutionRowViewModel.Plural(Analysis.Projects.Count, "project")} · {SolutionRowViewModel.Plural(Analysis.Packages.Count, "package")}";

    public string StateText => Analysis.Projects.Count == 0 ? "No projects"
        : ToMove == 0 ? (Analysis.HasPackagesProps ? "Central" : "No versions")
        : SolutionRowViewModel.Plural(ToMove, "version") + " to move";

    public string StateClass => Analysis.Projects.Count == 0 ? "info" : ToMove == 0 ? "good" : "warn";
}

/// <summary>A package in the plan: the central version and who asked for what.</summary>
public sealed class CentralPackageRowViewModel(CentralPackage package)
{
    public CentralPackage Package { get; } = package;

    public string Id => Package.Id;

    public string Version => Package.Version;

    public string UsesText => Package.Uses.Count == 1 ? "1 project" : $"{Package.Uses.Count} projects";

    public bool HasConflict => Package.HasConflict;

    public string ConflictText => !Package.HasConflict ? string.Empty
        : "Also: " + string.Join(", ", Package.Conflicts.Select(c => $"{c.Version} in {Path.GetFileNameWithoutExtension(c.Project)}"));
}

/// <summary>A property every project repeats, with a box to move it.</summary>
public sealed partial class CommonPropertyViewModel(CommonProperty property, Action changed) : ObservableObject
{
    public CommonProperty Property { get; } = property;

    public string Text => $"{Property.Name} = {Property.Value}";

    [ObservableProperty]
    private bool _isChecked = true;

    partial void OnIsCheckedChanged(bool value) => changed();
}

/// <summary>A file in the plan.</summary>
public sealed class FileChangeRowViewModel(FileChange change, string root)
{
    public FileChange Change { get; } = change;

    public string Name => FolderWalker.Relative(root, Change.Path);

    public string KindText => Change.IsNew ? "new" : "changed";

    public string KindClass => Change.IsNew ? "good" : "info";
}

/// <summary>
/// Moves a repository to central package management: every PackageReference version goes to
/// Directory.Packages.props, and the properties every project repeats to Directory.Build.props.
/// Nothing is written until Apply; each file can be read first.
/// </summary>
public sealed partial class CentralPackagesViewModel(IToolHost host) : WorkspaceToolViewModel(host)
{
    private string? _root;

    public ObservableCollection<CentralRepoRowViewModel> Repositories { get; } = [];

    public ObservableCollection<CentralPackageRowViewModel> Packages { get; } = [];

    public ObservableCollection<CommonPropertyViewModel> Properties { get; } = [];

    public ObservableCollection<FileChangeRowViewModel> Changes { get; } = [];

    public ObservableCollection<string> Warnings { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private CentralRepoRowViewModel? _selected;

    [ObservableProperty]
    private FileChangeRowViewModel? _selectedChange;

    /// <summary>A project that asked for another version than the central one keeps it, as VersionOverride.</summary>
    [ObservableProperty]
    private bool _keepOwnVersions;

    [ObservableProperty]
    private string _planSummary = string.Empty;

    public bool HasSelection => Selected is not null;

    public bool HasRepositories => Repositories.Count > 0;

    public bool HasProperties => Properties.Count > 0;

    public bool HasWarnings => Warnings.Count > 0;

    public bool HasConflicts => Packages.Any(p => p.HasConflict);

    public string WarningsText => string.Join(Environment.NewLine, Warnings);

    public string PreviewText => SelectedChange?.Change.After ?? string.Empty;

    public string PreviewTitle => SelectedChange is null ? "PREVIEW" : $"PREVIEW · {SelectedChange.Name}";

    partial void OnSelectedChanged(CentralRepoRowViewModel? value) => ShowPlan(value?.Analysis);

    partial void OnKeepOwnVersionsChanged(bool value) => RebuildChanges();

    partial void OnSelectedChangeChanged(FileChangeRowViewModel? value)
    {
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(PreviewTitle));
    }

    protected override async Task ScanCoreAsync(string folder)
    {
        Summary = $"Reading the projects under {folder}...";
        var analyses = await Task.Run(() => FolderWalker.Repositories(folder)
            .DefaultIfEmpty(folder)
            .Select(CentralPackages.Analyse)
            .Where(a => a.Projects.Count > 0)
            .ToList()).ConfigureAwait(true);
        _root = folder;
        var previous = Selected?.Analysis.Root;
        Repositories.Clear();
        foreach (var analysis in analyses)
        {
            Repositories.Add(new CentralRepoRowViewModel(analysis, folder));
        }

        OnPropertyChanged(nameof(HasRepositories));
        var pending = Repositories.Count(r => r.StateClass == "warn");
        Summary = Repositories.Count == 0
            ? $"No .NET projects under {folder}."
            : $"{Repositories.Count} repositories with projects · {pending} with package versions still in the projects.";
        Selected = Repositories.FirstOrDefault(r => string.Equals(r.Analysis.Root, previous, StringComparison.OrdinalIgnoreCase))
                   ?? Repositories.FirstOrDefault(r => r.StateClass == "warn");
    }

    private void ShowPlan(CentralPackagesAnalysis? analysis)
    {
        Packages.Clear();
        Properties.Clear();
        Warnings.Clear();
        if (analysis is not null)
        {
            foreach (var package in analysis.Packages)
            {
                Packages.Add(new CentralPackageRowViewModel(package));
            }

            foreach (var property in analysis.CommonProperties)
            {
                Properties.Add(new CommonPropertyViewModel(property, RebuildChanges));
            }

            foreach (var warning in analysis.Warnings)
            {
                Warnings.Add(warning);
            }
        }

        OnPropertyChanged(nameof(HasProperties));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(WarningsText));
        RebuildChanges();
    }

    private void RebuildChanges()
    {
        var keep = SelectedChange?.Change.Path;
        Changes.Clear();
        if (Selected?.Analysis is not { } analysis || _root is null)
        {
            PlanSummary = string.Empty;
            SelectedChange = null;
            return;
        }

        try
        {
            var moving = Properties.Where(p => p.IsChecked).Select(p => p.Property.Name).ToList();
            foreach (var change in CentralPackages.Plan(analysis, moving, KeepOwnVersions))
            {
                Changes.Add(new FileChangeRowViewModel(change, analysis.Root));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            PlanSummary = "Couldn't read the projects: " + ex.Message;
            return;
        }

        var conflicts = Packages.Count(p => p.HasConflict);
        var projects = Changes.Count(c => !c.Change.IsNew && !c.Name.StartsWith("Directory.", StringComparison.OrdinalIgnoreCase));
        PlanSummary = $"{SolutionRowViewModel.Plural(Packages.Count, "package")} to Directory.Packages.props · {SolutionRowViewModel.Plural(projects, "project")} without versions · "
                      + $"{Properties.Count(p => p.IsChecked)} properties to Directory.Build.props"
                      + (conflicts > 0 ? $" · {SolutionRowViewModel.Plural(conflicts, "package")} had different versions: the highest wins" + (KeepOwnVersions ? " (the others stay as VersionOverride)." : ".") : ".");
        SelectedChange = Changes.FirstOrDefault(c => c.Change.Path == keep) ?? Changes.FirstOrDefault();
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (Selected is null || Changes.Count == 0 || IsBusy)
        {
            return;
        }

        if (!await Host.Dialogs.ConfirmAsync("Move to central package management?",
                $"Writes {Changes.Count} files in {Selected.Name}. Commit or stash your changes first, so git can show (or undo) exactly what changed.",
                "Write the files").ConfigureAwait(true))
        {
            return;
        }

        try
        {
            await CentralPackages.ApplyAsync(Changes.Select(c => c.Change)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Wrote {Changes.Count} files. Run dotnet restore (or build) to check it.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't write the files: " + ex.Message);
        }

        await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task CopyPreviewAsync() => CopyTextCommand.ExecuteAsync(PreviewText);
}
