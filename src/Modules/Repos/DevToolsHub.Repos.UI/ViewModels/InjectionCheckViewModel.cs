using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A state in the summary, with how many services have it. A click filters on it.</summary>
public sealed partial class InjectionChipViewModel(InjectionState state) : ObservableObject
{
    public InjectionState State { get; } = state;

    public string StateClass { get; } = StateName(state);

    public string Tip { get; } = Explain(state);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Text))]
    private int _count;

    [ObservableProperty]
    private bool _isSelected;

    public string Text => $"{InjectionCheck.StateText(State)}  {Count}";

    internal static string StateName(InjectionState state) => state switch
    {
        InjectionState.Missing or InjectionState.Lifetime => "bad",
        InjectionState.Unknown => "warn",
        _ => "good",
    };

    public static string Explain(InjectionState state) => state switch
    {
        InjectionState.Missing => "Something asks for it and nothing registers it: it fails when it is first needed.",
        InjectionState.Lifetime => "A scoped service kept by something that lives as long as the app. In Development .NET refuses it; in production the same object is shared by every request.",
        InjectionState.Unknown => "The code doesn't settle it: it may well be right. Check it yourself.",
        _ => "It is registered.",
    };
}

/// <summary>A place in the code, with its path as shown.</summary>
public sealed record InjectionPlaceViewModel(InjectionPlace Place, string Where)
{
    public string Text => Place.Text;
}

/// <summary>One service, or one problem, in the list.</summary>
public sealed class InjectionRowViewModel(InjectionApp app, InjectedService service, string root) : ReviewedRow
{
    public InjectionApp App { get; } = app;

    public InjectedService Service { get; } = service;

    /// <summary>The reason is part of it: another singleton that keeps the same service is another problem.</summary>
    public override string? ReviewKey { get; } = service.State == InjectionState.Registered ? null : KeyOf(app, service);

    /// <summary>What a problem is known by, here and on the solution page.</summary>
    public static string KeyOf(InjectionApp app, InjectedService service)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);
        return $"{app.ProjectPath}|{service.State}|{service.Service}|{string.Join('|', service.Reasons)}";
    }

    public string Name => Service.Service;

    public string Lifetime => Service.Lifetime;

    public string StateText => InjectionCheck.StateText(Service.State);

    public string StateClass => InjectionChipViewModel.StateName(Service.State);

    public string Explanation => InjectionChipViewModel.Explain(Service.State);

    /// <summary>The line under the name: who asks for it, or why.</summary>
    public string Detail => Service.State switch
    {
        InjectionState.Missing when Service.UsedBy.Count > 0 => "Asked for by " + Service.UsedBy[0].Text + (Service.UsedBy.Count > 1 ? $" and {Service.UsedBy.Count - 1} more" : string.Empty),
        _ => Service.Reasons.Count > 0 ? Service.Reasons[0] : string.Empty,
    };

    public string ReasonsText => string.Join(Environment.NewLine, Service.Reasons);

    public string FixesText => string.Join(Environment.NewLine + Environment.NewLine, Service.Fixes);

    public bool HasFixes => Service.Fixes.Count > 0;

    public IReadOnlyList<InjectionPlaceViewModel> UsedBy { get; } = [.. service.UsedBy.Select(p => new InjectionPlaceViewModel(p, Where(p, root)))];

    public IReadOnlyList<InjectionPlaceViewModel> RegisteredAt { get; } = [.. service.RegisteredAt.Select(p => new InjectionPlaceViewModel(p, Where(p, root)))];

    public bool HasUses => UsedBy.Count > 0;

    public bool HasRegistrations => RegisteredAt.Count > 0;

    private static string Where(InjectionPlace place, string root) => $"{FolderWalker.Relative(root, place.File)}:{place.Line}";

    public bool Matches(string text) => text.Length == 0
        || new[] { Name, Lifetime }.Concat(Service.Reasons).Concat(UsedBy.Concat(RegisteredAt).SelectMany(p => new[] { p.Text, p.Where })).Any(v => v.Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The services the apps of the workspace ask for and nobody registered, and the scoped ones that singletons keep.</summary>
public sealed partial class InjectionCheckViewModel : ReviewingToolViewModel
{
    public const string ToolId = "dependency-injection";
    private const string AllApps = "All apps";

    private readonly Func<IReadOnlyList<CodeOpener>> _findEditors;
    private List<InjectionRowViewModel> _all = [];
    private IReadOnlyList<InjectionApp> _apps = [];
    private IReadOnlyList<string> _legacy = [];
    private string? _root;
    private bool _filling;

    public InjectionCheckViewModel(IToolHost host, Func<IReadOnlyList<CodeOpener>>? findEditors = null)
        : base(host, ToolId) => _findEditors = findEditors ?? CodeOpener.Find;

    public ObservableCollection<InjectionRowViewModel> Services { get; } = [];

    public ObservableCollection<string> Apps { get; } = [];

    public IReadOnlyList<InjectionChipViewModel> Chips { get; } = [.. Enum.GetValues<InjectionState>().Select(s => new InjectionChipViewModel(s))];

    [ObservableProperty]
    private string? _selectedApp;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private InjectionRowViewModel? _selected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNotices), nameof(NoticesTitle))]
    private IReadOnlyList<string> _notices = [];

    protected override IEnumerable<ReviewedRow> Rows => _all;

    protected override IReadOnlyList<ReviewedRow> Shown => Services;

    protected override void PickRow(ReviewedRow? row) => Selected = row as InjectionRowViewModel;

    protected override void ClearFilters()
    {
        _filling = true;
        FilterText = string.Empty;
        SelectedApp = AllApps;
        foreach (var chip in Chips)
        {
            chip.IsSelected = false;
        }

        _filling = false;
    }

    public bool HasSelection => Selected is not null;

    public bool HasServices => _all.Count > 0;

    public bool HasNotices => Notices.Count > 0;

    public string NoticesTitle => Notices.Count == 1 ? "1 thing to know about how it was read" : $"{Notices.Count} things to know about how it was read";

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnSelectedAppChanged(string? value) => ApplyFilter();

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the code under {folder}...";
        var scan = await Task.Run(() => InjectionCheck.Scan(folder, cancellationToken), cancellationToken).ConfigureAwait(true);
        _root = folder;
        _apps = scan.Apps;
        _all = [.. scan.Apps.SelectMany(a => a.Services.Select(s => new InjectionRowViewModel(a, s, folder)))];

        ReadMarks();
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
        OnPropertyChanged(nameof(HasServices));

        _legacy = scan.LegacyProjects;
        ShowSummary();
    }

    protected override void ShowSummary()
    {
        var legacy = _legacy.Count == 0 ? string.Empty
            : $" {Count(_legacy.Count, ".NET Framework web project isn't", ".NET Framework web projects aren't")} read.";
        Summary = _apps.Count == 0
            ? $"No app that uses dependency injection under {_root}.{legacy}"
            : $"{Count(_apps.Count, "app", "apps")} · {Count(Of(InjectionState.Missing), "service", "services")} not registered · {Count(Of(InjectionState.Lifetime), "scoped service in a singleton", "scoped services in singletons")} · {Of(InjectionState.Unknown)} that the code doesn't settle{FineSummary}.{legacy}";
    }

    private int Of(InjectionState state) => _all.Count(r => r.Service.State == state && !r.IsFine);

    private static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    // Two apps can have the same name in different repositories.
    private string NameOf(InjectionApp app) =>
        _apps.Count(a => a.Name == app.Name) == 1 ? app.Name : $"{app.Name} ({FolderWalker.Relative(_root!, app.ProjectPath)})";

    [RelayCommand]
    private void ToggleState(InjectionChipViewModel? chip)
    {
        if (chip is not null)
        {
            chip.IsSelected = !chip.IsSelected;
            ApplyFilter();
        }
    }

    [RelayCommand]
    private Task OpenCodeAsync(InjectionPlace? place) => place is null ? Task.CompletedTask : OpenAtLineAsync(place.File, place.Line, _findEditors);

    [RelayCommand]
    private async Task CopyCsvAsync()
    {
        if (_root is null || Services.Count == 0)
        {
            return;
        }

        await Host.Clipboard.SetTextAsync(Csv()).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {Count(Services.Count, "service", "services")} as CSV: paste them into Excel.");
    }

    [RelayCommand]
    private async Task SaveCsvAsync()
    {
        if (_root is null || Services.Count == 0
            || await Host.Dialogs.SaveFileAsync("Save the services", "services.csv", [new FileFilter("CSV", ["*.csv"])]).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        try
        {
            // With a BOM, so Excel reads the names as UTF-8.
            await File.WriteAllTextAsync(path, Csv(), new System.Text.UTF8Encoding(true)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Saved {Count(Services.Count, "service", "services")} to {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save: " + ex.Message);
        }
    }

    private string Csv() => InjectionCheck.ToCsv(Services.Select(r => (r.App, r.Service)), _root!);

    protected override void ApplyFilter()
    {
        if (_filling || _root is null)
        {
            return;
        }

        var app = _apps.FirstOrDefault(a => NameOf(a) == SelectedApp);
        var text = FilterText.Trim();
        var inApp = _all.Where(r => (app is null || r.App == app) && IsInView(r)).ToList();
        foreach (var chip in Chips)
        {
            chip.Count = inApp.Count(r => r.Service.State == chip.State);
        }

        var chosen = Chips.Where(c => c.IsSelected).Select(c => c.State).ToHashSet();
        var previous = Selected;
        Services.Clear();
        // What needs a look comes first.
        foreach (var row in inApp.Where(r => (chosen.Count == 0 || chosen.Contains(r.Service.State)) && r.Matches(text)).OrderBy(r => r.Service.State))
        {
            Services.Add(row);
        }

        Selected = previous is not null && Services.Contains(previous) ? previous : null;
        Notices = app is not null ? app.Notices : [.. _apps.SelectMany(a => a.Notices.Select(n => _apps.Count > 1 ? $"{NameOf(a)}: {n}" : n))];
    }
}
