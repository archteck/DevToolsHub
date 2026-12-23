using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Toolbox.Core;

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

/// <summary>
/// A property of the repository's build, with a box to move it to Directory.Build.props and the value to give it:
/// pick one of the values the projects use, or type a new one (net8.0 to net11.0).
/// </summary>
public sealed partial class CommonPropertyViewModel : ObservableObject
{
    private readonly Action _changed;

    public CommonPropertyViewModel(RepoProperty property, Action changed)
    {
        Property = property;
        _changed = changed;
        _isChecked = property.MoveByDefault;
        _value = property.Value;
        Options = CentralPackages.IsFrameworkProperty(property.Name)
            ? [.. property.Values.Concat(CentralPackages.FrameworkSuggestions).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(v => CentralPackages.FrameworkVersion(v) ?? new Version(0, 0))]
            : property.Values;
    }

    public RepoProperty Property { get; }

    public string Name => Property.Name;

    /// <summary>The values found, and for a target framework the supported ones too.</summary>
    public IReadOnlyList<string> Options { get; }

    /// <summary>A property Directory.Build.props already has is there to stay: only its value can change.</summary>
    public bool CanMove => !Property.IsInBuildProps;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EffectText))]
    private bool _isChecked;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(EffectText), nameof(IsEdited))]
    private string _value;

    /// <summary>The user picked or typed a value, and some file has another one.</summary>
    public bool IsEdited => _picked && !string.IsNullOrWhiteSpace(Value)
                            && (Property.Differs || !Property.Values.Contains(Value.Trim(), StringComparer.Ordinal));

    private bool _picked;

    /// <summary>Goes to the plan: moved, or given a new value; null leaves the property as it is.</summary>
    public PropertyChoice? Choice => IsChecked && CanMove
        ? new PropertyChoice(Name, Value, Move: true)
        : IsEdited ? new PropertyChoice(Name, Value, Move: false) : null;

    public string FoundText => Property.Differs
        ? "Now: " + string.Join(", ", Property.Values.Select(v => $"{v} ({Where(v)})"))
        : Property.IsInBuildProps ? "In Directory.Build.props" + (Property.ProjectValues.Count > 0 ? $" and {Plural(Property.ProjectValues.Count, "project")}" : string.Empty)
        : $"Set by {Plural(Property.ProjectValues.Count, "project")}";

    public string EffectText => Choice switch
    {
        { Move: true } => $"→ Directory.Build.props = {Value}, out of the projects",
        { Move: false } when Property.IsInBuildProps => $"→ {Value} in Directory.Build.props" + (Property.ProjectValues.Count > 0 ? " and the projects that set it" : string.Empty),
        { Move: false } => $"→ {Value} in each project",
        _ => "No change",
    };

    public bool HasChoice => Choice is not null;

    partial void OnIsCheckedChanged(bool value)
    {
        OnPropertyChanged(nameof(HasChoice));
        _changed();
    }

    partial void OnValueChanged(string value)
    {
        _picked = true;
        OnPropertyChanged(nameof(HasChoice));
        _changed();
    }

    private string Where(string value)
    {
        var parts = new List<string>();
        if (string.Equals(Property.BuildPropsValue, value, StringComparison.OrdinalIgnoreCase))
        {
            parts.Add("Directory.Build.props");
        }

        var projects = Property.ProjectValues.Where(p => string.Equals(p.Value, value, StringComparison.OrdinalIgnoreCase)).ToList();
        if (projects.Count is > 0 and <= 2)
        {
            parts.AddRange(projects.Select(p => Path.GetFileNameWithoutExtension(p.Project)));
        }
        else if (projects.Count > 2)
        {
            parts.Add(Plural(projects.Count, "project"));
        }

        return string.Join(", ", parts);
    }

    private static string Plural(int count, string word) => SolutionRowViewModel.Plural(count, word);
}

/// <summary>A file in the plan.</summary>
public sealed class FileChangeRowViewModel(FileChange change, string root)
{
    public FileChange Change { get; } = change;

    public string Name => FolderWalker.Relative(root, Change.Path);

    public string KindText => Change.IsNew ? "new" : "changed";

    /// <summary>What changes in the file, line by line; every line is added in a new one.</summary>
    public DiffResult Diff => _diff ??= TextDiff.Compare(WithoutLastBreak(Change.Before ?? string.Empty), WithoutLastBreak(Change.After));

    private DiffResult? _diff;

    /// <summary>The changed lines and the ones around them.</summary>
    public IReadOnlyList<DiffLine> ChangedLines => _changedLines ??= TextDiff.OnlyChanges(Diff.Lines, context: 3);

    private IReadOnlyList<DiffLine>? _changedLines;

    public string CountsText => Diff.Removed == 0 ? $"+{Diff.Added}" : $"+{Diff.Added} −{Diff.Removed}";

    private static string WithoutLastBreak(string text) => text.EndsWith('\n') ? text[..^1].TrimEnd('\r') : text;

    public string KindClass => Change.IsNew ? "good" : "info";
}

/// <summary>An SDK version in the global.json list, with what is known about it: installed, fits the framework...</summary>
public sealed partial class SdkOptionViewModel(SdkSuggestion sdk) : ObservableObject
{
    public string Version => sdk.Version;

    [ObservableProperty]
    private string _note = string.Empty;

    /// <summary>Marks the SDK that goes with the framework (null when the repository has none, or it isn't .NET 5+).</summary>
    public void Mark(string? framework, string? best)
    {
        var notes = new List<string>();
        if (sdk.IsInGlobalJson)
        {
            notes.Add("in global.json");
        }

        notes.Add(sdk.IsInstalled ? "installed" : "not installed here");
        if (framework is not null && string.Equals(best, Version, StringComparison.OrdinalIgnoreCase))
        {
            notes.Add("fits " + framework);
        }

        Note = string.Join(" · ", notes);
    }

    /// <summary>What the editable list shows, and searches, when the SDK is picked.</summary>
    public override string ToString() => Version;
}

/// <summary>
/// Moves a repository to central package management: every PackageReference version goes to
/// Directory.Packages.props, and the properties every project repeats to Directory.Build.props.
/// Nothing is written until Apply; each file can be read first.
/// </summary>
public sealed partial class CentralPackagesViewModel(IToolHost host, IDotnetCli dotnet, PackageRestore? restore = null) : WorkspaceToolViewModel(host)
{
    private string? _root;

    /// <summary>Offered once the files are written.</summary>
    public RestoreViewModel Restore { get; } = new(host, restore ?? new PackageRestore(new DevToolsHub.DotnetEnv.Core.Services.DotnetCli()));

    private IReadOnlyList<string> _installedSdks = [];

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

    // ---------------------------------------------------------------- global.json

    /// <summary>Write (or change) the global.json at the repository's root.</summary>
    [ObservableProperty]
    private bool _writeGlobalJson;

    [ObservableProperty]
    private string _sdkVersion = string.Empty;

    [ObservableProperty]
    private string _rollForward = "latestFeature";

    [ObservableProperty]
    private bool _allowPrerelease;

    [ObservableProperty]
    private bool _useTestingPlatform;

    public IReadOnlyList<string> RollForwardValues { get; } = CentralPackages.RollForwardValues;

    /// <summary>SDK versions to offer: the installed ones, the one global.json has, and the first one of each framework with none installed.</summary>
    public ObservableCollection<SdkOptionViewModel> SdkSuggestions { get; } = [];

    public string GlobalJsonTitle => Selected?.Analysis.HasGlobalJson == true
        ? $"Change global.json (now SDK {CentralPackages.GlobalJsonSdk(Selected.Analysis.GlobalJsonText) ?? "not set"})"
        : "Create global.json";

    public string GlobalJsonHint { get; } = "Pins the .NET SDK the repository builds with, for everyone and for CI. "
                                    + "latestFeature takes newer patches and feature bands of that version, never a new major one.";

    partial void OnWriteGlobalJsonChanged(bool value) => RebuildChanges();

    partial void OnSdkVersionChanged(string value) => RebuildChanges();

    partial void OnRollForwardChanged(string value) => RebuildChanges();

    partial void OnAllowPrereleaseChanged(bool value) => RebuildChanges();

    partial void OnUseTestingPlatformChanged(bool value) => RebuildChanges();

    public bool HasSelection => Selected is not null;

    public bool HasRepositories => Repositories.Count > 0;

    public bool HasProperties => Properties.Count > 0;

    public bool HasWarnings => Warnings.Count > 0;

    public bool HasConflicts => Packages.Any(p => p.HasConflict);

    public string WarningsText => string.Join(Environment.NewLine, Warnings);

    public string PreviewText => SelectedChange?.Change.After ?? string.Empty;

    /// <summary>The preview shows the whole new file instead of what changes in it.</summary>
    [ObservableProperty]
    private bool _showWholeFile;

    public IReadOnlyList<DiffLine> PreviewLines => SelectedChange?.ChangedLines ?? [];

    partial void OnSelectedChanged(CentralRepoRowViewModel? value) => ShowPlan(value?.Analysis);

    partial void OnKeepOwnVersionsChanged(bool value) => RebuildChanges();

    partial void OnSelectedChangeChanged(FileChangeRowViewModel? value)
    {
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(PreviewLines));
    }

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the projects under {folder}...";
        var sdks = dotnet.RunAsync(Path.GetTempPath(), ["--list-sdks"], TimeSpan.FromSeconds(20), cancellationToken);
        var analyses = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken)
            .DefaultIfEmpty(folder)
            .Select(r => CentralPackages.Analyse(r, cancellationToken))
            .Where(a => a.Projects.Count > 0)
            .ToList()).ConfigureAwait(true);
        _installedSdks = CentralPackages.ParseSdkList(await sdks.ConfigureAwait(true) is { Success: true } list ? list.Output : null);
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
                Properties.Add(new CommonPropertyViewModel(property, OnPropertyChoiceChanged));
            }

            foreach (var warning in analysis.Warnings)
            {
                Warnings.Add(warning);
            }
        }

        _showing = true;
        ResetGlobalJson(analysis);
        _showing = false;
        OnPropertyChanged(nameof(HasProperties));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(WarningsText));
        RebuildChanges();
    }

    private bool _showing;

    /// <summary>The global.json box starts with the file's values, or with the SDK of the repository's framework.</summary>
    private void ResetGlobalJson(CentralPackagesAnalysis? analysis)
    {
        WriteGlobalJson = false;
        var current = CentralPackages.ReadGlobalJson(analysis?.GlobalJsonText);
        AllowPrerelease = current.AllowPrerelease;
        UseTestingPlatform = current.MicrosoftTestingPlatform;
        RollForward = current.RollForward;
        var existing = current.SdkVersion.Length > 0 ? current.SdkVersion : null;
        SdkSuggestions.Clear();
        foreach (var sdk in CentralPackages.SdkSuggestions(existing, _installedSdks))
        {
            SdkSuggestions.Add(new SdkOptionViewModel(sdk));
        }

        MarkSdks();
        SdkVersion = existing ?? FrameworkSdk() ?? SdkSuggestions.FirstOrDefault()?.Version ?? string.Empty;
        OnPropertyChanged(nameof(GlobalJsonTitle));
    }

    private string? Framework => Properties.FirstOrDefault(p => CentralPackages.IsFrameworkProperty(p.Name))?.Value;

    private string? FrameworkSdk() => CentralPackages.BestSdkFor(Framework, _installedSdks);

    private void MarkSdks()
    {
        var best = FrameworkSdk();
        foreach (var sdk in SdkSuggestions)
        {
            sdk.Mark(Framework, best);
        }
    }

    /// <summary>A new framework moves the SDK of a global.json still to be written along with it.</summary>
    private void OnPropertyChoiceChanged()
    {
        MarkSdks();
        if (!Selected?.Analysis.HasGlobalJson == true && FrameworkSdk() is { } sdk && !string.Equals(sdk, SdkVersion, StringComparison.Ordinal)
            && (string.IsNullOrWhiteSpace(SdkVersion) || SdkSuggestions.Any(s => s.Version == SdkVersion)))
        {
            _showing = true;
            SdkVersion = sdk;
            _showing = false;
        }

        RebuildChanges();
    }

    private void RebuildChanges()
    {
        if (_showing)
        {
            return;
        }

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
            var choices = Properties.Select(p => p.Choice).OfType<PropertyChoice>().ToList();
            var globalJson = WriteGlobalJson ? new GlobalJsonChoice(SdkVersion, RollForward, AllowPrerelease, UseTestingPlatform) : null;
            foreach (var change in CentralPackages.Plan(analysis, choices, KeepOwnVersions, globalJson))
            {
                Changes.Add(new FileChangeRowViewModel(change, analysis.Root));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException or System.Text.Json.JsonException)
        {
            PlanSummary = "Couldn't read the files: " + ex.Message;
            return;
        }

        var conflicts = Packages.Count(p => p.HasConflict);
        var projects = Changes.Count(c => !c.Change.IsNew && c.Name.EndsWith("proj", StringComparison.OrdinalIgnoreCase));
        var moved = Properties.Count(p => p.Choice is { Move: true });
        var newValues = Properties.Count(p => p.Choice is { Move: false });
        var parts = new List<string>();
        if (Packages.Any(p => !p.Package.AlreadyCentral))
        {
            parts.Add($"{SolutionRowViewModel.Plural(Packages.Count(p => !p.Package.AlreadyCentral), "package")} to Directory.Packages.props");
        }

        parts.Add($"{SolutionRowViewModel.Plural(projects, "project")} changed");
        if (Changes.Any(c => !c.Change.IsNew && !c.Name.EndsWith("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)
                             && HasCentralSwitch(c.Change.Before!) && !HasCentralSwitch(c.Change.After)))
        {
            parts.Add("ManagePackageVersionsCentrally only in Directory.Packages.props");
        }

        if (moved > 0)
        {
            parts.Add($"{SolutionRowViewModel.Plural(moved, "property", "properties")} to Directory.Build.props");
        }

        if (newValues > 0)
        {
            parts.Add($"{SolutionRowViewModel.Plural(newValues, "property", "properties")} with a new value");
        }

        if (WriteGlobalJson)
        {
            parts.Add("global.json");
        }

        if (conflicts > 0)
        {
            parts.Add($"{SolutionRowViewModel.Plural(conflicts, "package")} had different versions: the highest wins" + (KeepOwnVersions ? " (the others stay as VersionOverride)" : string.Empty));
        }

        PlanSummary = Changes.Count == 0 ? "Nothing to change: pick a property to move, a new value, or global.json." : string.Join(" · ", parts) + ".";
        if (Properties.FirstOrDefault(p => CentralPackages.IsFrameworkProperty(p.Name)) is { Choice: not null } framework
            && CentralPackages.FrameworkVersion(framework.Value) is { } target
            && framework.Property.Values.Any(v => CentralPackages.FrameworkVersion(v) is { } now && now < target))
        {
            PlanSummary += $" Packages tied to the framework (Microsoft.Extensions.*, EF Core, ASP.NET Core) keep their versions: update them to {target.Major}.x in NuGet packages.";
        }
        SelectedChange = Changes.FirstOrDefault(c => c.Change.Path == keep) ?? Changes.FirstOrDefault();
    }

    private static bool HasCentralSwitch(string text) => text.Contains("<ManagePackageVersionsCentrally>", StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (Selected is null || Changes.Count == 0 || IsBusy)
        {
            return;
        }

        if (!await Host.Dialogs.ConfirmAsync("Move to central package management?",
                $"Writes {Changes.Count} files in {Selected.Name}. Commit or stash your changes first, so git can show exactly what changed. Undo puts the files back while the tool is open.",
                "Write the files").ConfigureAwait(true))
        {
            return;
        }

        try
        {
            LastWrite = await CentralPackages.ApplyAsync(Changes.Select(c => c.Change)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Wrote {Changes.Count} files.");
            Restore.Offer(Selected.Analysis.Root, $"Wrote {Changes.Count} files in {Selected.Name}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't write the files: " + ex.Message);
        }

        await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    /// <summary>The files written last, to undo them.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanUndo), nameof(UndoText))]
    private FileBatch? _lastWrite;

    public bool CanUndo => LastWrite is not null;

    public string UndoText => LastWrite is null ? string.Empty : $"Undo ({LastWrite.Count} files)";

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (LastWrite is not { } batch || IsBusy)
        {
            return;
        }

        try
        {
            var edited = batch.Undo();
            if (edited.Count > 0)
            {
                Host.Notifier.ShowError($"Not undone: {string.Join(", ", edited)} changed since. Use git to go back.");
                return;
            }

            LastWrite = null;
            Restore.Close();
            Host.Notifier.ShowInfo($"Put {batch.Count} files back as they were.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't undo: " + ex.Message);
        }

        await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task CopyPreviewAsync() => CopyTextCommand.ExecuteAsync(PreviewText);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Restore.Dispose();
        }

        base.Dispose(disposing);
    }
}
