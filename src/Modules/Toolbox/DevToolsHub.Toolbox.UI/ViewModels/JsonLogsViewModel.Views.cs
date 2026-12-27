using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>The ways to look at a log.</summary>
public enum LogView
{
    Events,
    Repeated,
    Queries,
    Requests,
    Silences,
    Overview,
    Deploy,
    Marks,
}

/// <summary>A filter to make from the picked event.</summary>
public sealed class LogChoice(string text, Action apply)
{
    /// <summary>For a menu, where one "_" would mark a key.</summary>
    public string Text { get; } = text.Replace("_", "__", StringComparison.Ordinal);

    public IRelayCommand Command { get; } = new RelayCommand(apply);
}

/// <summary>Which days of a folder to read.</summary>
/// <param name="ToNewest">Counted back from the newest one: goes on with the next day when it comes.</param>
public sealed record LogDays(string Text, DateOnly From, DateOnly To, bool ToNewest = false)
{
    public override string ToString() => Text;
}

// Finding things in a log: time, order, groups, the overview, folders with a log for each day.
public sealed partial class JsonLogsViewModel
{
    private const int AroundEvents = 100;
    private const int MostChoices = 14;
    private const int MostKeptWhileReading = 1_000_000;
    private static readonly TimeSpan s_aroundTime = TimeSpan.FromMinutes(1);

    private List<LogEntry> _matches = [];
    private IReadOnlyList<LogFile> _files = [];
    private IReadOnlyList<LogFile> _folderFiles = [];
    private CancellationTokenSource? _reading;
    private DateTimeOffset? _first;
    private DateTimeOffset? _last;
    private LogTimeRange? _range;
    private Regex? _pattern;
    private LogGroup? _group;
    private LogDays? _missing;
    private bool _quiet;

    // ------------------------------------------------------------ the filter

    [ObservableProperty]
    private bool _useRegex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchError))]
    private string _searchError = string.Empty;

    /// <summary>The first time to show, as typed; see <see cref="LogTimeRange.Parse"/>.</summary>
    [ObservableProperty]
    private string _from = string.Empty;

    [ObservableProperty]
    private string _to = string.Empty;

    /// <summary>How the times were understood, or why they weren't.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWhenNote))]
    private string _whenNote = string.Empty;

    /// <summary>There is something to say below the times; the overview is of the whole log, whatever they are.</summary>
    public bool HasWhenNote => IsList && (WhenNote.Length > 0 || HasMissingDays);

    [ObservableProperty]
    private bool _isWhenWrong;

    public bool HasSearchError => SearchError.Length > 0;

    public bool HasGroup => _group is not null || _endpoint is not null;

    public string GroupText => _endpoint ?? (_group is null ? string.Empty : "Like: " + _group.Last.Summary);

    public bool HasFilter => Search.Length > 0 || From.Length > 0 || To.Length > 0 || OnlyExceptions || HasGroup || Levels.Any(l => !l.IsChecked);

    public bool IsNothingShown => HasLog && _matches.Count == 0 && !IsDetour && !IsMarks;

    partial void OnSearchChanged(string value) => ReadSearch();

    partial void OnUseRegexChanged(bool value) => ReadSearch();

    partial void OnOnlyExceptionsChanged(bool value) => Refilter();

    partial void OnFromChanged(string value) => OnWhenChanged();

    partial void OnToChanged(string value) => OnWhenChanged();

    private void ReadSearch()
    {
        SearchError = string.Empty;
        _pattern = null;
        if (UseRegex && Search.Length > 0)
        {
            try
            {
                // Never backtracks: no pattern can hang the app on a big log.
                _pattern = new Regex(Search, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                SearchError = "Not a regular expression that can be used here: " + ex.Message;
            }
        }

        Refilter();
    }

    private void OnWhenChanged()
    {
        if (!_quiet && ReadRange())
        {
            Refilter();
        }

        if (!_quiet)
        {
            ShowSavedFilters(); // Also when what is typed is no time yet.
        }

        OnPropertyChanged(nameof(HasFilter));
    }

    /// <summary>Reads the times typed; true when the range is another one. One that can't be read leaves the last one that could.</summary>
    private bool ReadRange()
    {
        var timeOnly = _all.Count > 0 && _all[0].IsTimeOnly;
        var newest = timeOnly && _all.FindLast(e => e.Timestamp is not null) is { } last ? last.Timestamp : _last;
        var (range, error) = LogTimeRange.Parse(From, To, newest, timeOnly, DateTimeOffset.Now);
        IsWhenWrong = error is not null;
        WhenNote = error ?? range?.Text ?? string.Empty;
        FindMissingDays(error is null ? range : null);
        if (error is not null || range == _range)
        {
            return false;
        }

        _range = range;
        return true;
    }

    /// <summary>Changes several parts of the filter and filters once.</summary>
    private void Change(Action change)
    {
        _quiet = true;
        try
        {
            change();
        }
        finally
        {
            _quiet = false;
        }

        ReadRange();
        ReadSearch();
    }

    private void SetWhen(string from, string to) => Change(() => (From, To) = (from, to));

    /// <summary>"-15m" and the like, back from the newest event; empty for the whole log.</summary>
    [RelayCommand]
    private void ShowLast(string? time) => SetWhen(time ?? string.Empty, string.Empty);

    /// <summary>A stretch of the timeline; <paramref name="end"/> is the first moment after it.</summary>
    public void ShowBetween(DateTime start, DateTime end)
    {
        var timeOnly = _all.Count > 0 && _all[0].IsTimeOnly;
        SetWhen(LogTimeRange.Write(start, timeOnly), LogTimeRange.Write(end.AddSeconds(-1), timeOnly));
    }

    [RelayCommand]
    private void ClearFilters() => Change(() =>
    {
        (Search, From, To) = (string.Empty, string.Empty, string.Empty);
        UseRegex = false;
        OnlyExceptions = false;
        (_group, _endpoint) = (null, null);
        foreach (var level in Levels)
        {
            level.IsChecked = true;
        }
    });

    [RelayCommand]
    private void ClearGroup()
    {
        (_group, _endpoint) = (null, null);
        Refilter();
    }

    // ------------------------------------------------------------ the picked event

    /// <summary>The filters that the picked event offers: its time, level, source, file and properties.</summary>
    [ObservableProperty]
    private IReadOnlyList<LogChoice> _choices = [];

    /// <summary>For the right button: what else there is to see from the event, and then the filters.</summary>
    [ObservableProperty]
    private IReadOnlyList<LogChoice> _actions = [];

    /// <summary>The list shows everything around the picked event, whatever the filter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNothingShown))]
    [NotifyPropertyChangedFor(nameof(CanShowAround), nameof(IsDetour), nameof(IsResults))]
    private bool _isAround;

    public bool CanShowAround => !IsAround && Selected is not null && !_isPickedElsewhere;

    /// <summary>The picked event is a marked one of a log that isn't open any more.</summary>
    private bool _isPickedElsewhere;

    /// <summary>What the list of events has picked. The other views may pick an event that it doesn't have, which it would drop.</summary>
    public LogEntry? Picked
    {
        get => IsEvents ? Selected : null;
        set
        {
            if (IsEvents)
            {
                Selected = value;
            }
        }
    }

    partial void OnSelectedChanged(LogEntry? value)
    {
        ShowDetails();
        PickMark();
        _isPickedElsewhere = PickedMark is not null && !_all.Exists(e => ReferenceEquals(e, value));
        Choices = value is null ? [] : ChoicesOf(value);
        SameIds = value is null || _isPickedElsewhere ? [] : SameIdsOf(value);
        ShowActions();
        _query = value is null ? null : SqlLog.Of(value);
        OnPropertyChanged(nameof(CanShowAround));
        OnPropertyChanged(nameof(HasPickedException));
        OnPropertyChanged(nameof(HasPickedQuery));
        PickStep();
    }

    private void ShowActions() => Actions = Selected is not { } picked || _isPickedElsewhere ? [] : [.. ActionsOf(picked), .. Choices];

    private LoggedQuery? _query;

    public bool HasPickedException => Selected is { HasException: true };

    public bool HasPickedQuery => _query is not null;

    /// <summary>The exception in the tool that opens its lines in the editor.</summary>
    [RelayCommand]
    private void OpenException()
    {
        if (Selected?.Exception is { Length: > 0 } exception)
        {
            Host.Tools.OpenText("stack-trace", exception);
        }
    }

    /// <summary>The query with its values in it, ready to run.</summary>
    [RelayCommand]
    private void OpenQuery()
    {
        if (_query is { } query)
        {
            Host.Tools.OpenText("sql-formatter", query.Text);
        }
    }

    private IEnumerable<LogChoice> ActionsOf(LogEntry entry)
    {
        yield return new(IsPickedMarked ? "Remove the mark" : "Mark it", () => ToggleMarkCommand.Execute(null));
        if (LogRequests.HasId(entry))
        {
            yield return new("The whole request", ShowRequest);
        }

        if (entry.Timestamp is { } time)
        {
            yield return new("Compare the errors before and after this", () => CompareAt(LogTimeRange.Write(ToMilliseconds(time), entry.IsTimeOnly)));
        }
    }

    /// <summary>In local time, as precise as <see cref="LogTimeRange.Write"/> is.</summary>
    private static DateTime ToMilliseconds(DateTimeOffset time)
    {
        var local = time.ToLocalTime().DateTime;
        return new DateTime(local.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond);
    }

    private List<LogChoice> ChoicesOf(LogEntry entry)
    {
        var choices = new List<LogChoice>();
        if (entry.Timestamp is { } time)
        {
            var local = ToMilliseconds(time);
            choices.Add(new("From here on", () => SetWhen(LogTimeRange.Write(local, entry.IsTimeOnly), To)));
            choices.Add(new("Until here", () => SetWhen(From, LogTimeRange.Write(local, entry.IsTimeOnly) + (local.Millisecond == 0 ? ".000" : string.Empty))));
            choices.Add(new("A minute before and after", () => SetWhen(LogTimeRange.Write(local - s_aroundTime, entry.IsTimeOnly), LogTimeRange.Write(local + s_aroundTime, entry.IsTimeOnly))));
        }

        choices.Add(new($"Only level {entry.Level}", () => Change(() =>
        {
            foreach (var level in Levels)
            {
                level.IsChecked = level.Level == entry.Level;
            }
        })));
        choices.Add(new("Only messages like this one", () => ShowGroup(new LogGroup(LogGroups.KeyOf(entry), 1, entry, entry))));
        if (!string.IsNullOrEmpty(entry.Category))
        {
            choices.Add(new($"Only source {entry.ShortCategory}", () => AddTerm("Category", entry.Category)));
            choices.Add(new($"Without source {entry.ShortCategory}", () => AddTerm("-Category", entry.Category)));
        }

        if (entry.File is not null)
        {
            choices.Add(new($"Only file {entry.File}", () => AddTerm("File", entry.File)));
        }

        // A term is one line with no quotes: other values can't be asked for whole.
        choices.AddRange(entry.Properties
            .Where(p => p.Value.Length is > 0 and <= 200 && p.Key.Length > 0 && !p.Key.StartsWith('-') && !p.Key.Contains('=', StringComparison.Ordinal) && p.Value.AsSpan().IndexOfAny('"', '\r', '\n') < 0)
            .Take(MostChoices)
            .Select(p => new LogChoice($"Only {p.Key} = {(p.Value.Length > 50 ? p.Value[..50] + "…" : p.Value)}", () => AddTerm(p.Key, p.Value))));
        return choices;
    }

    private void AddTerm(string key, string value)
    {
        var term = $"{key}=={value}";
        term = term.Any(char.IsWhiteSpace) ? $"\"{term}\"" : term;
        Change(() =>
        {
            Search = UseRegex ? term : Search.Contains(term, StringComparison.Ordinal) ? Search : $"{Search} {term}".TrimStart();
            UseRegex = false;
        });
    }

    /// <summary>What happened right before and after the picked event, also what the filter hides.</summary>
    [RelayCommand]
    private void ShowAround() => ShowAround(app: null);

    /// <summary>What the list has while it shows what is around an event.</summary>
    [ObservableProperty]
    private string _aroundText = string.Empty;

    /// <param name="app">Only its events, when several logs are open (see <see cref="LogFolder.AppInName"/>).</param>
    private void ShowAround(string? app)
    {
        if (Selected is not { } picked)
        {
            return;
        }

        var files = app is null ? null : _all.Select(e => e.File).OfType<string>().Distinct(StringComparer.Ordinal).Where(f => LogFolder.AppInName(f).Equals(app, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.Ordinal);
        var ordered = LogOrder.Sort(files is null ? _all : _all.FindAll(e => e.File is { } file && files.Contains(file)), LogSort.Time, descending: false);
        var at = 0;
        while (at < ordered.Count && !ReferenceEquals(ordered[at], picked))
        {
            at++;
        }

        if (at == ordered.Count)
        {
            return;
        }

        AroundText = app is null ? "Everything around the picked event, whatever the filter" : $"Around the picked event, only {app}";
        _aroundFrom = IsRequest ? _requestFrom : View;
        View = LogView.Events;
        Request = null;
        IsAround = true;
        var around = ordered.Skip(Math.Max(0, at - AroundEvents)).Take(Math.Min(at, AroundEvents) + 1 + AroundEvents).ToList();
        if (SortBy == LogSort.Time && IsDescending)
        {
            around.Reverse();
        }

        SetEntries(around);
        Selected = picked; // The list drops one that the filter hid, before it has the events around it.
        ShowPicked?.Invoke(this, EventArgs.Empty);
    }

    private LogView _aroundFrom;

    /// <summary>The list is another one: the view scrolls to the picked event, or to the first.</summary>
    public event EventHandler? ShowPicked;

    [RelayCommand]
    private void LeaveAround()
    {
        var from = IsRequest ? _requestFrom : _aroundFrom;
        IsAround = false;
        Request = null;
        View = from;
        Arrange();
        ShowPicked?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void NextError() => GoToError(1);

    [RelayCommand]
    private void PreviousError() => GoToError(-1);

    private void GoToError(int step)
    {
        if (!HasLog)
        {
            return;
        }

        View = LogView.Events;
        var at = -1;
        if (Selected is { } picked)
        {
            for (at = 0; at < Entries.Count && !ReferenceEquals(Entries[at], picked); at++)
            {
            }
        }
        else if (step < 0)
        {
            at = Entries.Count;
        }

        for (var i = at + step; i >= 0 && i < Entries.Count; i += step)
        {
            if (Entries[i].IsBad)
            {
                Selected = Entries[i];
                ShowPicked?.Invoke(this, EventArgs.Empty);
                return;
            }
        }

        Host.Notifier.ShowInfo(step > 0 ? "No more errors further down." : "No more errors further up.");
    }

    // ------------------------------------------------------------ the order

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeTitle), nameof(LevelTitle), nameof(SourceTitle))]
    private LogSort _sortBy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeTitle), nameof(LevelTitle), nameof(SourceTitle))]
    private bool _isDescending;

    public string TimeTitle => Title("TIME", LogSort.Time);

    public string LevelTitle => Title("LEVEL", LogSort.Level);

    public string SourceTitle => Title("SOURCE", LogSort.Source);

    private string Title(string name, LogSort sort) => SortBy != sort ? name : name + (IsDescending ? " ↓" : " ↑");

    /// <summary>Orders by a column; by the same one again, the other way around.</summary>
    [RelayCommand]
    private void Sort(LogSort by)
    {
        (SortBy, IsDescending) = (by, by == SortBy && !IsDescending);
        if (by == LogSort.Time)
        {
            SaveSettings();
        }

        IsAround = false;
        Arrange();
        ShowPicked?.Invoke(this, EventArgs.Empty);
    }

    private void SaveSettings() => Host.Settings.Save(SettingsId, new LogViewerSettings
    {
        OutputTemplate = _savedTemplate,
        NewestFirst = SortBy == LogSort.Time && IsDescending,
        Filters = [.. _saved],
        HidePrivate = HidePrivate,
        PrivateWords = _savedWords,
    }, LogViewerJsonContext.Default.LogViewerSettings);

    // ------------------------------------------------------------ the views

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEvents), nameof(IsRepeated), nameof(IsQueries), nameof(IsRequests), nameof(IsSilences), nameof(IsOverview), nameof(IsDeploy), nameof(IsMarks), nameof(IsList), nameof(HasEventPane), nameof(IsFilterShown), nameof(IsEventList), nameof(HasWhenNote), nameof(IsNothingShown), nameof(Picked))]
    private LogView _view;

    [ObservableProperty]
    private LogTimeline? _timeline;

    [ObservableProperty]
    private IReadOnlyList<LogGroup> _groups = [];

    [ObservableProperty]
    private LogGroup? _selectedGroup;

    /// <summary>The queries of EF Core among the events that fit the filter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueries), nameof(QueriesText))]
    private IReadOnlyList<QueryGroup> _queries = [];

    [ObservableProperty]
    private QueryGroup? _selectedQuery;

    public bool HasQueries => Queries.Count > 0;

    public string QueriesText => !HasQueries ? string.Empty
        : $"{Queries.Sum(q => q.Count):N0} queries, {Queries.Count:N0} different, {Queries.Sum(q => q.TotalMilliseconds):N0} ms in all"
            + (Queries.Count(q => q.IsRepeated) is > 0 and var repeated ? $" · {repeated:N0} repeated many times" : string.Empty);

    partial void OnSelectedQueryChanged(QueryGroup? value)
    {
        if (value is not null)
        {
            Selected = value.Slowest;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProblemsTitle), nameof(HasProblems))]
    private LogOverview? _overview;

    public bool IsEvents
    {
        get => View == LogView.Events;
        set => Choose(value, LogView.Events);
    }

    public bool IsRepeated
    {
        get => View == LogView.Repeated;
        set => Choose(value, LogView.Repeated);
    }

    public bool IsQueries
    {
        get => View == LogView.Queries;
        set => Choose(value, LogView.Queries);
    }

    public bool IsRequests
    {
        get => View == LogView.Requests;
        set => Choose(value, LogView.Requests);
    }

    public bool IsSilences
    {
        get => View == LogView.Silences;
        set => Choose(value, LogView.Silences);
    }

    public bool IsMarks
    {
        get => View == LogView.Marks;
        set => Choose(value, LogView.Marks);
    }

    public bool IsOverview
    {
        get => View == LogView.Overview;
        set => Choose(value, LogView.Overview);
    }

    public bool IsDeploy
    {
        get => View == LogView.Deploy;
        set => Choose(value, LogView.Deploy);
    }

    /// <summary>One of the views with the events in it, which the filter is for.</summary>
    public bool IsList => View is not (LogView.Overview or LogView.Deploy or LogView.Silences or LogView.Marks);

    /// <summary>One of the views with the picked event at its side.</summary>
    public bool HasEventPane => IsList || IsMarks;

    /// <summary>The chart and the counts of what the filter lets through.</summary>
    public bool IsFilterShown => IsList && !IsRequest;

    public bool HasProblems => Overview is { Problems.Count: > 0 };

    public string ProblemsTitle => Overview is not { } overview ? string.Empty
        : overview.Problems.Count == 0 ? "No errors"
        : $"{overview.Problems.Count:N0} different error{(overview.Problems.Count == 1 ? string.Empty : "s")}"
            + (overview.NewProblems > 0 ? $", {overview.NewProblems:N0} only on the last day" : string.Empty);

    private void Choose(bool chosen, LogView view)
    {
        if (chosen)
        {
            View = view;
        }
    }

    partial void OnViewChanged(LogView value)
    {
        if (value != LogView.Events && IsRequest)
        {
            Request = null;
            Arrange();
        }

        ShowView();
    }

    /// <summary>Works out what the open view shows; the others wait until they are looked at.</summary>
    private void ShowView()
    {
        if (View == LogView.Repeated)
        {
            var key = SelectedGroup?.Key;
            Groups = LogGroups.Of(_matches);
            SelectedGroup = Groups.FirstOrDefault(g => g.Key == key);
        }
        else if (View == LogView.Queries)
        {
            var key = SelectedQuery?.Key;
            Queries = LogQueries.Of(_matches);
            SelectedQuery = Queries.FirstOrDefault(q => q.Key == key);
        }
        else if (View == LogView.Overview)
        {
            Overview = LogOverview.Of(_all);
        }
        else if (View == LogView.Deploy)
        {
            ShowDeploy();
        }
        else if (View == LogView.Requests)
        {
            ShowEndpoints(LogEndpoints.Of(_matches));
        }
        else if (View == LogView.Silences)
        {
            ShowSilences();
        }
        else if (View == LogView.Marks)
        {
            PickMark();
        }
    }

    partial void OnSelectedGroupChanged(LogGroup? value)
    {
        if (value is not null)
        {
            Selected = value.Last;
        }
    }

    [RelayCommand]
    private void ShowGroup(LogGroup? group)
    {
        if (group is null)
        {
            return;
        }

        View = LogView.Events;
        (_group, _endpoint) = (group, null);
        Refilter();
    }

    /// <summary>All the events of an error of the overview, which is of the whole log: also those the filter hid.</summary>
    [RelayCommand]
    private void ShowProblem(LogProblem? problem)
    {
        if (problem is not null)
        {
            ClearFilters();
            ShowGroup(problem.Group);
        }
    }

    [RelayCommand]
    private void ShowDay(LogDay? day)
    {
        if (day is not null)
        {
            View = LogView.Events;
            ShowBetween(day.Day, day.Day.AddDays(1));
        }
    }

    [RelayCommand]
    private void ShowHour(LogHour? hour)
    {
        if (hour is not null)
        {
            View = LogView.Events;
            ShowBetween(hour.Start, hour.Start.AddHours(1));
        }
    }

    // ------------------------------------------------------------ several files, and folders

    /// <summary>What is being read, while it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReading))]
    private string _readingText = string.Empty;

    public bool IsReading => ReadingText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolder))]
    private IReadOnlyList<LogDays> _dayChoices = [];

    [ObservableProperty]
    private LogDays? _days;

    public bool IsFolder => DayChoices.Count > 0;

    /// <summary>The times typed are of days of the folder that weren't read: offers to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissingDays), nameof(HasWhenNote))]
    private string _missingDaysText = string.Empty;

    public bool HasMissingDays => MissingDaysText.Length > 0;

    private void LeaveFolder()
    {
        _reading?.Cancel();
        DeployAt = string.Empty; // Of the log that was open.
        _folder = null;
        _folderFiles = [];
        DayChoices = [];
        Days = null;
        FindMissingDays(null);
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (await Host.Dialogs.PickFolderAsync("Open a folder with a log for each day").ConfigureAwait(true) is { } folder)
        {
            await OpenFolderAsync(folder).ConfigureAwait(true);
        }
    }

    /// <summary>Reads the last three days of the folder; <see cref="Days"/> then reads others.</summary>
    internal async Task OpenFolderAsync(string folder)
    {
        IReadOnlyList<LogFile> files;
        try
        {
            files = await Task.Run(() => LogFolder.List(folder)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the folder: " + ex.Message);
            return;
        }

        if (files.Count == 0)
        {
            Host.Notifier.ShowError("No log files in that folder (.log, .txt, .json, .clef, .ndjson, .jsonl).");
            return;
        }

        if (_disposed)
        {
            return;
        }

        DeployAt = string.Empty;
        _folder = folder;
        _folderFiles = files;
        _folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        ShowDayChoices(1);
        await ReadDaysAsync(DayChoices[1], LogView.Overview).ConfigureAwait(true);
    }

    /// <summary>The days there are to pick, with one of them picked, without reading it.</summary>
    private void ShowDayChoices(int picked)
    {
        var newest = _folderFiles[0].Day;
        var choices = new List<LogDays> { new(newest == DateOnly.FromDateTime(DateTime.Today) ? "Today" : "Last day", newest, newest, ToNewest: true) };
        foreach (var days in (int[])[3, 7, LogFolder.MaxDays])
        {
            choices.Add(new($"Last {days} days", newest.AddDays(1 - days), newest, ToNewest: true));
        }

        choices.AddRange(_folderFiles.GroupBy(f => f.Day).Take(100).Select(g => new LogDays(
            $"{g.Key.ToString("ddd yyyy-MM-dd", CultureInfo.InvariantCulture)} · {Sizes.Format(g.Sum(f => f.Size))}", g.Key, g.Key)));
        _quiet = true;
        DayChoices = choices;
        Days = choices[picked];
        _quiet = false;
    }

    /// <summary>The folder open, when new files in it belong to the days picked.</summary>
    private string? RollingFolder => Days is { ToNewest: true } ? _folder : null;

    /// <summary>The app started to write other files in the folder: they are part of the log from now on.</summary>
    private void AddFiles(List<LogFile> added, IReadOnlyList<LogFile> listed)
    {
        _files = [.. _files, .. added];
        _fileCount += added.Count;
        _folderFiles = listed;
        SetFilesNote();
        ShowDayChoices(Math.Max(0, DayChoices.Select((d, i) => (d, i)).FirstOrDefault(c => c.d == Days).i));
    }

    private string? _folder;
    private string _folderName = string.Empty;

    partial void OnDaysChanged(LogDays? value)
    {
        if (value is not null && !_quiet)
        {
            _ = ReadDaysAsync(value);
        }
    }

    private Task ReadDaysAsync(LogDays days, LogView? view = null)
    {
        var files = _folderFiles.Where(f => f.Day >= days.From && f.Day <= days.To).ToList();
        return OpenTogetherAsync(() => files, _folderName, view ?? View);
    }

    private void FindMissingDays(LogTimeRange? range)
    {
        _missing = null;
        if (range is { IsDaily: false } && Days is { } read && (range.From ?? range.To) is not null)
        {
            var from = range.From is { } start ? DateOnly.FromDateTime(start.LocalDateTime) : read.From;
            var to = range.To is { } end ? DateOnly.FromDateTime(end.LocalDateTime.AddTicks(-1)) : read.To;
            if ((from < read.From || to > read.To) && _folderFiles.Any(f => f.Day >= from && f.Day <= to && (f.Day < read.From || f.Day > read.To)))
            {
                from = to.DayNumber - from.DayNumber >= LogFolder.MaxDays ? to.AddDays(1 - LogFolder.MaxDays) : from;
                _missing = new(from == to ? Day(from) : $"{Day(from)} to {Day(to)}", from, to);
            }
        }

        MissingDaysText = _missing is null ? string.Empty : "Read " + _missing.Text;

        static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void ReadMissingDays()
    {
        if (_missing is { } days)
        {
            DayChoices = [.. DayChoices, days];
            Days = days;
        }
    }

    /// <summary>Reads several files as one log, by time.</summary>
    private Task OpenTogetherAsync(Func<IReadOnlyList<LogFile>> list, string source, LogView view = LogView.Events)
    {
        var template = _template;
        return ReadAsync(source, view, cancel =>
        {
            var files = list();
            var set = LogSet.Read(files, template, MaxFile, cancel);
            return new(set.Entries, set.Skipped, set.Logs, files, set.LeftOut == 0 ? string.Empty
                : $" · only the newest {MaxFile / 1024 / 1024} MB: {set.LeftOut:N0} older file{(set.LeftOut == 1 ? " is" : "s are")} not here, or not whole", set.Failed)
            {
                FileCount = set.Files.Count,
            };
        });
    }

    /// <param name="Files">What to read again with another template; empty for one file alone.</param>
    private sealed record OpenedLog(IReadOnlyList<LogEntry> Entries, int Skipped, IReadOnlyList<FollowedLog> Logs, IReadOnlyList<LogFile> Files, string Note, IReadOnlyList<string> Failed)
    {
        public int FileCount { get; init; }
    }

    private int _fileCount;
    private string _sizeNote = string.Empty;

    private void SetFilesNote() => _note = (_files.Count == 0 ? string.Empty : $" · {_fileCount:N0} file{(_fileCount == 1 ? string.Empty : "s")}") + _sizeNote;

    /// <summary>Reads a log away from the UI thread and shows it, unless another one was asked for meanwhile.</summary>
    private async Task ReadAsync(string source, LogView view, Func<CancellationToken, OpenedLog> read)
    {
        _reading?.Cancel();
        using var reading = new CancellationTokenSource();
        _reading = reading;
        StopFollowing();
        if (_all.Count > MostKeptWhileReading)
        {
            // Two logs this big at once take a lot of memory.
            (_logs, _files, _pasted) = ([], [], null);
            Load([], 0, string.Empty, string.Empty);
        }

        ReadingText = $"Reading {source}...";
        try
        {
            var log = await Task.Run(() => read(reading.Token), reading.Token).ConfigureAwait(true);
            if (_disposed || reading.IsCancellationRequested)
            {
                return;
            }

            _pasted = null;
            _logs = log.Logs;
            _files = log.Files;
            _fileCount = log.FileCount;
            _sizeNote = log.Note;
            SetFilesNote();
            _textFormat = _logs.Select(l => l.Format).FirstOrDefault(f => f is not null);
            CanFollow = _logs.Count > 0;
            Follow &= CanFollow;
            Load(log.Entries, log.Skipped, FormatOf(log.Entries), source);
            View = view;
            if (log.Failed.Count > 0)
            {
                Host.Notifier.ShowError($"Couldn't read {log.Failed.Count:N0} of the files: {log.Failed[0]}");
            }
        }
        catch (OperationCanceledException)
        {
            // Another log was opened meanwhile.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError($"Couldn't read {source}: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_reading, reading))
            {
                _reading = null;
                ReadingText = string.Empty;
                StartFollowing(); // The new log, or the one that is still there.
            }
        }
    }

    // ------------------------------------------------------------ out

    private bool IsOpenLog(string path) =>
        _logs.Select(l => l.Path).Concat(_files.Select(f => f.Path)).Any(f => Path.GetFullPath(f).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    /// <summary>Saves the events the list shows, as the log has them.</summary>
    [RelayCommand]
    private async Task SaveShownAsync()
    {
        if (Entries.Count == 0
            || await Host.Dialogs.SaveFileAsync("Save the events shown", Entries[0].IsText ? "events.log" : "events.clef", [new FileFilter("Logs", ["*.log", "*.clef", "*.json", "*.txt"])]).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        if (IsOpenLog(path))
        {
            Host.Notifier.ShowError("That is the log that is open: pick another name, so it isn't lost.");
            return;
        }

        try
        {
            var (lines, note) = await ReadShownAsync().ConfigureAwait(true);
            await File.WriteAllLinesAsync(path, lines, new UTF8Encoding(false)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Saved {lines.Count:N0} events to {path}.{note}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save: " + ex.Message);
        }
    }
}
