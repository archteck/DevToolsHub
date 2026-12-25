using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed class WhoUsesSettings
{
    public string? Owner { get; set; }

    public string? Sort { get; set; }

    /// <summary>The feeds are only asked once the user wants it.</summary>
    public bool AsksFeeds { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WhoUsesSettings))]
internal sealed partial class WhoUsesJsonContext : JsonSerializerContext;

/// <summary>
/// Which repositories on GitHub have a NuGet package, at which version and in which branches, and which ones are older than the
/// version that solves a problem. What nobody can tell from the files is said, never taken as clean.
/// </summary>
public sealed partial class WhoUsesViewModel : GitHubToolViewModel, IShowsTarget, IDisposable
{
    public const string ToolId = "who-uses-package";

    private const string Every = "all", Unknown = "unknown";

    private readonly PackageFinder _finder;
    private readonly IPackageSource _feeds;
    private readonly BroughtPackages _brought;
    private readonly WhoUsesSettings _settings;
    private IReadOnlyList<RepositoryPackages> _repositories = [];
    private List<WhoUsesRow> _uses = [];
    private List<WhoUsesRow> _missing = [];
    private CancellationTokenSource? _loading;
    private bool _isStarted;
    private bool _isClosed;
    private bool _isFilling;
    private bool _isEstimating;
    private string _login = string.Empty;

    public WhoUsesViewModel(IToolHost host, IGitHubCli gh, IPackageSource feeds, NuGetConfigReader? configs = null)
        : base(host)
    {
        _finder = new PackageFinder(gh);
        _feeds = feeds;
        _brought = new BroughtPackages(feeds, configs);
        _settings = host.Settings.Load(ToolId, WhoUsesJsonContext.Default.WhoUsesSettings) ?? new WhoUsesSettings();
        _asksFeeds = _settings.AsksFeeds;
        Sort = new TableSort(() =>
        {
            Save(s => s.Sort = Sort!.Text);
            Show();
        });
        Sort.Restore(_settings.Sort);
        _owners = [OwnerChoice.Everyone];
        _selectedOwner = OwnerChoice.Everyone;
        Search();
    }

    /// <summary>The exact name of the package, in any case.</summary>
    [ObservableProperty]
    private string _package = string.Empty;

    /// <summary>The versions without the problem, one for each line: "8.0.5, 9.0.3".</summary>
    [ObservableProperty]
    private string _solvedIn = string.Empty;

    /// <summary>Estimates what comes inside other packages, by asking the feeds what each one needs.</summary>
    [ObservableProperty]
    private bool _asksFeeds;

    /// <summary>Every package of every repository, to complete the name.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _names = [];

    /// <summary>The answer in one line.</summary>
    [ObservableProperty]
    private string _answer = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warning;

    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    /// <summary>What the feeds didn't answer in the last estimate.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFeedWarning))]
    private string? _feedWarning;

    public bool HasFeedWarning => !string.IsNullOrEmpty(FeedWarning);

    /// <summary>The feeds that want a login first.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSignIn))]
    private IReadOnlyList<FeedSource> _needSignIn = [];

    public bool CanSignIn => NeedSignIn.Count > 0;

    // ---------------------------------------------------------------- the list

    public TableSort Sort { get; }

    public ObservableCollection<WhoUsesRow> Items { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedInfo))]
    private WhoUsesRow? _selected;

    public bool HasSelection => Selected is not null;

    public string SelectedInfo => Selected is not { } row ? string.Empty : $"{(row.IsMissing ? row.Source : $"{Package.Trim()} {row.VersionText}")} · {row.BranchesText}";

    [ObservableProperty]
    private IReadOnlyList<CheckupChoice> _states = [];

    [ObservableProperty]
    private CheckupChoice? _selectedState;

    [ObservableProperty]
    private IReadOnlyList<CheckupChoice> _branches = [];

    [ObservableProperty]
    private CheckupChoice? _selectedBranch;

    [ObservableProperty]
    private IReadOnlyList<OwnerChoice> _owners;

    [ObservableProperty]
    private OwnerChoice? _selectedOwner;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private string _emptyText = string.Empty;

    /// <summary>The repositories where nobody can tell.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = string.Empty;

    public bool HasNote => Note.Length > 0;

    /// <summary>The note offers to ask the feeds while that is off.</summary>
    public bool CanAskFeeds => !AsksFeeds && _missing.Exists(r => r.State == PackageState.Unknown);

    public string NoteAction => SelectedState?.Key == Unknown ? "Back to the uses" : "Show them";

    public bool HasItems => Items.Count > 0;

    partial void OnPackageChanged(string? oldValue, string newValue)
    {
        // An empty box says null.
        if (newValue is null)
        {
            Package = string.Empty;
        }
        else if ((oldValue ?? string.Empty).Trim() != newValue.Trim())
        {
            Search();
        }
    }

    partial void OnSolvedInChanged(string value) => Search();

    async partial void OnAsksFeedsChanged(bool value)
    {
        Save(s => s.AsksFeeds = value);
        if (!value)
        {
            (FeedWarning, NeedSignIn) = (null, []);
            if (_isEstimating)
            {
                _loading?.Cancel();
                IsBusy = _isEstimating = false;
                Summary = ReadSummary();
            }
        }

        Search();

        // While it reads GitHub, asking the feeds comes after that.
        if (value && !IsBusy && _repositories.Count > 0)
        {
            await EstimateAsync().ConfigureAwait(true);
        }
    }

    partial void OnSelectedStateChanged(CheckupChoice? value)
    {
        OnPropertyChanged(nameof(NoteAction));
        Refilter(value);
    }

    partial void OnSelectedBranchChanged(CheckupChoice? value) => Refilter(value);

    partial void OnFilterTextChanged(string value) => Show();

    partial void OnSelectedOwnerChanged(OwnerChoice? value)
    {
        if (!_isFilling && value is not null)
        {
            Save(s => s.Owner = value.Login);
            Search();
        }
    }

    private void Refilter(CheckupChoice? value)
    {
        if (!_isFilling && value is not null)
        {
            Show();
        }
    }

    // ---------------------------------------------------------------- reading GitHub

    /// <summary>The first time the tool is shown.</summary>
    public async Task StartAsync()
    {
        if (!_isStarted)
        {
            _isStarted = true;
            await LoadAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public override async Task LoadAsync()
    {
        if (_isClosed)
        {
            return;
        }

        var token = Restart(ref _loading);
        IsBusy = true;
        Setup = null;
        Warning = null;
        _isEstimating = false;
        Summary = "Asking GitHub...";
        Search();
        try
        {
            var progress = new Progress<(int Listed, int Read)>(p =>
            {
                if (IsBusy && !token.IsCancellationRequested)
                {
                    Summary = p.Read < 0 ? $"Asking GitHub... {p.Listed:N0} repositories so far" : $"Reading the packages... {p.Read:N0} of {p.Listed:N0} repositories";
                }
            });

            // The files are many: they are read away from the window.
            var page = await Task.Run(() => _finder.ReadAsync(progress, token), token).ConfigureAwait(true);
            var names = await NamesOfAsync(page.Repositories, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            IsBusy = false;
            Setup = SetupFor(page.Problem);
            if (NeedsSetup)
            {
                Summary = "gh isn't ready.";
                return;
            }

            Warning = page.Problem is { } problem ? $"Not everything could be read: {problem.Message}" : page.Warning is { } left ? $"GitHub left something out: {left.TrimEnd('.')}. What is missing isn't counted below." : null;
            _repositories = page.Repositories;
            Names = names;
            _isFilling = true;
            Owners = OwnerChoice.Of([.. page.Repositories.Select(r => r.Name)], page.Login);
            SelectedOwner = Owners.FirstOrDefault(o => string.Equals(o.Login, _settings.Owner, StringComparison.OrdinalIgnoreCase)) ?? Owners[0];
            _isFilling = false;
            _login = page.Login;
            Summary = ReadSummary();
            Search();
            if (AsksFeeds)
            {
                await EstimateAsync().ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again, or closed.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private string ReadSummary() => $"{Repositories(_repositories.Count)} · {SolutionRowViewModel.Plural(_repositories.Sum(r => r.Branches.Count), "branch", "branches")} · signed in as {_login}";

    private static Task<List<string>> NamesOfAsync(IReadOnlyList<RepositoryPackages> repositories, CancellationToken token) =>
        Task.Run(() => repositories.SelectMany(r => r.Branches).SelectMany(b => b.Packages.Names).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList(), token);

    /// <summary>What was read from GitHub can already be searched while the feeds answer.</summary>
    private async Task EstimateAsync()
    {
        var token = Restart(ref _loading);
        IsBusy = _isEstimating = true;
        (FeedWarning, NeedSignIn) = (null, []);
        Summary = "Asking the feeds what the packages bring...";
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                if (_isEstimating && !token.IsCancellationRequested)
                {
                    Summary = $"Asking the feeds what the packages bring... {p.Done:N0} of {p.Total:N0} projects";
                }
            });
            var repositories = _repositories;
            var problems = await Task.Run(() => _brought.FillAsync(repositories, progress, token), token).ConfigureAwait(true);
            var names = await NamesOfAsync(repositories, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Names = names;
            NeedSignIn = problems.NeedsSignIn;
            FeedWarning = problems.Errors.Count == 0 ? null
                : $"Some feeds didn't answer, so what comes through their packages can't be told. {problems.Errors[0]}{(problems.Errors.Count > 1 ? $" (and {problems.Errors.Count - 1:N0} more)" : string.Empty)}";
            _isEstimating = false;
            Summary = ReadSummary();
            Search();
        }
        catch (Exception ex) when (ex is OperationCanceledException || token.IsCancellationRequested)
        {
            // Asked again, turned off, or closed.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = _isEstimating = false;
            }
        }
    }

    [RelayCommand]
    private void AskFeeds() => AsksFeeds = true;

    /// <summary>In the browser, through the feed's credential provider, like a restore.</summary>
    [RelayCommand]
    private async Task SignInAsync()
    {
        if (IsBusy || !CanSignIn)
        {
            return;
        }

        foreach (var feed in NeedSignIn)
        {
            if (_isClosed || !await _feeds.SignInAsync(feed, line => Dispatcher.UIThread.Post(() => FeedWarning = line)).ConfigureAwait(true))
            {
                FeedWarning = $"The login to {feed.Name} didn't work.";
                return;
            }
        }

        if (!IsBusy && !_isClosed)
        {
            await EstimateAsync().ConfigureAwait(true);
        }
    }

    /// <summary>An alert sends the user here, with the package and the versions that solve it.</summary>
    public Task ShowAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _isFilling = true;
        FilterText = string.Empty;
        SelectedOwner = Owners[0];
        (SelectedState, SelectedBranch) = (States[0], Branches[0]);
        _isFilling = false;
        (Package, SolvedIn) = (target.Item ?? string.Empty, target.Part ?? string.Empty);
        Search();
        return StartAsync();
    }

    // ---------------------------------------------------------------- the answer

    /// <summary>Looks for the package in what was read. It asks GitHub nothing.</summary>
    private void Search()
    {
        var name = Package.Trim();
        var solved = SolvedVersions.Parse(SolvedIn);
        var mine = _repositories.Where(r => SelectedOwner?.Has(r.Name) != false).ToList();
        _uses = name.Length == 0 ? [] : [.. mine.SelectMany(r => WhoUsesRow.Of(r, name, solved, AsksFeeds))];
        _missing = name.Length == 0 ? [] : [.. mine.SelectMany(r => WhoUsesRow.Missing(r, name, AsksFeeds))];

        _isFilling = true;
        var (state, branch) = (SelectedState?.Key, SelectedBranch?.Key);
        States =
        [
            new(Every, $"Every use ({Count(_uses)})"),
            .. solved is null ? (CheckupChoice[])[] : [Of("Before the fix", PackageState.Before), .. AsksFeeds ? [Of("Probably before", PackageState.ProbablyBefore)] : (CheckupChoice[])[], Of("Solved", PackageState.Solved, PackageState.ProbablySolved)],
            new(Unknown, $"Can't tell ({Count(_uses.Concat(_missing).Where(r => r.IsUnknown))})"),
        ];
        SelectedState = States.FirstOrDefault(s => s.Key == state) ?? States[0];
        Branches = [new(string.Empty, "Every branch"), .. _uses.Concat(_missing).SelectMany(r => r.Branches).Distinct().Order(StringComparer.OrdinalIgnoreCase).Select(b => new CheckupChoice(b, "In " + b))];
        SelectedBranch = Branches.FirstOrDefault(b => b.Key == branch) ?? Branches[0];
        _isFilling = false;

        var (silent, unread) = (Count(_missing.Where(r => r.State == PackageState.Unknown)), Count(_missing.Where(r => r.State == PackageState.Unread)));
        Note = string.Join(" ", new[]
        {
            silent > 0 ? $"In {Repositories(silent)} some branch doesn't name it, but another package may bring it: {(AsksFeeds && !_isEstimating ? "no feed said what some of the packages there need." : "without packages.lock.json, only the NuGet feeds can say.")}" : null,
            unread > 0 ? $"{Repositories(unread)} couldn't be read completely." : null,
        }.OfType<string>());
        OnPropertyChanged(nameof(CanAskFeeds));
        var probably = Count(_uses.Where(r => r.State is PackageState.ProbablyBefore or PackageState.ProbablyUses).ExceptBy(_uses.Where(r => r.State is PackageState.Before or PackageState.Uses).Select(r => r.Repository), r => r.Repository));
        var more = probably == 0 ? string.Empty : $", and probably {probably:N0} more";
        Answer = _repositories.Count == 0 || name.Length == 0 ? string.Empty
            : solved is null && SolvedIn.Trim().Length > 0 ? "Write a version like 3.1.4, or several with commas"
            : _uses.Count == 0 ? !Names.Contains(name, StringComparer.OrdinalIgnoreCase) && Names.Any(n => n.Contains(name, StringComparison.OrdinalIgnoreCase)) ? "Choose the whole name from the list" : "No project names it"
            : solved is not null ? $"{Repositories(Count(_uses.Where(r => r.IsBefore)))} before {solved}{more}"
            : _uses.TrueForAll(r => r.IsEstimate) ? $"No project names it, but {Repositories(probably)} probably {(probably == 1 ? "gets" : "get")} it through another package"
            : _uses.TrueForAll(r => r.Source.StartsWith("Through", StringComparison.Ordinal)) ? $"No project names it, but {Repositories(Count(_uses))} {(Count(_uses) == 1 ? "gets" : "get")} it through another package"
            : $"{Repositories(Count(_uses.Where(r => !r.IsEstimate)))} of {mine.Count:N0}{more}";
        Show();

        CheckupChoice Of(string text, params PackageState[] states) => new(string.Join(' ', states), $"{text} ({Count(_uses.Where(r => states.Contains(r.State)))})");
    }

    private static int Count(IEnumerable<WhoUsesRow> rows) => rows.Select(r => r.Repository).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private static string Repositories(int count) => SolutionRowViewModel.Plural(count, "repository", "repositories");

    /// <summary>Lists what the filters let through, what has to be solved first.</summary>
    private void Show()
    {
        if (_isFilling)
        {
            return;
        }

        var key = Selected?.Key;
        var text = FilterText.Trim();
        var state = SelectedState?.Key ?? Every;
        var branch = SelectedBranch?.Key ?? string.Empty;
        var rows = (state == Unknown ? _uses.Concat(_missing).Where(r => r.IsUnknown) : _uses.Where(r => state == Every || state.Split(' ').Contains(r.State.ToString())))
            .Where(r => (branch.Length == 0 || r.Branches.Contains(branch)) && (text.Length == 0 || $"{r.Repository} {r.Version} {r.Words}".Contains(text, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.State).ThenBy(r => WhoUsesRow.SortKey(r, "version")).ThenBy(r => r.Repository, StringComparer.OrdinalIgnoreCase);
        Items.Clear();
        foreach (var row in Sort.Order(rows, WhoUsesRow.SortKey))
        {
            Items.Add(row);
        }

        OnPropertyChanged(nameof(HasItems));
        Selected = Items.FirstOrDefault(r => r.Key == key);
        EmptyText = IsBusy && _repositories.Count == 0 ? "Reading the packages of your repositories. It takes about a minute the first time, and then every search is immediate."
            : _repositories.Count == 0 ? "GitHub gave no repository. Refresh to ask again."
            : Package.Trim().Length == 0 ? "Write the name of a NuGet package to see the repositories that have it."
            : _uses.Count > 0 || state == Unknown ? "Nothing here with these filters."
            : AsksFeeds && !_isEstimating && !HasNote ? "No project names this package and, by what the feeds say, no other package brings it."
            : "No project names this package." + (HasNote ? " That doesn't mean that nothing uses it: see the note above." : string.Empty);
    }

    [RelayCommand]
    private void ToggleMissing() => SelectedState = SelectedState?.Key == Unknown ? States[0] : States[^1];

    [RelayCommand]
    private Task OpenRepositoryAsync() => OpenAsync(Selected is { } row ? "https://github.com/" + row.Repository : null);

    [RelayCommand]
    private Task OpenPlaceAsync(PackagePlaceRow? place) => OpenAsync(place?.Url);

    /// <summary>The lines on the list, for a spreadsheet or a message.</summary>
    [RelayCommand]
    private async Task CopyListAsync()
    {
        if (Items.Count > 0)
        {
            await Host.Clipboard.SetTextAsync(string.Join(Environment.NewLine,
                Items.Select(r => string.Join('\t', r.Repository, r.VersionText, r.BranchesText, $"{r.Source} ({r.SourceInfo})", r.StateText)).Prepend(string.Join('\t', "Repository", Package.Trim(), "Branches", "Where it comes from", "State")))).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Copied {SolutionRowViewModel.Plural(Items.Count, "line")}");
        }
    }

    private void Save(Action<WhoUsesSettings> change)
    {
        change(_settings);
        Host.Settings.Save(ToolId, _settings, WhoUsesJsonContext.Default.WhoUsesSettings);
    }

    public void Dispose()
    {
        _isClosed = true;
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        (_feeds as IDisposable)?.Dispose();
    }
}
