using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A target framework in the summary: how many projects use it. A click filters on it.</summary>
public sealed partial class FrameworkChipViewModel(FrameworkInfo info, int count) : ObservableObject
{
    public FrameworkInfo Info { get; } = info;

    public string Moniker => Info.Moniker;

    public string Text => $"{Info.Moniker}  {count}";

    public string Tip => $"{Info.Name}: {Info.StateText}. {count} project(s).";

    public string StateClass => StateName(Info.State);

    [ObservableProperty]
    private bool _isSelected;

    internal static string StateName(SupportState state) => state switch
    {
        SupportState.OutOfSupport => "bad",
        SupportState.EndingSoon => "warn",
        SupportState.Supported => "good",
        _ => "info",
    };
}

/// <summary>One project row.</summary>
public sealed class ProjectRowViewModel(ProjectInfo project, string root, DateOnly today)
{
    public ProjectInfo Project { get; } = project;

    public string Name => Project.Name;

    public string Repository => Project.Repository is null ? string.Empty : FolderWalker.Relative(root, Project.Repository);

    public string RelativePath => FolderWalker.Relative(root, Project.Path);

    public string Folder => Path.GetDirectoryName(Project.Path) ?? root;

    public IReadOnlyList<FrameworkInfo> Frameworks { get; } = [.. project.TargetFrameworks.Select(f => DotnetSupport.Describe(f, today))];

    public string FrameworksText => Project.TargetFrameworks.Count == 0 ? "(none found)" : string.Join(", ", Project.TargetFrameworks);

    /// <summary>The worst support state of its frameworks: one out of support makes the project need work.</summary>
    public SupportState WorstState => Frameworks.Count == 0 ? SupportState.Unknown
        : Frameworks.Any(f => f.State == SupportState.OutOfSupport) ? SupportState.OutOfSupport
        : Frameworks.Any(f => f.State == SupportState.EndingSoon) ? SupportState.EndingSoon
        : Frameworks.All(f => f.State == SupportState.Unknown) ? SupportState.Unknown
        : SupportState.Supported;

    public string StateClass => FrameworkChipViewModel.StateName(WorstState);

    public string SupportText => Frameworks.Count == 0 ? string.Empty
        : string.Join(" / ", Frameworks.Select(f => f.StateText).Distinct());

    public string SupportShort => Frameworks.Count == 0 ? string.Empty
        : string.Join(" / ", Frameworks.Select(f => f.ShortText).Distinct());

    public string Kind => (Project.SdkStyle ? Project.Sdk.Replace("Microsoft.NET.Sdk", "SDK", StringComparison.Ordinal) : "Old-style")
                          + (Project.IsTestProject ? " · tests" : string.Empty)
                          + (Project.OutputType.Equals("Exe", StringComparison.OrdinalIgnoreCase) || Project.OutputType.Equals("WinExe", StringComparison.OrdinalIgnoreCase) ? " · app" : string.Empty);

    public string CountsText => $"{Project.ProjectReferences.Count} refs · {Project.Packages.Count} packages";

    public string GlobalJsonText => Project.GlobalJsonSdk is { } sdk ? "global.json SDK " + sdk : "no global.json";

    public string ReferencesText => Project.ProjectReferences.Count == 0 ? "None." : string.Join(Environment.NewLine, Project.ProjectReferences.Order(StringComparer.OrdinalIgnoreCase));

    public string PackagesText => Project.Packages.Count == 0 ? "None."
        : string.Join(Environment.NewLine, Project.Packages.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Select(p => p.Version is null ? p.Id : $"{p.Id}  {p.Version}"));

    public bool Matches(string text) =>
        text.Length == 0 || RelativePath.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Project.TargetFrameworks.Any(f => f.Contains(text, StringComparison.OrdinalIgnoreCase))
        || Project.Packages.Any(p => p.Id.Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Every .NET project in the workspace: framework and its support, SDK, references and packages.</summary>
public sealed partial class ProjectInventoryViewModel(IToolHost host, TimeProvider clock) : WorkspaceToolViewModel(host), IShowsTarget
{
    private List<ProjectRowViewModel> _all = [];
    private string? _root;

    public ObservableCollection<ProjectRowViewModel> Projects { get; } = [];

    public ObservableCollection<FrameworkChipViewModel> FrameworkChips { get; } = [];

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private bool _hideTests;

    [ObservableProperty]
    private bool _onlyNeedingWork;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ProjectRowViewModel? _selected;

    public bool HasSelection => Selected is not null;

    public bool HasProjects => _all.Count > 0;

    private DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnHideTestsChanged(bool value) => ApplyFilter();

    partial void OnOnlyNeedingWorkChanged(bool value) => ApplyFilter();

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the projects under {folder}...";
        var projects = await Task.Run(() => ProjectInventory.Scan(folder, cancellationToken), cancellationToken).ConfigureAwait(true);
        var today = Today;
        _root = folder;
        _all = [.. projects.Select(p => new ProjectRowViewModel(p, folder, today))
            .OrderBy(r => r.WorstState switch { SupportState.OutOfSupport => 0, SupportState.EndingSoon => 1, _ => 2 })
            .ThenBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)];
        FrameworkChips.Clear();
        foreach (var group in _all.SelectMany(r => r.Frameworks).GroupBy(f => f.Moniker, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.First().State switch { SupportState.OutOfSupport => 0, SupportState.EndingSoon => 1, SupportState.Supported => 2, _ => 3 })
                     .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            FrameworkChips.Add(new FrameworkChipViewModel(group.First(), group.Count()));
        }

        ApplyFilter();
        OnPropertyChanged(nameof(HasProjects));
        var old = _all.Count(r => r.WorstState == SupportState.OutOfSupport);
        var soon = _all.Count(r => r.WorstState == SupportState.EndingSoon);
        var repos = _all.Select(r => r.Project.Repository).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Summary = _all.Count == 0
            ? $"No .csproj, .fsproj or .vbproj under {folder}."
            : $"{_all.Count} projects in {repos} repositories · {old} on a framework out of support · {soon} ending within six months.";
    }

    /// <summary>The item is a framework: its projects show.</summary>
    public Task ShowAsync(ToolTarget target) => ShowTargetAsync(target);

    protected override bool TryShow(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (FrameworkChips.FirstOrDefault(c => c.Moniker.Equals(target.Item, StringComparison.OrdinalIgnoreCase)) is not { } wanted)
        {
            return false;
        }

        FilterText = string.Empty;
        HideTests = OnlyNeedingWork = false;
        foreach (var chip in FrameworkChips)
        {
            chip.IsSelected = chip == wanted;
        }

        ApplyFilter();
        return true;
    }

    [RelayCommand]
    private void ToggleFramework(FrameworkChipViewModel? chip)
    {
        if (chip is null)
        {
            return;
        }

        chip.IsSelected = !chip.IsSelected;
        ApplyFilter();
    }

    [RelayCommand]
    private async Task CopyCsvAsync()
    {
        if (_root is null || Projects.Count == 0)
        {
            return;
        }

        await Host.Clipboard.SetTextAsync(ProjectInventory.ToCsv(Projects.Select(r => r.Project), _root, Today)).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {Projects.Count} projects as CSV: paste them into Excel.");
    }

    [RelayCommand]
    private async Task SaveCsvAsync()
    {
        if (_root is null || Projects.Count == 0)
        {
            return;
        }

        var path = await Host.Dialogs.SaveFileAsync("Save the inventory", "projects.csv", [new FileFilter("CSV", ["*.csv"])]).ConfigureAwait(true);
        if (path is null)
        {
            return;
        }

        try
        {
            // With a BOM, so Excel reads the names as UTF-8.
            await File.WriteAllTextAsync(path, ProjectInventory.ToCsv(Projects.Select(r => r.Project), _root, Today), new System.Text.UTF8Encoding(true)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Saved {Projects.Count} projects to {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save: " + ex.Message);
        }
    }

    private void ApplyFilter()
    {
        var text = FilterText.Trim();
        var chosen = FrameworkChips.Where(c => c.IsSelected).Select(c => c.Moniker).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previous = Selected;
        Projects.Clear();
        foreach (var row in _all.Where(r => r.Matches(text)
                                            && (!HideTests || !r.Project.IsTestProject)
                                            && (!OnlyNeedingWork || r.WorstState is SupportState.OutOfSupport or SupportState.EndingSoon)
                                            && (chosen.Count == 0 || r.Project.TargetFrameworks.Any(chosen.Contains))))
        {
            Projects.Add(row);
        }

        Selected = previous is not null && Projects.Contains(previous) ? previous : null;
    }
}
