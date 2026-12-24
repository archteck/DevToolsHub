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

    public static string Explain(EndpointAccess access) => access switch
    {
        EndpointAccess.NotDefined => "Nothing in the code asks for a login, and nothing says it is open on purpose.",
        EndpointAccess.Unknown => "The code doesn't settle it: check it yourself.",
        EndpointAccess.BrowserOnly => "[Authorize] on a page that runs in the browser: the user can get around it, so the API has to check too.",
        EndpointAccess.Anonymous => "Open on purpose: AllowAnonymous.",
        _ => "Needs a login, a role or a policy.",
    };
}

/// <summary>One endpoint in the list.</summary>
public sealed class EndpointRowViewModel(EndpointApp app, EndpointInfo endpoint, string root, EndpointChange? change = null) : ReviewedRow
{
    public EndpointApp App { get; } = app;

    public EndpointInfo Endpoint { get; } = endpoint;

    /// <summary>What the branch did to it; null when it didn't change, or nothing was compared.</summary>
    public EndpointChange? Change { get; } = change;

    public bool HasChange => Change is not null;

    /// <summary>It is in the main branch and not here: there is no code to open.</summary>
    public bool IsThere => Change?.Kind != EndpointChangeKind.Removed;

    public string ChangeText => Change switch
    {
        { Kind: EndpointChangeKind.New } => "New",
        { Kind: EndpointChangeKind.Removed } => "Removed",
        { Before: { } before } when before.Access != Endpoint.Access => before.Access == EndpointAccess.Unknown ? "Was unclear" : $"Was {EndpointMap.AccessText(before.Access).ToLowerInvariant()}",
        not null => "Asks for something else",
        _ => string.Empty,
    };

    public string ChangeClass => Change?.Kind switch
    {
        EndpointChangeKind.LessProtected => "bad",
        EndpointChangeKind.Removed => "warn",
        _ => "info",
    };

    public bool HasBefore => Change?.Before is not null;

    public string BeforeText => Change?.Before is { } before ? string.Join(Environment.NewLine, before.Reasons.Prepend(EndpointMap.AccessText(before.Access) + ":")) : string.Empty;

    public override string? ReviewKey { get; } = endpoint.Access is EndpointAccess.Protected or EndpointAccess.Anonymous || change?.Kind == EndpointChangeKind.Removed ? null
        : KeyOf(app, endpoint);

    /// <summary>What an endpoint that needs a look is known by, here and on the solution page.</summary>
    public static string KeyOf(EndpointApp app, EndpointInfo endpoint)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(endpoint);
        return $"{app.ProjectPath}|{endpoint.Method} {endpoint.Route}|{endpoint.Handler}|{endpoint.Access}|{string.Join('|', endpoint.Reasons)}";
    }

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
public sealed partial class EndpointMapViewModel : ReviewingToolViewModel
{
    public const string ToolId = "endpoint-map";
    private const string AllApps = "All apps";

    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private readonly IGitRunner _git;
    private EndpointChanges? _changes;
    private List<EndpointRowViewModel> _removed = [];
    private List<EndpointRowViewModel> _all = [];
    private IReadOnlyList<EndpointApp> _apps = [];
    private IReadOnlyList<string> _legacy = [];
    private string? _root;
    private bool _filling;

    public EndpointMapViewModel(IToolHost host, IGitRunner git, Func<IReadOnlyList<CodeOpener>>? findEditors = null)
        : base(host, ToolId) => (_git, _findEditors) = (git, findEditors ?? CodeOpener.Find);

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

    /// <summary>Shows only what the branches change, against where they left the main one.</summary>
    [ObservableProperty]
    private bool _sinceMain;

    /// <summary>Why the list of changes is empty; null when it isn't, or when it is the filter.</summary>
    [ObservableProperty]
    private string? _noChangesText;

    protected override IEnumerable<ReviewedRow> Rows => _all;

    protected override IReadOnlyList<ReviewedRow> Shown => Endpoints;

    protected override void PickRow(ReviewedRow? row) => Selected = row as EndpointRowViewModel;

    protected override void ClearFilters()
    {
        _filling = true;
        SinceMain = false;
        FilterText = string.Empty;
        SelectedApp = AllApps;
        foreach (var chip in Chips)
        {
            chip.IsSelected = false;
        }

        _filling = false;
    }

    public bool HasSelection => Selected is not null;

    public bool HasEndpoints => _all.Count > 0 || _removed.Count > 0;

    public bool HasNotices => Notices.Count > 0;

    public string NoticesTitle => Notices.Count == 1 ? "1 thing to know about how it was read" : $"{Notices.Count} things to know about how it was read";

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnSelectedAppChanged(string? value) => ApplyFilter();

    /// <summary>The code is read again, so what shows is what is there now.</summary>
    async partial void OnSinceMainChanged(bool value)
    {
        if (value && !IsBusy && _root is not null)
        {
            await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
            if (_changes is null)
            {
                SinceMain = false;
            }
        }
        else if (!value && _root is not null)
        {
            _changes = null;
            ShowRows();
            ApplyFilter();
            ShowSummary();
        }
    }

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the code under {folder}...";
        var scan = await Task.Run(() => EndpointMap.Scan(folder, cancellationToken), cancellationToken).ConfigureAwait(true);
        EndpointChanges? changes = null;
        if (SinceMain)
        {
            Summary = "Reading the code as it was in the main branch...";
            changes = await Task.Run(() => EndpointChanges.ReadAsync(_git, folder, scan, cancellationToken), cancellationToken).ConfigureAwait(true);
        }

        _root = folder;
        _apps = scan.Apps;
        _legacy = scan.LegacyProjects;
        _changes = changes;
        ShowRows();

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
        ShowSummary();
    }

    private void ShowRows()
    {
        var changed = (_changes?.Changes ?? []).Where(c => c.Kind != EndpointChangeKind.Removed).ToDictionary(c => c.Endpoint, c => c, ReferenceEqualityComparer.Instance as IEqualityComparer<EndpointInfo>);
        _all = [.. _apps.SelectMany(a => a.Endpoints.Select(e => new EndpointRowViewModel(a, e, _root!, changed.GetValueOrDefault(e))))];
        _removed = [.. (_changes?.Changes ?? []).Where(c => c.Kind == EndpointChangeKind.Removed).Select(c => new EndpointRowViewModel(c.App, c.Endpoint, _changes!.Root, c))];
        ReadMarks();
    }

    protected override void ShowSummary()
    {
        if (SinceMain && _changes is { } changes && (_apps.Count > 0 || changes.Changes.Count > 0))
        {
            var counts = Enum.GetValues<EndpointChangeKind>().Select(k => (Kind: k, Count: changes.Changes.Count(c => c.Kind == k))).Where(c => c.Count > 0)
                .Select(c => $"{c.Count} {c.Kind switch { EndpointChangeKind.LessProtected => "less protected", EndpointChangeKind.New => "new", EndpointChangeKind.Removed => "removed", _ => "that ask for something else" }}");
            Summary = changes.Changes.Count == 0 ? $"No endpoint changed since {BaseText}." : $"Since {BaseText}: {string.Join(" · ", counts)}{FineSummary}.";
            return;
        }

        var open = _all.Count(r => !r.IsFine && r.Endpoint.Access == EndpointAccess.NotDefined);
        var unknown = _all.Count(r => !r.IsFine && r.Endpoint.Access == EndpointAccess.Unknown);
        Summary = _apps.Count == 0
            ? $"No ASP.NET Core or Blazor app under {_root}." + LegacyText
            : $"{_all.Count} endpoints in {_apps.Count} {(_apps.Count == 1 ? "app" : "apps")} · {open} with no authorization defined · {unknown} that the code doesn't settle{FineSummary}.{LegacyText}";
    }

    private string BaseText => _changes?.Bases is [var one] ? one : "the main branch";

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
    private Task OpenCodeAsync(EndpointRowViewModel? row) =>
        row is not { IsThere: true } ? Task.CompletedTask : OpenAtLineAsync(row.Endpoint.File, row.Endpoint.Line, _findEditors);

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

    protected override void ApplyFilter()
    {
        if (_filling || _root is null)
        {
            return;
        }

        var app = _apps.FirstOrDefault(a => NameOf(a) == SelectedApp);
        var text = FilterText.Trim();
        var comparing = SinceMain && _changes is not null;
        var rows = comparing ? _all.Where(r => r.HasChange).Concat(ShowFine ? [] : _removed).ToList() : _all;

        // A removed endpoint has the app it was in, which is another object with the same name.
        var inApp = rows.Where(r => (app is null || r.App == app || (!r.IsThere && r.App.Name == app.Name)) && IsInView(r)).ToList();
        foreach (var chip in Chips)
        {
            chip.Count = inApp.Count(r => r.Endpoint.Access == chip.Access);
        }

        var chosen = Chips.Where(c => c.IsSelected).Select(c => c.Access).ToHashSet();
        var previous = Selected;
        Endpoints.Clear();
        // What needs a look comes first.
        foreach (var row in inApp.Where(r => (chosen.Count == 0 || chosen.Contains(r.Endpoint.Access)) && r.Matches(text)).OrderBy(r => comparing ? (int)r.Change!.Kind : 0).ThenBy(r => r.Endpoint.Access))
        {
            Endpoints.Add(row);
        }

        Selected = previous is not null && Endpoints.Contains(previous) ? previous : null;
        IsAllFine = !ShowFine && !comparing && _all.Count > 0 && _all.TrueForAll(r => r.IsFine);
        NoChangesText = comparing && Endpoints.Count == 0 && _changes!.Changes.Count == 0 ? $"No route or page is new, gone, or protected in another way since {BaseText}." : null;
        Notices = comparing ? _changes!.Notices : app is not null ? app.Notices : [.. _apps.SelectMany(a => a.Notices.Select(n => _apps.Count > 1 ? $"{NameOf(a)}: {n}" : n))];
    }
}
