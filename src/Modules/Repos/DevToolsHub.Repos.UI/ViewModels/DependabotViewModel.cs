using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A repository of the workspace and whether it has a dependabot.yml.</summary>
public sealed partial class DependabotRepoViewModel(string path, string name) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = name;

    /// <summary>How many things the saved file checks; null without a file, -1 when it can't be read.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateClass))]
    private int? _checks;

    public string StateText => Checks switch
    {
        null => "No dependabot.yml",
        < 0 => "Has an error",
        1 => "1 check",
        _ => $"{Checks} checks",
    };

    public string StateClass => Checks switch { null => "warn", < 0 => "bad", _ => "good" };
}

/// <summary>A day of the calendar.</summary>
public sealed record DependabotDay(string Number, bool IsInMonth, bool IsToday, bool Runs, string? Tip);

/// <summary>What runs at one time: "Mon 29 Dec", "09:00", "NuGet packages, GitHub Actions".</summary>
public sealed record DependabotRunRow(string Day, string Time, string What);

/// <summary>
/// The dependabot.yml of each repository of the workspace: what to check, how often and how many pull requests,
/// as plain options over the text of the file (which can be edited too), and a calendar of when GitHub will run it.
/// </summary>
public sealed partial class DependabotViewModel : WorkspaceToolViewModel, IClosingGuard, IShowsTarget
{
    private readonly IGitRunner _git;
    private readonly TimeProvider _clock;
    private readonly string _localZone;

    // Entries taken out in this session, to put them back as they were.
    private readonly Dictionary<string, JsonObject> _removed = new(StringComparer.Ordinal);
    private IReadOnlyList<DependabotSource> _sources = [];
    private DependabotFile _file = new([], null);
    private string _saved = string.Empty;

    /// <summary>The file as it was when it was opened, before what is changed here, saved or not.</summary>
    [ObservableProperty]
    private string _openedText = string.Empty;
    private bool _fromForm;
    private bool _switching;
    private int _monthOffset;

    public DependabotViewModel(IToolHost host, IGitRunner git, TimeProvider clock)
        : base(host)
    {
        _git = git;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _localZone = DependabotUpdateViewModel.IanaName(clock.LocalTimeZone) ?? "UTC";
        ShowRuns();
    }

    public ObservableCollection<DependabotRepoViewModel> Repositories { get; } = [];

    public ObservableCollection<DependabotUpdateViewModel> Updates { get; } = [];

    public static IReadOnlyList<string> WeekDays { get; } = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection), nameof(FilePath))]
    private DependabotRepoViewModel? _selected;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Options))]
    private DependabotUpdateViewModel? _selectedUpdate;

    /// <summary>The text of the file: the options read it and change it.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasProblems))]
    private string _problems = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasHostWarning))]
    private string? _hostWarning;

    /// <summary>The Dependabot page of the repository on GitHub, or null.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsOnGitHub))]
    private string? _gitHubPage;

    [ObservableProperty]
    private string _nextText = string.Empty;

    [ObservableProperty]
    private string _nextWhat = string.Empty;

    [ObservableProperty]
    private string _monthText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<DependabotDay> _days = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasRuns))]
    private IReadOnlyList<DependabotRunRow> _nextRuns = [];

    public bool HasSelection => Selected is not null;

    public bool HasRepositories => Repositories.Count > 0;

    /// <summary>The selected check when it is on: its options show.</summary>
    public IReadOnlyList<DependabotUpdateViewModel> Options => SelectedUpdate is { IsOn: true } update ? [update] : [];

    public bool HasError => Error is not null;

    public bool HasProblems => Problems.Length > 0;

    public bool HasHostWarning => HostWarning is not null;

    public bool IsOnGitHub => GitHubPage is not null;

    public bool HasRuns => NextRuns.Count > 0;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Text);

    public bool HasSources => _sources.Count > 0;

    public bool HasSeveral => Updates.Count(u => u.IsOn) > 1;

    public string? FilePath => Selected is null ? null : Dependabot.PathOf(Selected.Path);

    public string ZoneText => $"Days and times are in your time zone ({_localZone}).";

    partial void OnTextChanged(string value)
    {
        IsDirty = value != _saved;
        _file = Dependabot.Parse(value);
        Error = _file.Error;
        if (!_fromForm)
        {
            ShowUpdates();
        }
        else
        {
            foreach (var update in Updates.Where(u => u.Update is not null))
            {
                update.Update = _file.Updates.ElementAtOrDefault(update.Update!.Index);
            }
        }

        OnPropertyChanged(nameof(HasSeveral));
        ShowProblems();
        ShowRuns();
    }

    partial void OnSelectedChanged(DependabotRepoViewModel? oldValue, DependabotRepoViewModel? newValue) => _ = SwitchAsync(oldValue, newValue);

    private async Task SwitchAsync(DependabotRepoViewModel? oldValue, DependabotRepoViewModel? newValue)
    {
        if (_switching)
        {
            return;
        }

        if (IsDirty && oldValue is not null && newValue != oldValue && !await MayLeaveAsync(oldValue).ConfigureAwait(true))
        {
            _switching = true;
            Selected = oldValue;
            _switching = false;
            return;
        }

        await LoadAsync(newValue).ConfigureAwait(true);
    }

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for repositories under {folder}...";
        var found = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken)
            .Select(r => (Path: r, Checks: ChecksOf(Dependabot.Read(r)))).ToList(), cancellationToken).ConfigureAwait(true);
        var previous = Selected;
        _switching = IsDirty;
        Repositories.Clear();
        foreach (var (path, checks) in found)
        {
            var name = Workspace.SamePath(path, folder) ? Path.GetFileName(path) : FolderWalker.Relative(folder, path);

            // The one being edited stays, with its unsaved changes.
            Repositories.Add(IsDirty && previous?.Path == path ? previous : new DependabotRepoViewModel(path, name) { Checks = checks });
        }

        OnPropertyChanged(nameof(HasRepositories));
        Summarise(folder);
        var again = Repositories.FirstOrDefault(r => r.Path == previous?.Path);
        if (_switching && again is null)
        {
            // Its folder is gone from the list: what wasn't saved goes with it.
            IsDirty = false;
            _switching = false;
        }

        Selected = again ?? Repositories.FirstOrDefault();
        _switching = false;
    }

    /// <summary>Opens a repository that another tool found without the file.</summary>
    public Task ShowAsync(ToolTarget target) => ShowTargetAsync(target);

    protected override bool TryShow(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Repositories.FirstOrDefault(r => Workspace.SamePath(r.Path, target.Folder)) is not { } repository)
        {
            return false;
        }

        Selected = repository;
        return true;
    }

    private void Summarise(string folder)
    {
        var missing = Repositories.Count(r => r.Checks is null);
        Summary = Repositories.Count == 0 ? $"No git repositories under {folder}."
            : (Repositories.Count == 1 ? "1 repository" : $"{Repositories.Count} repositories") + (missing > 0 ? $" · {missing} without a dependabot.yml." : ".");
    }

    private static int? ChecksOf(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var file = Dependabot.Parse(text);
        return file.Error is null ? file.Updates.Count : -1;
    }

    private async Task LoadAsync(DependabotRepoViewModel? repo)
    {
        _removed.Clear();
        _monthOffset = 0;
        HostWarning = null;
        GitHubPage = null;
        try
        {
            _sources = repo is null ? [] : await Task.Run(() => Dependabot.Detect(repo.Path)).ConfigureAwait(true);
            if (repo != Selected)
            {
                return;
            }

            _saved = repo is null ? string.Empty : Dependabot.Read(repo.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _saved = string.Empty;
            Host.Notifier.ShowError("Couldn't read the dependabot.yml: " + ex.Message);
        }

        SelectedUpdate = null;
        OpenedText = _saved;
        if (Text == _saved)
        {
            OnTextChanged(_saved);
        }
        else
        {
            Text = _saved;
        }

        OnPropertyChanged(nameof(HasSources));
        OnPropertyChanged(nameof(FilePath));
        if (repo is not null)
        {
            await CheckHostAsync(repo).ConfigureAwait(true);
        }
    }

    /// <summary>Dependabot only runs on GitHub: says so when the repository's origin is somewhere else.</summary>
    private async Task CheckHostAsync(DependabotRepoViewModel repo)
    {
        var result = await _git.RunAsync(repo.Path, ["remote", "get-url", "origin"], TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        if (repo != Selected || result is null)
        {
            return;
        }

        var remote = result.Success ? result.Output.Trim() : string.Empty;
        GitHubPage = Dependabot.GitHubUrl(remote) is { } url ? url + "/network/updates" : null;
        HostWarning = GitHubPage is not null || remote.Contains("github", StringComparison.OrdinalIgnoreCase) ? null
            : remote.Length == 0 ? "This repository has no origin yet. Dependabot runs once it is on GitHub."
            : "The origin of this repository isn't on GitHub. GitHub is the one that runs this file: elsewhere (Azure DevOps, GitLab...) it does nothing.";
    }

    /// <summary>The rows again from the text: what the file checks, then what was found and isn't checked.</summary>
    private void ShowUpdates()
    {
        var selected = SelectedUpdate?.Key;
        var position = SelectedUpdate is null ? 0 : Updates.IndexOf(SelectedUpdate);
        var rows = new List<DependabotUpdateViewModel>();
        rows.AddRange(_file.Updates.Select(u => Row(new DependabotSource(u.Ecosystem, u.Directories), u)));
        if (_file.Error is null)
        {
            var checkedNow = _file.Updates.Select(u => u.Ecosystem).ToHashSet(StringComparer.Ordinal);
            rows.AddRange(_sources.Where(s => !checkedNow.Contains(s.Ecosystem)).Select(s => Row(s, null)));
        }

        SelectedUpdate = null;
        Updates.Clear();
        foreach (var row in rows)
        {
            Updates.Add(row);
        }

        SelectedUpdate = rows.FirstOrDefault(r => r.Key == selected) ?? rows.ElementAtOrDefault(Math.Max(0, position)) ?? rows.FirstOrDefault();

        DependabotUpdateViewModel Row(DependabotSource source, DependabotUpdate? update) => new(source, update, _localZone, Edit);
    }

    private void ShowProblems()
    {
        try
        {
            Problems = Selected is null ? string.Empty : string.Join(Environment.NewLine, Dependabot.Problems(Text, _file, Selected.Path, _sources));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Problems = ex.Message;
        }
    }

    /// <summary>An option changed: the text changes with it, and the rows keep the focus.</summary>
    private void Edit(Func<string, string> change)
    {
        try
        {
            _fromForm = true;
            Text = change(Text);
        }
        catch (YamlPatchException ex)
        {
            Host.Notifier.ShowError(ex.Message);
        }
        finally
        {
            _fromForm = false;
        }
    }

    /// <summary>The changes that add or remove rows.</summary>
    private void Rewrite(Func<string, string> change)
    {
        try
        {
            Text = change(Text);
        }
        catch (YamlPatchException ex)
        {
            Host.Notifier.ShowError(ex.Message);
        }
    }

    [RelayCommand]
    private void Create()
    {
        if (Selected is not null && _sources.Count > 0)
        {
            Text = Dependabot.Create(_sources, _localZone);
            Host.Notifier.ShowInfo("A dependabot.yml for what this repository has: check it and Save.");
        }
    }

    [RelayCommand]
    private void Toggle(DependabotUpdateViewModel? row)
    {
        if (row is null || HasError)
        {
            return;
        }

        SelectedUpdate = row;
        if (row.Update is { } update)
        {
            _removed[row.Source.Ecosystem] = update.Node.DeepClone().AsObject();
            Rewrite(t => Dependabot.Remove(t, update.Index));
        }
        else if (IsEmpty)
        {
            Text = Dependabot.Create([row.Source], _localZone);
        }
        else
        {
            var entry = _removed.Remove(row.Source.Ecosystem, out var before) ? before : NewEntry(row.Source);
            Rewrite(t => Dependabot.Add(t, entry));
        }

        SelectedUpdate = Updates.FirstOrDefault(u => u.Source.Ecosystem == row.Source.Ecosystem) ?? SelectedUpdate;
    }

    /// <summary>A new entry runs with the ones already there.</summary>
    private JsonObject NewEntry(DependabotSource source)
    {
        var entry = Dependabot.NewEntry(source, _localZone);
        if (_file.Updates.FirstOrDefault(u => u.MultiGroup is null)?.Node["schedule"] is { } schedule)
        {
            entry["schedule"] = schedule.DeepClone();
        }

        return entry;
    }

    [RelayCommand]
    private void UseForAll()
    {
        if (SelectedUpdate?.Update is { } update)
        {
            Rewrite(t => Dependabot.CopyToAll(t, update.Index));
            Host.Notifier.ShowInfo("Every check has now the same schedule, pull requests, limit and waiting days.");
        }
    }

    [RelayCommand]
    private void PreviousMonth() => MoveMonth(-1);

    [RelayCommand]
    private void NextMonth() => MoveMonth(1);

    private void MoveMonth(int by)
    {
        _monthOffset = Math.Clamp(_monthOffset + by, 0, 24);
        ShowRuns();
    }

    private void ShowRuns()
    {
        var zone = _clock.LocalTimeZone;
        var now = _clock.GetLocalNow();
        var today = DateOnly.FromDateTime(now.DateTime);
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(_monthOffset);
        var first = month.AddDays(-(((int)month.DayOfWeek + 6) % 7));

        var runs = RunsUntil(first.AddDays(42));
        var byDay = runs.GroupBy(r => r.Run.Day).ToDictionary(g => g.Key, g => string.Join(Environment.NewLine, Rows(g).Select(r => $"{r.Time}: {r.What}")));
        MonthText = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        Days =
        [
            .. Enumerable.Range(0, 42).Select(i => first.AddDays(i)).Select(d =>
                new DependabotDay(d.Day.ToString(CultureInfo.InvariantCulture), d.Month == month.Month, d == today, byDay.ContainsKey(d), byDay.GetValueOrDefault(d))),
        ];

        // Something yearly or on a rare cron is further away than the calendar.
        var next = Rows(RunsUntil(today.AddDays(70)));
        if (next.Count < 6)
        {
            next = Rows(RunsUntil(today.AddDays(800)));
        }

        NextRuns = [.. next.Take(6)];
        (NextText, NextWhat) = NextRuns.Count > 0 ? ($"{NextRuns[0].Day}, {NextRuns[0].Time}", NextRuns[0].What)
            : IsEmpty ? ("Never", "This repository has no dependabot.yml, so Dependabot doesn't look for new versions.")
            : ("No date to show", HasError ? "The file can't be read." : "No check has a schedule that runs.");

        List<(DependabotUpdate Update, DependabotRun Run)> RunsUntil(DateOnly day)
        {
            var midnight = day.ToDateTime(TimeOnly.MinValue);
            var to = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
            return [.. _file.Updates.Where(u => u.Limit != 0).SelectMany(u => u.Schedule.Between(now, to, zone).Select(r => (u, r)))];
        }
    }

    private static List<DependabotRunRow> Rows(IEnumerable<(DependabotUpdate Update, DependabotRun Run)> runs) =>
        [.. runs.GroupBy(r => (r.Run.Day, r.Run.At)).OrderBy(g => g.Key.Day).ThenBy(g => g.Key.At ?? DateTimeOffset.MinValue).Select(g => new DependabotRunRow(
            g.Key.Day.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture),
            g.Key.At?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "any time",
            string.Join(", ", g.Select(r => r.Update.Title).Distinct())))];

    [RelayCommand]
    private void Save()
    {
        if (Selected is { } repo)
        {
            Save(repo);
        }
    }

    private bool Save(DependabotRepoViewModel repo)
    {
        if (HasError)
        {
            Host.Notifier.ShowError("Not saved, GitHub wouldn't read it: " + Error);
            return false;
        }

        try
        {
            Dependabot.Write(repo.Path, Text);
            _saved = Dependabot.Read(repo.Path);
            repo.Checks = ChecksOf(_saved);
            Summarise(Folder ?? string.Empty);
            if (repo == Selected && Text != _saved)
            {
                _fromForm = true;
                Text = _saved;
                _fromForm = false;
            }

            IsDirty = false;
            Host.Notifier.ShowInfo($"Saved {FolderWalker.Relative(repo.Path, Dependabot.PathOf(repo.Path))} in {repo.Name}. Commit and push it for GitHub to use it.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save the dependabot.yml: " + ex.Message);
            return false;
        }
    }

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync(Selected);

    private async Task<bool> MayLeaveAsync(DependabotRepoViewModel repo)
    {
        var choice = await Host.Dialogs.ChooseAsync("Unsaved dependabot.yml",
            $"The dependabot.yml of {repo.Name} has changes that aren't saved.", ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true);
        return choice == 1 || (choice == 0 && Save(repo));
    }

    public async Task<bool> CanCloseAsync() => !IsDirty || Selected is null || await MayLeaveAsync(Selected).ConfigureAwait(true);
}
