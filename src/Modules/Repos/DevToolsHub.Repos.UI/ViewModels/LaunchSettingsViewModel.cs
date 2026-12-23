using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A project of the workspace and its launchSettings.json.</summary>
public sealed partial class LaunchProjectRowViewModel(LaunchProject project, string root) : ObservableObject
{
    public LaunchProject Project { get; } = project;

    public string Name => Project.Name;

    public string RelativePath => FolderWalker.Relative(root, Project.ProjectPath);

    /// <summary>Where the project is; its file has the same name, already shown above.</summary>
    public string Folder => Path.GetDirectoryName(RelativePath) is { Length: > 0 } folder ? folder : RelativePath;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateClass))]
    private int _profileCount = -1;

    public string StateText => ProfileCount switch
    {
        < 0 => "No launchSettings",
        1 => "1 profile",
        _ => $"{ProfileCount} profiles",
    };

    public string StateClass => ProfileCount < 0 ? "info" : "good";
}

/// <summary>One environment variable of a profile.</summary>
public sealed partial class EnvironmentVariableViewModel(Action changed) : ObservableObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _value = string.Empty;

    partial void OnNameChanged(string value) => changed();

    partial void OnValueChanged(string value) => changed();
}

/// <summary>A profile being edited; every change marks the file as not saved.</summary>
public sealed partial class LaunchProfileViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly LaunchProfile _source;
    private readonly bool _hadLaunchBrowser;
    private readonly bool _hadRunMessages;

    public LaunchProfileViewModel(LaunchProfile source, Action changed)
    {
        _source = source;
        _changed = changed;
        _name = source.Name;
        _commandName = source.CommandName;
        _applicationUrl = source.ApplicationUrl ?? string.Empty;
        _launchBrowser = source.LaunchBrowser == true;
        _hadLaunchBrowser = source.LaunchBrowser is not null;
        _launchUrl = source.LaunchUrl ?? string.Empty;
        _commandLineArgs = source.CommandLineArgs ?? string.Empty;
        _workingDirectory = source.WorkingDirectory ?? string.Empty;
        _executablePath = source.ExecutablePath ?? string.Empty;
        _dotnetRunMessages = source.DotnetRunMessages == true;
        _hadRunMessages = source.DotnetRunMessages is not null;
        foreach (var (key, value) in source.EnvironmentVariables)
        {
            Variables.Add(new EnvironmentVariableViewModel(OnVariableChanged) { Name = key, Value = value });
        }

        Variables.CollectionChanged += (_, _) => OnVariableChanged();
    }

    public IReadOnlyList<string> CommandNames { get; } = LaunchSettings.CommandNames;

    public ObservableCollection<EnvironmentVariableViewModel> Variables { get; } = [];

    [ObservableProperty]
    private string _name;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsExecutable), nameof(UsesUrls))]
    private string _commandName;

    [ObservableProperty]
    private string _applicationUrl;

    [ObservableProperty]
    private bool _launchBrowser;

    [ObservableProperty]
    private string _launchUrl;

    [ObservableProperty]
    private string _commandLineArgs;

    [ObservableProperty]
    private string _workingDirectory;

    [ObservableProperty]
    private string _executablePath;

    [ObservableProperty]
    private bool _dotnetRunMessages;

    public bool IsExecutable => CommandName == "Executable";

    public bool UsesUrls => CommandName is "Project" or "Docker" or "SdkContainer" or "IISExpress" or "IIS";

    /// <summary>The ASPNETCORE_ENVIRONMENT (or DOTNET_ENVIRONMENT) the profile runs in.</summary>
    public string EnvironmentText
    {
        get
        {
            var env = Variables.FirstOrDefault(v => v.Name is "ASPNETCORE_ENVIRONMENT" or "DOTNET_ENVIRONMENT");
            return env is null ? "Production (no ASPNETCORE_ENVIRONMENT)" : env.Value;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(EnvironmentText) or nameof(IsExecutable) or nameof(UsesUrls)))
        {
            _changed();
        }
    }

    private void OnVariableChanged()
    {
        OnPropertyChanged(nameof(EnvironmentText));
        _changed();
    }

    /// <summary>Sets a variable, adding it when the profile hasn't got it.</summary>
    public void SetVariable(string name, string value)
    {
        var existing = Variables.FirstOrDefault(v => v.Name == name);
        if (existing is null)
        {
            Variables.Add(new EnvironmentVariableViewModel(OnVariableChanged) { Name = name, Value = value });
        }
        else
        {
            existing.Value = value;
        }
    }

    public void AddVariable() => Variables.Add(new EnvironmentVariableViewModel(OnVariableChanged));

    public IEnumerable<KeyValuePair<string, string>> VariablePairs => Variables.Select(v => new KeyValuePair<string, string>(v.Name, v.Value));

    public LaunchProfile ToProfile() => new()
    {
        Name = Name,
        CommandName = CommandName,
        ApplicationUrl = ApplicationUrl,
        LaunchBrowser = LaunchBrowser ? true : _hadLaunchBrowser ? false : null,
        LaunchUrl = LaunchUrl,
        CommandLineArgs = CommandLineArgs,
        WorkingDirectory = WorkingDirectory,
        ExecutablePath = ExecutablePath,
        DotnetRunMessages = DotnetRunMessages ? true : _hadRunMessages ? false : null,
        EnvironmentVariables = [.. VariablePairs],
        Source = _source.Source,
    };
}

/// <summary>The IIS Express part of the file.</summary>
public sealed partial class IisSettingsViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly IisSettings _source;

    public IisSettingsViewModel(IisSettings source, Action changed)
    {
        _source = source;
        _changed = changed;
        _windowsAuthentication = source.WindowsAuthentication == true;
        _anonymousAuthentication = source.AnonymousAuthentication == true;
        _applicationUrl = source.ApplicationUrl ?? string.Empty;
        _sslPort = source.SslPort?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }

    [ObservableProperty]
    private bool _windowsAuthentication;

    [ObservableProperty]
    private bool _anonymousAuthentication;

    [ObservableProperty]
    private string _applicationUrl;

    [ObservableProperty]
    private string _sslPort;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _changed();
    }

    public IisSettings ToSettings() => new()
    {
        WindowsAuthentication = WindowsAuthentication ? true : _source.WindowsAuthentication is null ? null : false,
        AnonymousAuthentication = AnonymousAuthentication ? true : _source.AnonymousAuthentication is null ? null : false,
        ApplicationUrl = ApplicationUrl,
        SslPort = int.TryParse(SslPort, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null,
    };
}

/// <summary>
/// Edits the Properties/launchSettings.json of each project of the workspace: profiles, URLs, the environment
/// (ASPNETCORE_ENVIRONMENT) and the other environment variables, and the IIS Express settings. Variables can be
/// pasted in any usual shape and copied as PowerShell, bash, cmd or .env lines.
/// </summary>
public sealed partial class LaunchSettingsViewModel(IToolHost host) : WorkspaceToolViewModel(host), IClosingGuard
{
    private LaunchSettingsFile? _file;
    private bool _loading;
    private bool _switching;

    public ObservableCollection<LaunchProjectRowViewModel> Projects { get; } = [];

    public ObservableCollection<LaunchProfileViewModel> Profiles { get; } = [];

    public IReadOnlyList<string> Environments { get; } = ["Development", "Staging", "Production"];


    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProject), nameof(HasNoFile))]
    private LaunchProjectRowViewModel? _selected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProfile))]
    private LaunchProfileViewModel? _selectedProfile;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasIis))]
    private IisSettingsViewModel? _iis;

    /// <summary>The file as it was when it was opened, before what is changed here, saved or not.</summary>
    [ObservableProperty]
    private string _openedText = string.Empty;

    /// <summary>The file as Save would write it; as it is on disk while nothing changed.</summary>
    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNoFile))]
    private bool _hasFile;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasProjects => Projects.Count > 0;

    public bool HasProject => Selected is not null;

    public bool HasNoFile => Selected is not null && !HasFile && Error is null;

    public bool HasProfile => SelectedProfile is not null;

    public bool HasIis => Iis is not null;

    public bool HasError => Error is not null;

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for projects under {folder}...";
        var found = await Task.Run(() => LaunchSettings.FindProjects(folder, cancellationToken)
            .Select(p => (Project: p, Count: CountProfiles(p))).ToList()).ConfigureAwait(true);
        var previous = Selected?.Project.ProjectPath;
        Projects.Clear();
        foreach (var (project, count) in found.OrderBy(f => f.Count < 0).ThenBy(f => f.Project.ProjectPath, StringComparer.OrdinalIgnoreCase))
        {
            Projects.Add(new LaunchProjectRowViewModel(project, folder) { ProfileCount = count });
        }

        OnPropertyChanged(nameof(HasProjects));
        Summarise(folder);
        if (!IsDirty)
        {
            Selected = Projects.FirstOrDefault(p => p.Project.ProjectPath == previous) ?? Projects.FirstOrDefault();
        }
    }

    private void Summarise(string folder)
    {
        var with = Projects.Count(p => p.ProfileCount >= 0);
        Summary = Projects.Count == 0 ? $"No projects under {folder}."
            : $"{SolutionRowViewModel.Plural(Projects.Count, "project")} · {with} with a launchSettings.json.";
    }

    private static int CountProfiles(LaunchProject project)
    {
        if (!project.Exists)
        {
            return -1;
        }

        try
        {
            return LaunchSettings.Parse(File.ReadAllText(project.LaunchSettingsPath)).Profiles.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return 0;
        }
    }

    partial void OnSelectedChanged(LaunchProjectRowViewModel? oldValue, LaunchProjectRowViewModel? newValue) => _ = SwitchAsync(oldValue, newValue);

    private async Task SwitchAsync(LaunchProjectRowViewModel? oldValue, LaunchProjectRowViewModel? newValue)
    {
        if (_switching)
        {
            return;
        }

        if (IsDirty && oldValue is not null && newValue != oldValue)
        {
            var choice = await Host.Dialogs.ChooseAsync("Unsaved launch settings",
                $"The launchSettings.json of {oldValue.Name} has changes that aren't saved.", ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true);
            if ((choice == 0 && !Save(oldValue)) || choice is not (0 or 1))
            {
                _switching = true;
                Selected = oldValue;
                _switching = false;
                return;
            }
        }

        Load(newValue);
    }

    private void Load(LaunchProjectRowViewModel? row)
    {
        _loading = true;
        try
        {
            Profiles.Clear();
            Iis = null;
            Error = null;
            _file = null;
            OpenedText = string.Empty;
            Text = string.Empty;
            HasFile = row?.Project.Exists == true;
            if (row is null || !HasFile)
            {
                return;
            }

            OpenedText = File.ReadAllText(row.Project.LaunchSettingsPath);
            Text = OpenedText;
            _file = LaunchSettings.Parse(OpenedText);
            Fill(_file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Error = "Couldn't read launchSettings.json: " + ex.Message;
            HasFile = false;
        }
        finally
        {
            _loading = false;
            IsDirty = false;
        }
    }

    private void Fill(LaunchSettingsFile file)
    {
        Profiles.Clear();
        foreach (var profile in file.Profiles)
        {
            Profiles.Add(new LaunchProfileViewModel(profile, MarkDirty));
        }

        Iis = file.Iis is null ? null : new IisSettingsViewModel(file.Iis, MarkDirty);
        SelectedProfile = Profiles.FirstOrDefault();
    }

    private void MarkDirty()
    {
        if (!_loading)
        {
            IsDirty = true;
            RefreshText();
        }
    }

    private void RefreshText()
    {
        try
        {
            Text = _file is null ? string.Empty : Build(_file);
        }
        catch (InvalidOperationException)
        {
            // Two profiles with one name, while one is being typed: Save says it.
        }
    }

    private string Build(LaunchSettingsFile file)
    {
        file.Profiles.Clear();
        file.Profiles.AddRange(Profiles.Select(p => p.ToProfile()));
        if (Iis is not null)
        {
            file.Iis = Iis.ToSettings();
        }

        return LaunchSettings.Write(file);
    }

    /// <summary>A new launchSettings.json like the one dotnet new makes (http and https for a web project).</summary>
    [RelayCommand]
    private void CreateFile()
    {
        if (Selected is not { } row || HasFile)
        {
            return;
        }

        _loading = true;
        _file = LaunchSettings.CreateDefault(row.Project.IsWeb, row.Name);
        Fill(_file);
        HasFile = true;
        _loading = false;
        MarkDirty();
    }

    [RelayCommand]
    private void AddProfile()
    {
        if (!HasFile)
        {
            return;
        }

        var web = Selected?.Project.IsWeb == true;
        var name = UniqueName(web ? "https" : Selected?.Name ?? "Profile");
        var profile = new LaunchProfile
        {
            Name = name,
            CommandName = "Project",
            EnvironmentVariables = { new(web ? "ASPNETCORE_ENVIRONMENT" : "DOTNET_ENVIRONMENT", "Development") },
        };
        var vm = new LaunchProfileViewModel(profile, MarkDirty);
        Profiles.Add(vm);
        SelectedProfile = vm;
        MarkDirty();
    }

    [RelayCommand]
    private void DuplicateProfile()
    {
        if (SelectedProfile is not { } current)
        {
            return;
        }

        var copy = current.ToProfile();
        copy.Name = UniqueName(current.Name + " copy");
        var vm = new LaunchProfileViewModel(new LaunchProfile
        {
            Name = copy.Name,
            CommandName = copy.CommandName,
            ApplicationUrl = copy.ApplicationUrl,
            LaunchBrowser = copy.LaunchBrowser,
            LaunchUrl = copy.LaunchUrl,
            CommandLineArgs = copy.CommandLineArgs,
            WorkingDirectory = copy.WorkingDirectory,
            ExecutablePath = copy.ExecutablePath,
            DotnetRunMessages = copy.DotnetRunMessages,
            EnvironmentVariables = copy.EnvironmentVariables,
            Source = (System.Text.Json.Nodes.JsonObject)copy.Source.DeepClone(),
        }, MarkDirty);
        Profiles.Insert(Profiles.IndexOf(current) + 1, vm);
        SelectedProfile = vm;
        MarkDirty();
    }

    [RelayCommand]
    private void DeleteProfile()
    {
        if (SelectedProfile is not { } current)
        {
            return;
        }

        var index = Profiles.IndexOf(current);
        Profiles.Remove(current);
        SelectedProfile = Profiles.Count == 0 ? null : Profiles[Math.Min(index, Profiles.Count - 1)];
        MarkDirty();
    }

    private string UniqueName(string wanted)
    {
        var name = wanted;
        for (var i = 2; Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++)
        {
            name = string.Create(CultureInfo.InvariantCulture, $"{wanted} {i}");
        }

        return name;
    }

    [RelayCommand]
    private void SetEnvironment(string? environment)
    {
        if (SelectedProfile is not { } profile || string.IsNullOrEmpty(environment))
        {
            return;
        }

        var key = profile.Variables.Any(v => v.Name == "DOTNET_ENVIRONMENT") && !profile.Variables.Any(v => v.Name == "ASPNETCORE_ENVIRONMENT")
            ? "DOTNET_ENVIRONMENT"
            : Selected?.Project.IsWeb == false && !profile.Variables.Any(v => v.Name == "ASPNETCORE_ENVIRONMENT") ? "DOTNET_ENVIRONMENT" : "ASPNETCORE_ENVIRONMENT";
        profile.SetVariable(key, environment);
    }

    [RelayCommand]
    private void AddVariable() => SelectedProfile?.AddVariable();

    [RelayCommand]
    private void RemoveVariable(EnvironmentVariableViewModel? variable)
    {
        if (variable is not null)
        {
            SelectedProfile?.Variables.Remove(variable);
        }
    }

    /// <summary>Variables from the clipboard (.env lines, export, $env:, set, or JSON) go into the profile; same names are replaced.</summary>
    [RelayCommand]
    private async Task PasteVariablesAsync()
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        var text = await Host.Clipboard.GetTextAsync().ConfigureAwait(true);
        var variables = string.IsNullOrWhiteSpace(text) ? [] : LaunchSettings.ParseVariables(text);
        if (variables.Count == 0)
        {
            Host.Notifier.ShowError("No variables on the clipboard: copy KEY=VALUE lines, export / $env: / set lines, or a JSON object.");
            return;
        }

        foreach (var (key, value) in variables)
        {
            profile.SetVariable(key, value);
        }

        Host.Notifier.ShowInfo(variables.Count == 1 ? $"Pasted {variables[0].Key}." : $"Pasted {variables.Count} variables.");
    }

    [RelayCommand]
    private async Task CopyVariablesAsync(string? shell)
    {
        if (SelectedProfile is not { } profile || profile.Variables.Count == 0)
        {
            return;
        }

        var kind = shell switch
        {
            "bash" => ShellKind.Bash,
            "cmd" => ShellKind.Cmd,
            ".env" => ShellKind.DotEnv,
            "JSON" => ShellKind.Json,
            _ => ShellKind.PowerShell,
        };
        await Host.Clipboard.SetTextAsync(LaunchSettings.FormatVariables(profile.VariablePairs, kind)).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied the variables of {profile.Name} for {shell ?? "PowerShell"}.");
    }

    [RelayCommand]
    private void Save()
    {
        if (Selected is { } row)
        {
            Save(row);
        }
    }

    private bool Save(LaunchProjectRowViewModel row)
    {
        if (_file is null)
        {
            return false;
        }

        try
        {
            var text = Build(_file);
            Directory.CreateDirectory(Path.GetDirectoryName(row.Project.LaunchSettingsPath)!);
            File.WriteAllText(row.Project.LaunchSettingsPath, text);
            row.ProfileCount = _file.Profiles.Count;
            Summarise(Folder ?? string.Empty);
            IsDirty = false;
            Host.Notifier.ShowInfo($"Saved {FolderWalker.Relative(Folder ?? string.Empty, row.Project.LaunchSettingsPath)}.");
            return true;
        }
        catch (InvalidOperationException ex)
        {
            Host.Notifier.ShowError(ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save launchSettings.json: " + ex.Message);
            return false;
        }
    }

    [RelayCommand]
    private void Reload() => Load(Selected);

    public async Task<bool> CanCloseAsync()
    {
        if (!IsDirty || Selected is null)
        {
            return true;
        }

        var choice = await Host.Dialogs.ChooseAsync("Unsaved launch settings",
            $"The launchSettings.json of {Selected.Name} has changes that aren't saved.", ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true);
        return choice switch
        {
            0 => Save(Selected),
            1 => true,
            _ => false,
        };
    }
}
