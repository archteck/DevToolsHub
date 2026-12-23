using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A repository with the frameworks its projects are on.</summary>
public sealed class UpgradeRepoRowViewModel(UpgradeRepository repository, string workspace, DateOnly today)
{
    private readonly SupportState _state = repository.Frameworks.Where(f => CentralPackages.FrameworkVersion(f) is not null)
        .Select(f => DotnetSupport.Describe(f, today).State).DefaultIfEmpty(SupportState.Unknown).Aggregate(Worst);

    public UpgradeRepository Repository { get; } = repository;

    public string Name { get; } = FolderWalker.Relative(workspace, repository.Root);

    public string FrameworksText { get; } = string.Join(", ", repository.Frameworks);

    public string StateText => _state switch
    {
        SupportState.OutOfSupport => "Out of support",
        SupportState.EndingSoon => "Support ends soon",
        SupportState.Supported => "Supported",
        _ => "No end date",
    };

    public string StateClass => _state switch
    {
        SupportState.OutOfSupport => "bad",
        SupportState.EndingSoon => "warn",
        SupportState.Supported => "good",
        _ => "info",
    };

    private static SupportState Worst(SupportState a, SupportState b)
    {
        SupportState[] order = [SupportState.OutOfSupport, SupportState.EndingSoon, SupportState.Supported, SupportState.Unknown];
        return Array.IndexOf(order, a) <= Array.IndexOf(order, b) ? a : b;
    }
}

/// <summary>A kind of change, with a box to leave it out.</summary>
public sealed partial class UpgradeStepViewModel(UpgradeArea area, string title, Action changed) : ObservableObject
{
    public UpgradeArea Area { get; } = area;

    public string Title { get; } = title;

    [ObservableProperty]
    private bool _isChecked = true;

    /// <summary>net8.0 → net11.0 in 3 files.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _lines = [];

    /// <summary>The repository has something of this kind to change.</summary>
    [ObservableProperty]
    private bool _isNeeded;

    partial void OnIsCheckedChanged(bool value) => changed();
}

/// <summary>A place in a file, to open.</summary>
public sealed class FileSpotViewModel(FileSpot spot, string root)
{
    public FileSpot Spot { get; } = spot;

    public string Text { get; } = $"{FolderWalker.Relative(root, spot.Path)}:{spot.Line}";
}

/// <summary>Something to do by hand.</summary>
public sealed class UpgradeTaskViewModel(UpgradeTask task, string root)
{
    private const int MostSpots = 6;

    public UpgradeTask Task { get; } = task;

    public string Title => Task.Title;

    public string Advice => Task.Advice;

    public string? Url => Task.Url;

    public bool HasUrl => Task.Url is not null;

    public string VersionText => Task.Major > 0 ? $".NET {Task.Major}" : "This repository";

    public string StateClass => Task.Major > 0 ? "info" : "warn";

    public string BecauseText => string.Join(Environment.NewLine, Task.Because);

    public bool HasBecause => Task.Because.Count > 0;

    public IReadOnlyList<FileSpotViewModel> Spots { get; } = [.. task.Spots.Take(MostSpots).Select(s => new FileSpotViewModel(s, root))];

    public bool HasMore => Task.Spots.Count > MostSpots;

    public string MoreText => $"and {Task.Spots.Count - MostSpots} more";
}

/// <summary>
/// Moves a repository to a newer .NET: shows every file to change (frameworks, global.json, Microsoft packages, tools,
/// pipelines, Dockerfiles) as a diff, and the breaking changes that touch what the code uses.
/// </summary>
public sealed partial class DotnetUpgradeViewModel : FileWritingToolViewModel
{
    private readonly IDotnetCli _dotnet;
    private readonly IPackageSource _feeds;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, string> _versions = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _installedSdks = [];
    private UpgradePlan? _plan;
    private bool _showing;
    private int _versionsFor;
    private Finished? _finished;
    private CodeOpener? _editor;
    private bool _editorKnown;

    public DotnetUpgradeViewModel(IToolHost host, IDotnetCli dotnet, IPackageSource feeds, TimeProvider time)
        : base(host)
    {
        _dotnet = dotnet;
        _feeds = feeds;
        _time = time;
        Steps =
        [
            new(UpgradeArea.Frameworks, "Target framework of the projects", Rebuild),
            new(UpgradeArea.Sdk, "SDK in global.json", Rebuild),
            new(UpgradeArea.Packages, "Microsoft packages that follow the version", Rebuild),
            new(UpgradeArea.Tools, "dotnet-ef in the tool manifest", Rebuild),
            new(UpgradeArea.Pipelines, "SDK installed by the pipelines", Rebuild),
            new(UpgradeArea.Containers, "Images in Dockerfiles", Rebuild),
        ];
    }

    public ObservableCollection<UpgradeRepoRowViewModel> Repositories { get; } = [];

    public IReadOnlyList<UpgradeStepViewModel> Steps { get; }

    public ObservableCollection<UpgradeTaskViewModel> Tasks { get; } = [];

    public ObservableCollection<FileChangeRowViewModel> Changes { get; } = [];

    public IReadOnlyList<string> Targets { get; } = CentralPackages.FrameworkSuggestions;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection), nameof(HasMultiTargeting))]
    private UpgradeRepoRowViewModel? _selected;

    [ObservableProperty]
    private string _target = CentralPackages.FrameworkSuggestions[0];

    [ObservableProperty]
    private bool _keepOlderFrameworks = true;

    [ObservableProperty]
    private string _planSummary = string.Empty;

    [ObservableProperty]
    private string _versionsText = string.Empty;

    [ObservableProperty]
    private FileChangeRowViewModel? _selectedChange;

    public bool HasRepositories => Repositories.Count > 0;

    public bool HasSelection => Selected is not null;

    public bool HasMultiTargeting => Selected?.Repository.Projects.Any(p => p.TargetFrameworks.Count > 1) == true;

    public bool HasPackages => Selected is { } row && DotnetUpgrade.PackagesToUpgrade(row.Repository, TargetMajor).Count > 0;

    public bool HasChanges => Changes.Count > 0;

    public string TasksTitle => $"BY HAND · {Tasks.Count}";

    public string FilesTitle => $"FILES · {Changes.Count}";

    /// <summary>Microsoft's lists for each version on the way.</summary>
    public ObservableCollection<OfficialListViewModel> OfficialLists { get; } = [];

    private int TargetMajor => CentralPackages.FrameworkVersion(Target)?.Major ?? 0;

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the projects and the code under {folder}...";
        var sdks = _dotnet.RunAsync(Path.GetTempPath(), ["--list-sdks"], TimeSpan.FromSeconds(20), cancellationToken);
        var today = DateOnly.FromDateTime(_time.GetLocalNow().Date);
        var found = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken)
            .DefaultIfEmpty(folder)
            .Select(r => DotnetUpgrade.Scan(r, cancellationToken))
            .Where(r => r.Projects.Count > 0)
            .Select(r => new UpgradeRepoRowViewModel(r, folder, today))
            .ToList(), cancellationToken).ConfigureAwait(true);
        _installedSdks = CentralPackages.ParseSdkList(await sdks.ConfigureAwait(true) is { Success: true } list ? list.Output : null);
        var previous = Selected?.Repository.Root;
        _showing = true;
        Repositories.Clear();
        foreach (var row in found)
        {
            Repositories.Add(row);
        }

        _showing = false;
        OnPropertyChanged(nameof(HasRepositories));
        var late = Repositories.Count(r => r.StateClass is "bad" or "warn");
        Summary = Repositories.Count == 0 ? $"No .NET projects under {folder}."
            : $"{SolutionRowViewModel.Plural(Repositories.Count, "repository", "repositories")} · {late} on a .NET out of support, or close to it.";
        Selected = Repositories.FirstOrDefault(r => r.Repository.Root == previous) ?? Repositories.FirstOrDefault(r => r.StateClass is "bad" or "warn") ?? Repositories.FirstOrDefault();
    }

    partial void OnSelectedChanged(UpgradeRepoRowViewModel? value) => Rebuild();

    partial void OnTargetChanged(string value)
    {
        _versions.Clear();
        Rebuild();
    }

    partial void OnKeepOlderFrameworksChanged(bool value) => Rebuild();

    private UpgradeOptions Options() => new(TargetMajor)
    {
        Areas = Steps.Where(s => s.IsChecked).Select(s => s.Area).ToHashSet(),
        KeepOlderFrameworks = KeepOlderFrameworks,
        SdkVersion = CentralPackages.BestSdkFor(Target, _installedSdks),
        PackageVersions = _versions,
    };

    private void Rebuild()
    {
        if (_showing)
        {
            return;
        }

        var keep = SelectedChange?.Change.Path;
        Changes.Clear();
        Tasks.Clear();
        OfficialLists.Clear();
        _plan = null;
        if (Selected?.Repository is { } repository && TargetMajor > 0)
        {
            // What there would be to change with every box ticked: a box with nothing behind it isn't shown.
            var options = Options();
            var everything = DotnetUpgrade.Plan(repository, options with { Areas = Enum.GetValues<UpgradeArea>().ToHashSet() });
            _plan = DotnetUpgrade.Plan(repository, options);
            foreach (var step in Steps)
            {
                var edits = everything.Edits.Where(e => e.Area == step.Area).ToList();
                step.IsNeeded = edits.Count > 0;
                step.Lines = Describe(edits, repository.Root);
            }

            foreach (var change in _plan.Changes)
            {
                Changes.Add(new FileChangeRowViewModel(change, repository.Root));
            }

            if (_plan.Changes.Count > 0 || repository.Current < TargetMajor)
            {
                foreach (var task in _plan.Tasks)
                {
                    Tasks.Add(new UpgradeTaskViewModel(task, repository.Root));
                }

                for (var major = Math.Max((repository.Oldest ?? TargetMajor) + 1, 6); major <= TargetMajor; major++)
                {
                    foreach (var (title, url) in DotnetUpgradeNotes.OfficialLists(major))
                    {
                        OfficialLists.Add(new OfficialListViewModel(title, url));
                    }
                }
            }

            else if (_finished is { } finished && finished.Root == repository.Root)
            {
                // Just written: what is left to do by hand stays in sight.
                finished.Tasks.ForEach(Tasks.Add);
                finished.Lists.ForEach(OfficialLists.Add);
            }

            var support = DotnetSupport.Describe(Target, DateOnly.FromDateTime(_time.GetLocalNow().Date)).StateText;
            PlanSummary = Changes.Count == 0
                ? everything.Changes.Count > 0 ? "Every kind of change is unticked." : $"Already on {Target} or later: nothing to change."
                : $"{SolutionRowViewModel.Plural(Changes.Count, "file")} to change and {SolutionRowViewModel.Plural(Tasks.Count, "thing")} to look at. {Target}: {char.ToLowerInvariant(support[0])}{support[1..]}.";
        }
        else
        {
            PlanSummary = string.Empty;
        }

        SelectedChange = Changes.FirstOrDefault(c => c.Change.Path == keep) ?? Changes.FirstOrDefault();
        VersionsText = _versions.Count == 0
            ? $"The packages go to {TargetMajor}.0.0. Ask your feeds for the newest patch of each one."
            : $"With the newest {TargetMajor}.x of {SolutionRowViewModel.Plural(_versionsFor, "package")}, from your feeds.";
        OnPropertyChanged(nameof(HasPackages));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(TasksTitle));
        OnPropertyChanged(nameof(FilesTitle));
    }

    private static IReadOnlyList<string> Describe(List<UpgradeEdit> edits, string root) =>
    [
        .. edits.GroupBy(e => e.Area == UpgradeArea.Packages ? $"{e.What} {e.From} → {e.To}" : e.Area is UpgradeArea.Sdk or UpgradeArea.Frameworks or UpgradeArea.Pipelines ? $"{e.From} → {e.To}" : $"{e.What} {e.From} → {e.To}")
            .Select(g => (Text: g.Key, Files: g.Select(e => e.Path).Distinct().ToList()))
            .Select(g => $"{g.Text} in {(g.Files.Count == 1 ? FolderWalker.Relative(root, g.Files[0]) : $"{g.Files.Count} files")}"),
    ];

    /// <summary>The newest version of each package for the target, from the feeds of the repository's nuget.config.</summary>
    [RelayCommand]
    private async Task FindVersionsAsync()
    {
        if (Selected?.Repository is not { } repository || IsBusy)
        {
            return;
        }

        var target = TargetMajor;
        IsBusy = true;
        try
        {
            var ids = DotnetUpgrade.PackagesToUpgrade(repository, target).Select(p => p.Id).Append("dotnet-ef").ToList();
            var feeds = await Task.Run(() => new NuGetConfigReader().ForDirectory(repository.Root)).ConfigureAwait(true);
            var lookups = await Task.WhenAll(ids.Select(async id => (Id: id, Lookup: await _feeds.GetPackageAsync(id, feeds.For(id)).ConfigureAwait(true)))).ConfigureAwait(true);
            if (target != TargetMajor || Selected?.Repository != repository)
            {
                return;
            }

            var missing = new List<string>();
            _versions.Clear();
            foreach (var (id, lookup) in lookups)
            {
                if (lookup.Info?.Versions.Where(v => v.Listed && !v.Version.IsPrerelease && v.Version.Major == target).Select(v => v.Version).Max() is { } newest)
                {
                    _versions[id] = newest.ToString();
                }
                else
                {
                    missing.Add(id);
                }
            }

            missing.Remove("dotnet-ef");
            _versionsFor = ids.Count - 1 - missing.Count;
            Rebuild();
            if (missing.Count > 0)
            {
                Host.Notifier.ShowError($"No {target}.x on your feeds for {string.Join(", ", missing)}" + (lookups.SelectMany(l => l.Lookup.Errors).FirstOrDefault() is { } error ? $" ({error})." : ": it may be gone, or renamed."));
            }
            else
            {
                Host.Notifier.ShowInfo($"Found the newest {target}.x of {SolutionRowViewModel.Plural(_versionsFor, "package")}.");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (Selected is null || _plan is null || Changes.Count == 0 || IsBusy)
        {
            return;
        }

        if (!await Host.Dialogs.ConfirmAsync($"Upgrade {Selected.Name} to {Target}?",
                $"Writes {SolutionRowViewModel.Plural(Changes.Count, "file")}. Commit or stash your changes first, so git can show exactly what changed. Undo puts the files back while the tool is open.",
                "Write the files").ConfigureAwait(true))
        {
            return;
        }

        // Once the files are written there is nothing to upgrade: the list of what is left is kept from before.
        var finished = new Finished(Selected.Repository.Root, [.. Tasks], [.. OfficialLists], DotnetUpgrade.ToMarkdown(Selected.Repository, Options(), _plan));
        if (await WriteAsync(_plan.Changes, $"Wrote {SolutionRowViewModel.Plural(Changes.Count, "file")}. Now build and run the tests: Check it opens Ready for a PR.").ConfigureAwait(true))
        {
            _finished = finished;
            await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
        }
    }

    /// <summary>The repository that shows was just upgraded: next is to build and test it.</summary>
    public bool CanCheck => _finished is { } finished && finished.Root == Selected?.Repository.Root && !HasChanges;

    /// <summary>Ready for a PR builds and tests: this only opens it at the repository.</summary>
    [RelayCommand]
    private Task CheckAsync() => Selected is { } row ? Host.Tools.OpenAsync(new ToolTarget("pr-check", row.Repository.Root)) : Task.CompletedTask;

    private sealed record Finished(string Root, List<UpgradeTaskViewModel> Tasks, List<OfficialListViewModel> Lists, string Markdown);

    protected override Task AfterUndoAsync()
    {
        _finished = null;
        return ScanCommand.ExecuteAsync(null);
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
    private async Task CopyChecklistAsync()
    {
        if (Selected is { } row && _plan is not null)
        {
            await Host.Clipboard.SetTextAsync(!HasChanges && _finished?.Root == row.Repository.Root ? _finished.Markdown
                : DotnetUpgrade.ToMarkdown(row.Repository, Options(), _plan)).ConfigureAwait(true);
            Host.Notifier.ShowInfo("Copied the checklist as Markdown.");
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            (_feeds as IDisposable)?.Dispose();
        }
    }
}

/// <summary>A link to Microsoft's list of breaking changes.</summary>
public sealed record OfficialListViewModel(string Title, string Url);
