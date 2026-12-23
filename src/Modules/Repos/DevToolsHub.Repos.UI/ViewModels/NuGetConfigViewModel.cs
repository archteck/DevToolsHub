using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Xml;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A repository and its nuget.config, if it has one.</summary>
public sealed partial class NuGetConfigRowViewModel(string root, string workspace, IReadOnlyList<string> packages) : ObservableObject
{
    public string Root { get; } = root;

    public string Name { get; } = FolderWalker.Relative(workspace, root);

    public IReadOnlyList<string> Packages { get; } = packages;

    public string? FilePath => NuGetConfigFile.PathIn(Root);

    [ObservableProperty]
    private string _stateText = string.Empty;

    [ObservableProperty]
    private string _stateClass = "info";

    /// <summary>Reads the file again and says how it is.</summary>
    public void Refresh()
    {
        if (FilePath is not { } path)
        {
            (StateText, StateClass) = ("No nuget.config", "info");
            return;
        }

        try
        {
            var file = NuGetConfigFile.Parse(File.ReadAllText(path));
            var problems = NuGetConfigFile.Check(file.Sources, file.ClearsSources, Packages, file.UnknownMappings).Count(f => f.IsProblem);
            (StateText, StateClass) = problems == 0 ? (SolutionRowViewModel.Plural(file.Sources.Count, "source"), "good") : (SolutionRowViewModel.Plural(problems, "problem"), "warn");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            (StateText, StateClass) = ("Can't be read", "bad");
        }
    }
}

/// <summary>A package source being edited.</summary>
public sealed partial class NuGetSourceViewModel : ObservableObject
{
    private readonly NuGetSource _source;
    private readonly Action _changed;

    public NuGetSourceViewModel(NuGetSource source, Action changed)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _name = source.Name;
        _url = source.Url;
        _isEnabled = !source.IsDisabled;
        _allowInsecure = source.AllowInsecure;
        _waitHours = source.MinPublishAgeHours;
        _patterns = string.Join(Environment.NewLine, source.Patterns);
        _changed = changed;
    }

    [ObservableProperty]
    private string _name;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsHttp))]
    private string _url;

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _allowInsecure;

    [ObservableProperty]
    private decimal? _waitHours;

    /// <summary>One pattern per line.</summary>
    [ObservableProperty]
    private string _patterns;

    public bool IsHttp => ToSource().IsHttp || AllowInsecure;

    public bool HasLogin => _source.Credentials != SourceCredentials.None;

    public string LoginText => _source.Credentials switch
    {
        SourceCredentials.Encrypted => "Signs in with a password encrypted for one Windows user.",
        SourceCredentials.FromEnvironment => "Signs in with a password from an environment variable.",
        SourceCredentials.ClearText => "Signs in with a password written in the file.",
        _ => string.Empty,
    };

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _changed();
    }

    public void AddPattern(string pattern) => Patterns = string.IsNullOrWhiteSpace(Patterns) ? pattern : Patterns.TrimEnd() + Environment.NewLine + pattern;

    public NuGetSource ToSource() => _source with
    {
        Name = (Name ?? string.Empty).Trim(),
        Url = (Url ?? string.Empty).Trim(),
        IsDisabled = !IsEnabled,
        AllowInsecure = AllowInsecure,
        MinPublishAgeHours = (int)Math.Clamp(WaitHours ?? 0, 0, NuGetConfigFile.MaxAgeHours),
        Patterns = (Patterns ?? string.Empty).Split(['\n', '\r', ',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    };
}

/// <summary>A package of the repository and the source it comes from.</summary>
public sealed class PackageOriginViewModel(PackageOrigin origin)
{
    public string Id => origin.Id;

    public string SourceText => origin.Sources.Count == 0 ? "No source" : string.Join(" or ", origin.Sources);

    public string RuleText => origin.Pattern is null ? string.Empty : $"by {origin.Pattern}";

    /// <summary>One source is what you want; several is a risk, none fails.</summary>
    public string StateClass => origin.Sources.Count switch { 0 => "bad", 1 => "good", _ => "warn" };
}

/// <summary>
/// Edits the nuget.config of each repository: its sources, which packages may come from each one, and how long a new
/// version waits; and shows where every package of the repository comes from, before anything is saved.
/// </summary>
public sealed partial class NuGetConfigViewModel(IToolHost host, PackageRestore? restore = null) : FileWritingToolViewModel(host), IClosingGuard
{
    private const string MicrosoftDocs = "https://learn.microsoft.com/nuget/reference/nuget-config-file";

    private NuGetConfigFile? _file;
    private string? _onDisk;
    private bool _loading;
    private bool _switching;

    /// <summary>Offered once the file is written.</summary>
    public RestoreViewModel Restore { get; } = new(host, restore ?? new PackageRestore(new DevToolsHub.DotnetEnv.Core.Services.DotnetCli()));

    public ObservableCollection<NuGetConfigRowViewModel> Repositories { get; } = [];

    public ObservableCollection<NuGetSourceViewModel> Sources { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private NuGetConfigRowViewModel? _selected;

    /// <summary>Start from an empty list: the sources of each computer aren't added.</summary>
    [ObservableProperty]
    private bool _onlyTheseSources;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private IReadOnlyList<NuGetFinding> _findings = [];

    [ObservableProperty]
    private IReadOnlyList<PackageOriginViewModel> _origins = [];

    [ObservableProperty]
    private string _after = string.Empty;

    /// <summary>The file as it is on the disk.</summary>
    public string Before => _onDisk ?? string.Empty;

    public bool HasRepositories => Repositories.Count > 0;

    public bool HasSelection => Selected is not null;

    public bool HasError => Error is not null;

    public bool HasNoFile => _onDisk is null && Error is null && Selected is not null;

    public string PackagesTitle => $"WHERE EACH PACKAGE COMES FROM · {Origins.Count}";

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for repositories under {folder}...";
        var found = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken)
            .DefaultIfEmpty(folder)
            .Select(r => new NuGetConfigRowViewModel(r, folder, NuGetConfigFile.PackagesOf(r, cancellationToken)))
            .Where(r => r.Packages.Count > 0 || r.FilePath is not null)
            .ToList(), cancellationToken).ConfigureAwait(true);
        if (IsDirty)
        {
            Summary = "Save or reload the open file, then scan again.";
            return;
        }

        var previous = Selected?.Root;
        _switching = true;
        Repositories.Clear();
        foreach (var row in found)
        {
            row.Refresh();
            Repositories.Add(row);
        }

        _switching = false;
        OnPropertyChanged(nameof(HasRepositories));
        Summarise(folder);
        Selected = null;
        Selected = Repositories.FirstOrDefault(r => r.Root == previous) ?? Repositories.FirstOrDefault(r => r.StateClass is "warn" or "bad") ?? Repositories.FirstOrDefault();
    }

    private void Summarise(string folder)
    {
        var problems = Repositories.Count(r => r.StateClass is "warn" or "bad");
        Summary = Repositories.Count == 0 ? $"No NuGet packages under {folder}."
            : $"{SolutionRowViewModel.Plural(Repositories.Count, "repository", "repositories")} · {Repositories.Count(r => r.FilePath is not null)} with a nuget.config · {problems} to look at.";
    }

    partial void OnSelectedChanged(NuGetConfigRowViewModel? oldValue, NuGetConfigRowViewModel? newValue)
    {
        if (!_switching)
        {
            _ = SwitchAsync(oldValue);
        }
    }

    private async Task SwitchAsync(NuGetConfigRowViewModel? oldValue)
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

    private async Task<bool> LeaveAsync(NuGetConfigRowViewModel row)
    {
        if (!IsDirty)
        {
            return true;
        }

        return await Host.Dialogs.ChooseAsync("Unsaved nuget.config", $"The nuget.config of {row.Name} has changes that aren't saved.",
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
        Sources.Clear();
        Error = null;
        _file = null;
        _onDisk = null;
        try
        {
            if (Selected?.FilePath is { } path)
            {
                _onDisk = File.ReadAllText(path);
                Fill(NuGetConfigFile.Parse(_onDisk));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            Error = "Couldn't read nuget.config: " + ex.Message;
        }

        _loading = false;
        IsDirty = false;
        OnPropertyChanged(nameof(HasNoFile));
        Refresh();
    }

    private void Fill(NuGetConfigFile file)
    {
        _file = file;
        OnlyTheseSources = file.ClearsSources;
        foreach (var source in file.Sources)
        {
            Sources.Add(new NuGetSourceViewModel(source, Edited));
        }
    }

    private void Edited()
    {
        if (!_loading)
        {
            IsDirty = true;
            Refresh();
        }
    }

    partial void OnOnlyTheseSourcesChanged(bool value) => Edited();

    private void Refresh()
    {
        if (_file is null || Selected is null)
        {
            Findings = [];
            Origins = [];
            After = string.Empty;
        }
        else
        {
            var sources = Sources.Select(s => s.ToSource()).ToList();
            Findings = NuGetConfigFile.Check(sources, OnlyTheseSources, Selected.Packages, _file.UnknownMappings);
            Origins = [.. Selected.Packages.Select(p => new PackageOriginViewModel(NuGetConfigFile.OriginOf(p, sources))).OrderBy(p => p.StateClass == "good")];
            After = _file.With(sources, OnlyTheseSources);
        }

        OnPropertyChanged(nameof(PackagesTitle));
        OnPropertyChanged(nameof(Before));
    }

    /// <summary>A nuget.config with nuget.org alone, to add to.</summary>
    [RelayCommand]
    private void CreateFile()
    {
        if (!HasNoFile)
        {
            return;
        }

        _loading = true;
        Fill(NuGetConfigFile.Parse(NuGetConfigFile.NewFile));
        _loading = false;
        Edited();
    }

    [RelayCommand]
    private void AddSource()
    {
        if (_file is not null)
        {
            Sources.Add(new NuGetSourceViewModel(new NuGetSource(Sources.Count == 0 ? "nuget.org" : "my-feed", Sources.Count == 0 ? NuGetConfigFile.NuGetOrg : string.Empty), Edited));
            Edited();
        }
    }

    [RelayCommand]
    private void RemoveSource(NuGetSourceViewModel? source)
    {
        if (source is not null && Sources.Remove(source))
        {
            Edited();
        }
    }

    /// <summary>The safe settings in one go: only these sources, * on nuget.org, and three days of waiting.</summary>
    [RelayCommand]
    private void MakeSafer()
    {
        if (_file is null)
        {
            return;
        }

        _loading = true;
        OnlyTheseSources = true;
        foreach (var source in Sources.Where(s => s.ToSource().IsNuGetOrg))
        {
            source.WaitHours = Math.Max(source.WaitHours ?? 0, 72);
            if (!source.ToSource().Patterns.Contains("*"))
            {
                source.AddPattern("*");
            }
        }

        _loading = false;
        Edited();
        if (Sources.FirstOrDefault(s => s.IsEnabled && s.ToSource().Patterns.Count == 0) is { } unmapped)
        {
            Host.Notifier.ShowInfo($"Now say which packages come from {unmapped.Name}, such as MyCompany.*");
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

    private async Task<bool> SaveAsync(NuGetConfigRowViewModel row)
    {
        if (_file is null)
        {
            return false;
        }

        if (Sources.Any(s => string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Url)))
        {
            Host.Notifier.ShowError("Every source needs a name and an address.");
            return false;
        }

        var path = row.FilePath ?? Path.Combine(row.Root, "nuget.config");
        if (!await WriteAsync([new FileChange(path, _onDisk, After)], $"Saved the nuget.config of {row.Name}.").ConfigureAwait(true))
        {
            return false;
        }

        Restore.Offer(row.Root, $"Saved the nuget.config of {row.Name}.");
        IsDirty = false;
        row.Refresh();
        Summarise(Folder ?? string.Empty);
        if (row == Selected)
        {
            Load();
        }

        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Restore.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override Task AfterUndoAsync()
    {
        if (LastWrite is null)
        {
            Restore.Close();
        }

        Selected?.Refresh();
        Load();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task OpenDocsAsync() => OpenPathCommand.ExecuteAsync(MicrosoftDocs);
}
