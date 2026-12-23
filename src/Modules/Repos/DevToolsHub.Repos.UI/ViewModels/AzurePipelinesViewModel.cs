using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A pipeline file of the workspace, or the one a repository doesn't have yet.</summary>
public sealed partial class PipelineRowViewModel(PipelineRepository repository, string relativePath, bool exists, string workspace) : ObservableObject
{
    public PipelineRepository Repository { get; } = repository;

    public string FilePath { get; } = Path.Combine(repository.Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public string RelativePath { get; } = relativePath;

    public string Name { get; } = FolderWalker.Relative(workspace, repository.Root);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateClass))]
    private bool _exists = exists;

    public string StateText => Exists ? RelativePath : "No pipeline";

    public string StateClass => Exists ? "good" : "info";
}

public sealed record DeployTargetOption(DeployTarget Target, string Text)
{
    public override string ToString() => Text;
}

/// <summary>An environment in the options: one deployment stage.</summary>
public sealed partial class PipelineEnvironmentViewModel : ObservableObject
{
    private readonly Action _changed;

    public PipelineEnvironmentViewModel(PipelineEnvironment environment, Action changed)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _name = environment.Name;
        _variableGroup = environment.VariableGroup;
        _branch = environment.Branch;
        _targetName = environment.TargetName;
        _folder = environment.Folder;
        _serviceConnection = environment.ServiceConnection;
        _fillAppSettings = environment.FillAppSettings;
        _target = Targets.First(t => t.Target == environment.Target);
        _changed = changed;
    }

    public static IReadOnlyList<DeployTargetOption> Targets { get; } =
    [
        new(DeployTarget.IisWebsite, "IIS website"),
        new(DeployTarget.WindowsService, "Windows service"),
        new(DeployTarget.AzureAppService, "Azure App Service (Windows)"),
        new(DeployTarget.AzureAppServiceLinux, "Azure App Service (Linux)"),
        new(DeployTarget.Placeholder, "I'll write the steps"),
    ];

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _variableGroup;

    [ObservableProperty]
    private string _branch;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasTargetName), nameof(IsService), nameof(IsAzure), nameof(TargetNameHint))]
    private DeployTargetOption _target;

    [ObservableProperty]
    private string _targetName;

    [ObservableProperty]
    private string _folder;

    [ObservableProperty]
    private string _serviceConnection;

    [ObservableProperty]
    private bool _fillAppSettings;

    public bool HasTargetName => Target.Target != DeployTarget.Placeholder;

    public bool IsService => Target.Target == DeployTarget.WindowsService;

    public bool IsAzure => Target.Target is DeployTarget.AzureAppService or DeployTarget.AzureAppServiceLinux;

    public string TargetNameHint => Target.Target switch
    {
        DeployTarget.IisWebsite => "Website name in IIS",
        DeployTarget.WindowsService => "Service name",
        _ => "App Service name",
    };

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _changed();
    }

    public PipelineEnvironment ToEnvironment() => new((Name ?? string.Empty).Trim())
    {
        VariableGroup = (VariableGroup ?? string.Empty).Trim(),
        Branch = (Branch ?? string.Empty).Trim(),
        Target = Target.Target,
        TargetName = (TargetName ?? string.Empty).Trim(),
        Folder = (Folder ?? string.Empty).Trim(),
        ServiceConnection = (ServiceConnection ?? string.Empty).Trim(),
        FillAppSettings = FillAppSettings,
    };
}

/// <summary>
/// Creates an azure-pipelines.yml from what the repository has and a few options, and reads the ones already there:
/// when they run, what they use and what is old in them. The text can always be edited by hand.
/// </summary>
public sealed partial class AzurePipelinesViewModel(IToolHost host) : FileWritingToolViewModel(host), IClosingGuard
{
    private const string OwnPool = "My own agent pool";

    private bool _loading;
    private bool _switching;
    private string? _onDisk;

    /// <summary>The file as it is on disk, empty for a new one: what the text is compared with.</summary>
    public string OnDiskText => _onDisk ?? string.Empty;

    public ObservableCollection<PipelineRowViewModel> Files { get; } = [];

    public ObservableCollection<PipelineEnvironmentViewModel> Environments { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection), nameof(Title))]
    private PipelineRowViewModel? _selected;

    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>The text comes from the options; false once it is a file of its own, or was edited by hand.</summary>
    [ObservableProperty]
    private bool _isFromOptions;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private bool _showChanges;

    // ------------------------------------------------------------------ options

    [ObservableProperty]
    private string? _buildTarget;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsOwnPool))]
    private string _agent = AzurePipelines.HostedImages[0];

    [ObservableProperty]
    private string _poolName = string.Empty;

    [ObservableProperty]
    private string _branches = "main";

    [ObservableProperty]
    private bool _ignoreDocs;

    [ObservableProperty]
    private bool _pullRequests;

    [ObservableProperty]
    private bool _sdkFromGlobalJson;

    [ObservableProperty]
    private string _sdkVersion = "11.x";

    [ObservableProperty]
    private bool _signInToFeeds;

    [ObservableProperty]
    private bool _cachePackages;

    [ObservableProperty]
    private bool _runTests;

    [ObservableProperty]
    private bool _collectCoverage;

    [ObservableProperty]
    private string? _publishProject;

    [ObservableProperty]
    private string _variableGroups = string.Empty;

    private const string PublishNothing = "Nothing";

    public ObservableCollection<string> BuildTargets { get; } = [];

    public ObservableCollection<string> PublishProjects { get; } = [];

    public IReadOnlyList<string> Agents { get; } = [.. AzurePipelines.HostedImages, OwnPool];

    public bool IsOwnPool => Agent == OwnPool;

    public bool HasGlobalJsonSdk => Repository?.GlobalJsonSdk is not null;

    public bool HasTests => Repository?.HasTests == true;

    public bool CanCollectCoverage => Repository is { Coverage: not CoverageKind.None };

    public bool CanCache => Repository?.HasLockFile == true;

    private PipelineRepository? Repository => Selected?.Repository;

    // ------------------------------------------------------------------ results

    public bool HasFiles => Files.Count > 0;

    public bool HasSelection => Selected is not null;

    public string Title => Selected?.RelativePath ?? string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _facts = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarnings), nameof(WarningsText))]
    private IReadOnlyList<string> _warnings = [];

    public bool HasWarnings => Warnings.Count > 0;

    public string WarningsText => string.Join(Environment.NewLine, Warnings);

    [ObservableProperty]
    private IReadOnlyList<DiffLine> _changedLines = [];

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e?.PropertyName is nameof(BuildTarget) or nameof(Agent) or nameof(PoolName) or nameof(Branches) or nameof(IgnoreDocs) or nameof(PullRequests)
            or nameof(SdkFromGlobalJson) or nameof(SdkVersion) or nameof(SignInToFeeds) or nameof(CachePackages) or nameof(RunTests) or nameof(CollectCoverage)
            or nameof(PublishProject) or nameof(VariableGroups))
        {
            OptionsChanged();
        }
    }

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for pipelines and projects under {folder}...";
        var found = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken)
            .DefaultIfEmpty(folder)
            .Select(r => AzurePipelines.Analyse(r, cancellationToken))
            .Where(r => r.BuildTargets.Count > 0 || r.PipelineFiles.Count > 0)
            .ToList(), cancellationToken).ConfigureAwait(true);
        if (IsDirty)
        {
            // The open file isn't saved: its list stays until it is.
            Summary = "Save or reload the open file, then scan again.";
            return;
        }

        var previous = Selected?.FilePath;
        _switching = true;
        Files.Clear();
        foreach (var repository in found)
        {
            foreach (var file in repository.PipelineFiles.DefaultIfEmpty(AzurePipelines.FileName))
            {
                Files.Add(new PipelineRowViewModel(repository, file, repository.PipelineFiles.Count > 0, folder));
            }
        }

        _switching = false;
        OnPropertyChanged(nameof(HasFiles));
        Summarise(folder);
        Selected = null;
        Selected = Files.FirstOrDefault(f => f.FilePath == previous) ?? Files.FirstOrDefault();
    }

    private void Summarise(string folder)
    {
        Summary = Files.Count == 0 ? $"No .NET projects or pipelines under {folder}."
            : $"{SolutionRowViewModel.Plural(Files.DistinctBy(f => f.Repository).Count(), "repository", "repositories")} · {Files.Where(f => f.Exists).DistinctBy(f => f.Repository).Count()} with a pipeline.";
    }

    partial void OnSelectedChanged(PipelineRowViewModel? oldValue, PipelineRowViewModel? newValue)
    {
        if (!_switching)
        {
            _ = SwitchAsync(oldValue, newValue);
        }
    }

    private async Task SwitchAsync(PipelineRowViewModel? oldValue, PipelineRowViewModel? newValue)
    {
        if (oldValue is not null && !await LeaveAsync(oldValue).ConfigureAwait(true))
        {
            _switching = true;
            Selected = oldValue;
            _switching = false;
            return;
        }

        Load();
    }

    /// <summary>False keeps the open file: the user pressed Cancel, or it couldn't be saved.</summary>
    private async Task<bool> LeaveAsync(PipelineRowViewModel row)
    {
        if (!IsDirty)
        {
            return true;
        }

        return await Host.Dialogs.ChooseAsync("Unsaved pipeline", $"{row.RelativePath} of {row.Name} has changes that aren't saved.",
            ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true) switch
        {
            0 => await SaveAsync(row).ConfigureAwait(true),
            1 => true,
            _ => false,
        };
    }

    public Task<bool> CanCloseAsync() => Selected is { } row ? LeaveAsync(row) : Task.FromResult(true);

    [RelayCommand]
    private void Load()
    {
        _loading = true;
        try
        {
            _onDisk = Selected is { Exists: true } row ? File.ReadAllText(row.FilePath) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _onDisk = null;
            Host.Notifier.ShowError("Couldn't read the pipeline: " + ex.Message);
        }

        ResetOptions();
        IsFromOptions = Selected is { Exists: false };
        ShowChanges = false;
        OnPropertyChanged(nameof(OnDiskText));
        Text = _onDisk ?? (IsFromOptions ? AzurePipelines.Write(Options()) : string.Empty);
        _loading = false;
        IsDirty = false;
        Refresh();
    }

    private void ResetOptions()
    {
        BuildTargets.Clear();
        PublishProjects.Clear();
        Environments.Clear();
        PublishProjects.Add(PublishNothing);
        foreach (var target in Repository?.BuildTargets ?? [])
        {
            BuildTargets.Add(target);
        }

        foreach (var project in Repository?.Publishable ?? [])
        {
            PublishProjects.Add(project.RelativePath);
        }

        BuildTarget = BuildTargets.FirstOrDefault();
        PublishProject = PublishProjects.Skip(1).FirstOrDefault() ?? PublishNothing;
        Agent = Repository?.NeedsWindows == true ? "windows-latest" : AzurePipelines.HostedImages[0];
        PoolName = string.Empty;
        Branches = "main";
        IgnoreDocs = false;
        PullRequests = true;
        SdkFromGlobalJson = HasGlobalJsonSdk;
        SdkVersion = Repository?.SdkVersion ?? "11.x";
        SignInToFeeds = Repository?.HasPrivateFeed == true;
        CachePackages = false;
        RunTests = HasTests;
        CollectCoverage = CanCollectCoverage;
        VariableGroups = string.Empty;
        OnPropertyChanged(nameof(HasGlobalJsonSdk));
        OnPropertyChanged(nameof(HasTests));
        OnPropertyChanged(nameof(CanCollectCoverage));
        OnPropertyChanged(nameof(CanCache));
    }

    internal PipelineOptions Options() => new()
    {
        BuildTarget = BuildTarget ?? string.Empty,
        Agent = IsOwnPool ? PoolName.Trim() : Agent,
        AgentIsPool = IsOwnPool,
        Branches = Words(Branches),
        IgnoreDocs = IgnoreDocs,
        PullRequests = PullRequests,
        SdkFromGlobalJson = SdkFromGlobalJson && HasGlobalJsonSdk,
        SdkVersion = SdkVersion.Trim(),
        SignInToFeeds = SignInToFeeds,
        CachePackages = CachePackages && CanCache,
        Test = RunTests,
        Coverage = CollectCoverage ? Repository?.Coverage ?? CoverageKind.None : CoverageKind.None,
        PublishProject = PublishProject is null or PublishNothing ? string.Empty : PublishProject,
        AppSettingsFiles = Repository?.Publishable.FirstOrDefault(p => p.RelativePath == PublishProject)?.AppSettingsFiles ?? [],
        VariableGroups = Words(VariableGroups),
        Environments = [.. Environments.Select(e => e.ToEnvironment())],
    };

    private static string[] Words(string text) => (text ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void OptionsChanged()
    {
        if (_loading || !IsFromOptions)
        {
            return;
        }

        _loading = true;
        Text = AzurePipelines.Write(Options());
        _loading = false;
        IsDirty = true;
        Refresh();
    }

    partial void OnTextChanged(string value)
    {
        if (!_loading)
        {
            IsFromOptions = false;
            IsDirty = value != _onDisk;
            Refresh();
        }
    }

    partial void OnShowChangesChanged(bool value) => RefreshChanges();

    private void Refresh()
    {
        var reading = AzurePipelineReader.Read(Text);
        Facts = reading.Facts;
        Warnings =
        [
            .. reading.Error is null ? Array.Empty<string>() : ["Couldn't read it: " + reading.Error],
            .. IsFromOptions ? AzurePipelines.Missing(Options()) : [],
            .. reading.Warnings,
            .. Repository?.Warnings ?? [],
        ];
        RefreshChanges();
    }

    private void RefreshChanges() => ChangedLines = ShowChanges ? TextDiff.OnlyChanges(TextDiff.Compare(_onDisk ?? string.Empty, Text).Lines, context: 3) : [];

    /// <summary>Back to a text written from the options, over a file or over edits made by hand. Nothing is saved.</summary>
    [RelayCommand]
    private async Task UseOptionsAsync()
    {
        if (Selected is null || (IsDirty && !await Host.Dialogs.ConfirmAsync("Write it from the options?",
                "The text in the editor is replaced, with what you changed by hand. The file stays as it is until you save.", "Replace the text").ConfigureAwait(true)))
        {
            return;
        }

        IsFromOptions = true;
        OptionsChanged();
        ShowChanges = _onDisk is not null;
    }

    [RelayCommand]
    private void AddEnvironment()
    {
        var name = Environments.Count switch { 0 => "Staging", 1 => "Production", _ => $"Environment{Environments.Count + 1}" };
        var last = Environments.LastOrDefault()?.ToEnvironment();
        Environments.Add(new PipelineEnvironmentViewModel(last is null
            ? new PipelineEnvironment(name) { Target = DeployTarget.IisWebsite, FillAppSettings = true, Branch = Words(Branches).FirstOrDefault() ?? string.Empty }
            : last with { Name = name, VariableGroup = string.Empty }, OptionsChanged));
        OptionsChanged();
    }

    [RelayCommand]
    private void RemoveEnvironment(PipelineEnvironmentViewModel? environment)
    {
        if (environment is not null && Environments.Remove(environment))
        {
            OptionsChanged();
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Selected is { } row)
        {
            await SaveAsync(row).ConfigureAwait(true);
        }
    }

    private async Task<bool> SaveAsync(PipelineRowViewModel row)
    {
        // The editor may hand back other line endings than the file has.
        var text = _onDisk?.Contains("\r\n", StringComparison.Ordinal) == true ? Text.ReplaceLineEndings("\r\n") : Text.ReplaceLineEndings("\n");
        if (!await WriteAsync([new FileChange(row.FilePath, _onDisk, text)], $"Saved {row.RelativePath} in {row.Name}.").ConfigureAwait(true))
        {
            return false;
        }

        _onDisk = text;
        OnPropertyChanged(nameof(OnDiskText));
        row.Exists = true;
        Summarise(Folder ?? string.Empty);
        IsDirty = false;
        RefreshChanges();
        return true;
    }

    protected override Task AfterUndoAsync()
    {
        if (Selected is { } row)
        {
            row.Exists = File.Exists(row.FilePath);
            Summarise(Folder ?? string.Empty);
        }

        Load();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task CopyAsync() => CopyTextCommand.ExecuteAsync(Text);
}
