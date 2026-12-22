using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>An access in the summary, with how many endpoints have it. A click filters on it.</summary>
public sealed partial class AccessChipViewModel(EndpointAccess access) : ObservableObject
{
    public EndpointAccess Access { get; } = access;

    public string StateClass { get; } = StateName(access);

    public string Tip { get; } = Explain(access);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Text), nameof(IsVisible))]
    private int _count;

    [ObservableProperty]
    private bool _isSelected;

    public string Text => $"{EndpointMap.AccessText(Access)}  {Count}";

    public bool IsVisible => Count > 0 || Access is EndpointAccess.NotDefined or EndpointAccess.Unknown;

    internal static string StateName(EndpointAccess access) => access switch
    {
        EndpointAccess.NotDefined => "bad",
        EndpointAccess.Unknown or EndpointAccess.BrowserOnly => "warn",
        EndpointAccess.Anonymous => "info",
        _ => "good",
    };

    internal static string Explain(EndpointAccess access) => access switch
    {
        EndpointAccess.NotDefined => "Nothing in the code asks for a login, and nothing says it is open on purpose.",
        EndpointAccess.Unknown => "The code doesn't settle it: check it yourself.",
        EndpointAccess.BrowserOnly => "[Authorize] on a page that runs in the browser: the user can get around it, so the API has to check too.",
        EndpointAccess.Anonymous => "Open on purpose: AllowAnonymous.",
        _ => "Needs a login, a role or a policy.",
    };
}

/// <summary>One endpoint in the list.</summary>
public sealed class EndpointRowViewModel(EndpointApp app, EndpointInfo endpoint, string root)
{
    public EndpointApp App { get; } = app;

    public EndpointInfo Endpoint { get; } = endpoint;

    public string Route => Endpoint.Route;

    public string Method => Endpoint.Method;

    public string Kind => EndpointMap.KindText(Endpoint.Kind);

    public string Handler => Endpoint.Handler;

    public string AccessText => EndpointMap.AccessText(Endpoint.Access);

    public string Explanation => AccessChipViewModel.Explain(Endpoint.Access);

    public string StateClass => AccessChipViewModel.StateName(Endpoint.Access);

    /// <summary>The line under the route: why, or the code behind it when there is nothing to say why.</summary>
    public string Detail => Endpoint.Access == EndpointAccess.NotDefined ? $"{Handler} · {Place}" : Endpoint.Reasons.Count > 0 ? Endpoint.Reasons[0] : string.Empty;

    public string ReasonsText => string.Join(Environment.NewLine, Endpoint.Reasons);

    public string NotesText => string.Join(Environment.NewLine, Endpoint.Notes);

    public bool HasNotes => Endpoint.Notes.Count > 0;

    public string Place { get; } = $"{FolderWalker.Relative(root, endpoint.File)}:{endpoint.Line}";

    public bool Matches(string text) =>
        text.Length == 0 || ((string[])[Route, Method, Handler, Place, Kind, .. Endpoint.Reasons]).Any(v => v.Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The routes and pages of the ASP.NET Core and Blazor apps in the workspace, and what protects each one.</summary>
public sealed partial class EndpointMapViewModel : WorkspaceToolViewModel
{
    private const string AllApps = "All apps";

    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private List<EndpointRowViewModel> _all = [];
    private IReadOnlyList<EndpointApp> _apps = [];
    private IReadOnlyList<string> _legacy = [];
    private string? _root;
    private bool _filling;

    public EndpointMapViewModel(IToolHost host, Func<IReadOnlyList<CodeOpener>>? findEditors = null)
        : base(host) => _findEditors = findEditors ?? CodeOpener.Find;

    public ObservableCollection<EndpointRowViewModel> Endpoints { get; } = [];

    public ObservableCollection<string> Apps { get; } = [];

    public IReadOnlyList<AccessChipViewModel> Chips { get; } = [.. Enum.GetValues<EndpointAccess>().Select(a => new AccessChipViewModel(a))];

    [ObservableProperty]
    private string? _selectedApp;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private EndpointRowViewModel? _selected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNotices), nameof(NoticesTitle))]
    private IReadOnlyList<string> _notices = [];

    public bool HasSelection => Selected is not null;

    public bool HasEndpoints => _all.Count > 0;

    public bool HasNotices => Notices.Count > 0;

    public string NoticesTitle => Notices.Count == 1 ? "1 thing to know about how it was read" : $"{Notices.Count} things to know about how it was read";

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnSelectedAppChanged(string? value) => ApplyFilter();

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the code under {folder}...";
        var scan = await Task.Run(() => EndpointMap.Scan(folder, cancellationToken), cancellationToken).ConfigureAwait(true);
        _root = folder;
        _apps = scan.Apps;
        _legacy = scan.LegacyProjects;
        _all = [.. scan.Apps.SelectMany(a => a.Endpoints.Select(e => new EndpointRowViewModel(a, e, folder)))];

        _filling = true;
        var app = SelectedApp;
        Apps.Clear();
        Apps.Add(AllApps);
        foreach (var one in scan.Apps)
        {
            Apps.Add(NameOf(one));
        }

        SelectedApp = app is not null && Apps.Contains(app) ? app : AllApps;
        _filling = false;
        ApplyFilter();
        OnPropertyChanged(nameof(HasEndpoints));

        var open = _all.Count(r => r.Endpoint.Access == EndpointAccess.NotDefined);
        var unknown = _all.Count(r => r.Endpoint.Access == EndpointAccess.Unknown);
        Summary = scan.Apps.Count == 0
            ? $"No ASP.NET Core or Blazor app under {folder}." + LegacyText
            : $"{_all.Count} endpoints in {scan.Apps.Count} {(scan.Apps.Count == 1 ? "app" : "apps")} · {open} with no authorization defined · {unknown} that the code doesn't settle.{LegacyText}";
    }

    private string LegacyText => _legacy.Count == 0 ? string.Empty
        : $" {_legacy.Count} .NET Framework web {(_legacy.Count == 1 ? "project isn't" : "projects aren't")} read.";

    // Two apps can have the same name in different repositories.
    private string NameOf(EndpointApp app) =>
        _apps.Count(a => a.Name == app.Name) == 1 ? app.Name : $"{app.Name} ({FolderWalker.Relative(_root!, app.ProjectPath)})";

    [RelayCommand]
    private void ToggleAccess(AccessChipViewModel? chip)
    {
        if (chip is not null)
        {
            chip.IsSelected = !chip.IsSelected;
            ApplyFilter();
        }
    }

    [RelayCommand]
    private async Task OpenCodeAsync(EndpointRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        // The editor picked in the stack trace tool, or the first one installed.
        var saved = Host.Settings.Load(StackTraceViewModel.SettingsId, StackTraceJsonContext.Default.StackTraceToolSettings)?.Editor;
        var editors = await Task.Run(_findEditors).ConfigureAwait(true);
        var editor = saved is null ? editors.Count > 0 ? editors[0] : null : editors.FirstOrDefault(e => e.Name == saved);
        var (path, line) = (row.Endpoint.File, row.Endpoint.Line);
        if (!(editor?.Open(path, line) ?? await Host.Dialogs.OpenInSystemAsync(path).ConfigureAwait(true)))
        {
            Host.Notifier.ShowError($"Couldn't open {path}.");
        }
        else if (editor is null)
        {
            Host.Notifier.ShowInfo($"Opened {Path.GetFileName(path)}: go to line {line}.");
        }
    }

    [RelayCommand]
    private async Task CopyCsvAsync()
    {
        if (_root is null || Endpoints.Count == 0)
        {
            return;
        }

        await Host.Clipboard.SetTextAsync(Csv()).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {Endpoints.Count} endpoints as CSV: paste them into Excel.");
    }

    [RelayCommand]
    private async Task SaveCsvAsync()
    {
        if (_root is null || Endpoints.Count == 0
            || await Host.Dialogs.SaveFileAsync("Save the endpoints", "endpoints.csv", [new FileFilter("CSV", ["*.csv"])]).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        try
        {
            // With a BOM, so Excel reads the names as UTF-8.
            await File.WriteAllTextAsync(path, Csv(), new System.Text.UTF8Encoding(true)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Saved {Endpoints.Count} endpoints to {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save: " + ex.Message);
        }
    }

    private string Csv() => EndpointMap.ToCsv(Endpoints.Select(r => (r.App, r.Endpoint)), _root!);

    private void ApplyFilter()
    {
        if (_filling || _root is null)
        {
            return;
        }

        var app = _apps.FirstOrDefault(a => NameOf(a) == SelectedApp);
        var text = FilterText.Trim();
        var inApp = _all.Where(r => app is null || r.App == app).ToList();
        foreach (var chip in Chips)
        {
            chip.Count = inApp.Count(r => r.Endpoint.Access == chip.Access);
        }

        var chosen = Chips.Where(c => c.IsSelected).Select(c => c.Access).ToHashSet();
        var previous = Selected;
        Endpoints.Clear();
        // What needs a look comes first.
        foreach (var row in inApp.Where(r => (chosen.Count == 0 || chosen.Contains(r.Endpoint.Access)) && r.Matches(text)).OrderBy(r => r.Endpoint.Access))
        {
            Endpoints.Add(row);
        }

        Selected = previous is not null && Endpoints.Contains(previous) ? previous : null;
        Notices = app is not null ? app.Notices : [.. _apps.SelectMany(a => a.Notices.Select(n => _apps.Count > 1 ? $"{NameOf(a)}: {n}" : n))];
    }
}
