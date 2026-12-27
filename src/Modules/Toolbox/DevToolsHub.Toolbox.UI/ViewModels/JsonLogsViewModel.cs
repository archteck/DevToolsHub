using System.Diagnostics;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>What the log viewer remembers.</summary>
public sealed class LogViewerSettings
{
    public string OutputTemplate { get; set; } = string.Empty;

    public bool NewestFirst { get; set; }

    public List<SavedLogFilter>? Filters { get; set; }

    public bool HidePrivate { get; set; }

    public string PrivateWords { get; set; } = string.Empty;
}

[JsonSerializable(typeof(LogViewerSettings))]
internal sealed partial class LogViewerJsonContext : JsonSerializerContext;

/// <summary>A level the list can show or hide, with how many events have it.</summary>
public sealed partial class LevelToggle(JsonLogsViewModel owner, LogLevel level) : ObservableObject
{
    public LogLevel Level { get; } = level;

    public string Name => Level == LogLevel.Information ? "Info" : Level.ToString();

    public string Tone => Level switch
    {
        LogLevel.Error or LogLevel.Fatal => "bad",
        LogLevel.Warning => "warn",
        LogLevel.Information => "info",
        _ => string.Empty,
    };

    [ObservableProperty]
    private bool _isChecked = true;

    [ObservableProperty]
    private int _count;

    public string Label => $"{Name}  {Count:N0}";

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(Label));

    partial void OnIsCheckedChanged(bool value) => owner.Refilter();
}

public sealed partial class JsonLogsViewModel : SmallToolViewModel, IDisposable, IAcceptsFiles
{
    private const long MaxFile = 200L * 1024 * 1024;
    private const long LargeFileTail = 50L * 1024 * 1024;
    private const string EmptySummary = "Open a log file, drop one on the window or paste log lines.";
    private const string SettingsId = "json-logs";

    private readonly List<LogEntry> _all = [];
    private int _skipped;
    private string _format = string.Empty;
    private string _note = string.Empty;
    private IReadOnlyList<FollowedLog> _logs = [];
    private string? _pasted;
    private TextLogFormat? _textFormat;
    private TextLogFormat? _template;
    private string _savedTemplate = string.Empty;
    private Dictionary<LogEntry, LogEntry> _grown = [];
    private CancellationTokenSource? _following;
    private bool _isPolling;
    private int _limit;
    private int _dropped;
    private bool _disposed;

    public JsonLogsViewModel(IToolHost host)
        : base(host)
    {
        Levels = [.. Enum.GetValues<LogLevel>().Select(l => new LevelToggle(this, l))];
        var saved = host.Settings.Load(SettingsId, LogViewerJsonContext.Default.LogViewerSettings);
        _silencesFrom = LeastSilences[0];
        _outputTemplate = _savedTemplate = saved?.OutputTemplate ?? string.Empty;
        _isDescending = saved?.NewestFirst ?? false;
        _saved = saved?.Filters ?? [];
        _hidePrivate = saved?.HidePrivate ?? false;
        _privateWords = _savedWords = saved?.PrivateWords ?? string.Empty;
        ShowSavedFilters();
        if (_outputTemplate.Length > 0)
        {
            _template = TextLogFormat.FromTemplate(_outputTemplate).Format;
        }
    }

    /// <summary>New events arrived while following: the view scrolls to the last one.</summary>
    public event EventHandler? EntriesAppended;

    /// <summary>How often the followed files are read.</summary>
    internal TimeSpan FollowInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Following a log for days must not fill the memory: past this many events (or this many more
    /// than a bigger log had when it was opened), the oldest leave the list.
    /// </summary>
    internal int MaxFollowedEvents { get; set; } = 200_000;

    /// <summary>A log that is already bigger keeps all its events, with room for as many new ones.</summary>
    private int LimitFor(int events) => events < MaxFollowedEvents ? MaxFollowedEvents : events + MaxFollowedEvents;

    public IReadOnlyList<LevelToggle> Levels { get; }

    [ObservableProperty]
    private IReadOnlyList<LevelToggle> _visibleLevels = [];

    [ObservableProperty]
    private IReadOnlyList<LogEntry> _entries = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(CanShowRequest), nameof(Picked))]
    private LogEntry? _selected;

    [ObservableProperty]
    private string _details = string.Empty;

    [ObservableProperty]
    private string _search = string.Empty;

    [ObservableProperty]
    private bool _onlyExceptions;

    [ObservableProperty]
    private string _summary = EmptySummary;

    [ObservableProperty]
    private string _source = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsTemplateShown), nameof(CanOpenTemplate))]
    private bool _hasLog;

    /// <summary>True when the log came from files, which can then be followed as they grow.</summary>
    [ObservableProperty]
    private bool _canFollow;

    /// <summary>Reads what is added to the files, every second, like tail -f.</summary>
    [ObservableProperty]
    private bool _follow;

    /// <summary>The Serilog outputTemplate of the app's text logs; empty to work the format out from the lines.</summary>
    [ObservableProperty]
    private string _outputTemplate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTemplateNote))]
    private string _templateNote = string.Empty;

    /// <summary>The template only matters to a text log, or when nothing could be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemplateShown), nameof(CanOpenTemplate))]
    private bool _showTemplate;

    /// <summary>The user asked for the template; it takes the room of two events otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTemplateShown))]
    private bool _isTemplateOpen;

    /// <summary>A log that couldn't be read asks for it by itself.</summary>
    public bool IsTemplateShown => ShowTemplate && (IsTemplateOpen || !HasLog);

    public bool CanOpenTemplate => ShowTemplate && HasLog;

    public bool HasTemplateNote => TemplateNote.Length > 0;

    public bool IsEmpty => !HasLog && !CanFollow;

    public bool HasSelection => Selected is not null;


    partial void OnCanFollowChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    partial void OnFollowChanged(bool value)
    {
        StopFollowing();
        StartFollowing();
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        var paths = await Host.Dialogs.OpenFilesAsync("Open a log file, or several to read them as one",
            [new FileFilter("Logs", ["*.json", "*.clef", "*.log", "*.txt", "*.ndjson", "*.jsonl"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (paths.Count > 0)
        {
            await OpenFilesAsync(paths).ConfigureAwait(true);
        }
    }

    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        if (paths.Count == 1 && Directory.Exists(paths[0]))
        {
            await OpenFolderAsync(paths[0]).ConfigureAwait(true);
            return;
        }

        LeaveFolder();
        if (paths.Count > 1)
        {
            await OpenTogetherAsync(() => [.. paths.Distinct(StringComparer.Ordinal).Select(LogFolder.Of)], $"{paths.Count:N0} files").ConfigureAwait(true);
            return;
        }

        var path = paths[0];
        var template = _template;
        await ReadAsync(Path.GetFileName(path), LogView.Events, cancel =>
        {
            // Logs are often still being written: the file is opened without locking the writer out.
            // A file too big to open whole shows its last part, the part worth following.
            var length = new FileInfo(path).Length;
            var log = new FollowedLog(path, template);
            var read = log.Read(length > MaxFile ? LargeFileTail : long.MaxValue, cancel);
            return new(read.Added, read.Skipped, [log], [], length > MaxFile ? $" · last {LargeFileTail / 1024 / 1024} MB of {length / 1024 / 1024:N0} MB" : string.Empty, []);
        }).ConfigureAwait(true);
    }

    /// <summary>Remembers the template and reads the log again with it.</summary>
    [RelayCommand]
    private async Task ApplyTemplateAsync()
    {
        var text = OutputTemplate.Trim();
        var (format, error) = text.Length == 0 ? (null, null) : TextLogFormat.FromTemplate(text);
        if (error is not null)
        {
            TemplateNote = error;
            return;
        }

        _template = format;
        _savedTemplate = text;
        SaveSettings();
        if (_files.Count > 0)
        {
            var (files, source) = (_files, Source);
            await OpenTogetherAsync(() => [.. files.Select(f => LogFolder.Of(f.Path))], source).ConfigureAwait(true);
        }
        else if (_logs.Count > 0)
        {
            await OpenFilesAsync([_logs[0].Path]).ConfigureAwait(true);
        }
        else if (_pasted is not null)
        {
            LoadPasted(_pasted);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        LeaveFiles();
        _textFormat = null;
        View = LogView.Events;
        ClearFilters();
        Load([], 0, string.Empty, string.Empty);
        Summary = EmptySummary;
    }

    [RelayCommand]
    private Task CopyDetailsAsync() => CopyCommand.ExecuteAsync(Details);

    /// <summary>Copies the events the filter shows, as the log has them or without what is private.</summary>
    [RelayCommand]
    private async Task CopyShownAsync()
    {
        if (Entries.Count == 0)
        {
            return;
        }

        var (lines, note) = await ReadShownAsync().ConfigureAwait(true);
        await Host.Clipboard.SetTextAsync(string.Join('\n', lines)).ConfigureAwait(true);
        Host.Notifier.ShowInfo($"Copied {lines.Count:N0} event{(lines.Count == 1 ? string.Empty : "s")}.{note}");
    }

    protected override string? Example => ToolExamples.JsonLogs;

    protected override void OnPaste(string text)
    {
        LeaveFiles();
        View = LogView.Events;
        LoadPasted(text);
    }

    private void LeaveFiles()
    {
        LeaveFolder();
        Follow = false;
        CanFollow = false;
        _logs = [];
        _files = [];
        _pasted = null;
        _note = string.Empty;
    }

    private void LoadPasted(string text)
    {
        _pasted = text;
        _textFormat = TextLogFormat.Choose(text, _template);
        var (entries, skipped, format) = JsonLogs.Parse(text, _textFormat);
        Load(entries, skipped, format, "pasted text");
    }

    private void Load(IReadOnlyList<LogEntry> entries, int skipped, string format, string source)
    {
        KeepMarks();
        (_group, _endpoint) = (null, null);
        _dropped = 0;
        _all.Clear();
        _all.AddRange(entries);
        FindMarks();
        _all.TrimExcess(); // An empty one gives back the room of a big log.
        _limit = LimitFor(_all.Count);
        _skipped = skipped;
        _format = format;
        Source = source;
        Refresh();
    }

    /// <summary>Reads what was added to the followed files; returns how many events came in.</summary>
    internal async Task<int> PollAsync()
    {
        if (_logs.Count == 0 || _isPolling)
        {
            return 0;
        }

        var (logs, folder, newest) = (_logs, RollingFolder, Days?.To);
        var known = folder is null ? null : _folderFiles.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var template = _template;
        List<(FollowedLog Log, LogUpdate Update)> read = [];
        IReadOnlyList<LogFile> listed = [];
        List<LogFile> added = [];
        _isPolling = true;
        try
        {
            await Task.Run(() =>
            {
                foreach (var log in logs)
                {
                    Read(log, () => log.Poll(MaxFile));
                }

                // After midnight, or when the file got too big, the app goes on in another one.
                if (folder is not null)
                {
                    Try(() => listed = LogFolder.List(folder));
                    foreach (var file in listed.Where(f => f.Day >= newest && !known!.Contains(f.Path)))
                    {
                        var log = new FollowedLog(file.Path, template) { Name = Path.GetFileName(file.Path), Day = file.IsDayInName ? file.Day : null };
                        if (Read(log, () => log.Read(MaxFile)))
                        {
                            added.Add(file);
                        }
                    }
                }
            }).ConfigureAwait(true);
        }
        finally
        {
            _isPolling = false;
        }

        // Another log was opened, or this one closed, while these lines were read.
        if (!ReferenceEquals(logs, _logs) || _disposed)
        {
            return 0;
        }

        if (added.Count > 0)
        {
            _logs = [.. _logs, .. read.Select(r => r.Log).Except(_logs)];
            AddFiles(added, listed);
        }

        return read.Count == 0 ? 0 : Apply(read);

        bool Read(FollowedLog log, Func<LogUpdate> update) => Try(() =>
        {
            if (update() is { Change: TailChange.Appended or TailChange.Restarted } changed)
            {
                read.Add((log, changed));
            }
        });

        // A file that can't be read now may be the next time.
        static bool Try(Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Puts what was read in the list; returns how many events more there are.</summary>
    private int Apply(List<(FollowedLog Log, LogUpdate Update)> read)
    {
        var before = _all.Count + _dropped;
        foreach (var (log, _) in read.Where(r => r.Update.Change == TailChange.Restarted))
        {
            if (_logs.Count == 1)
            {
                before = 0;
                _all.Clear();
                _skipped = 0;
                _dropped = 0;
                _note = string.Empty;
            }
            else
            {
                before -= _all.RemoveAll(e => e.File == log.Name);
            }

            Host.Notifier.ShowInfo($"{Path.GetFileName(log.Path)} started over (truncated or replaced): read again.");
        }

        var removed = new HashSet<LogEntry>(read.SelectMany(r => r.Update.Removed), ReferenceEqualityComparer.Instance);
        List<LogEntry> added = [.. read.SelectMany(r => r.Update.Added)];
        _scrubber?.LearnNames(added);
        var from = _all.Count;
        IReadOnlyCollection<LogEntry> tail = removed;
        if (_logs.Count == 1)
        {
            // One file stays in the order it is written in.
            while (from > 0 && removed.Contains(_all[from - 1]))
            {
                from--;
            }

            _all.RemoveRange(from, _all.Count - from);
            _all.AddRange(added);
        }
        else
        {
            (from, tail) = LogOrder.Merge(_all, removed, added);
        }

        _skipped += read.Sum(r => r.Update.Skipped);
        _textFormat = _logs.Select(l => l.Format).FirstOrDefault(f => f is not null);
        _format = FormatOf(_all);
        _grown = new(ReferenceEqualityComparer.Instance);
        foreach (var (_, update) in read)
        {
            // The picked event stays picked when it gets more lines.
            if (update.Removed.Count > 0 && update.Added.Count > 0 && update.Removed[0].Line == update.Added[0].Line)
            {
                _grown[update.Removed[0]] = update.Added[0];
            }
        }

        GrowMarks();
        if (read.Exists(r => r.Update.Change == TailChange.Restarted))
        {
            _limit = LimitFor(_all.Count);
            Refresh();
        }
        else if (_all.Count > _limit)
        {
            // A tenth more than needed, so this doesn't happen again at every read.
            var drop = _all.Count - _limit + (_limit / 10);
            _all.RemoveRange(0, drop);
            _dropped += drop;
            Refresh();
        }
        else
        {
            Refresh(tail, from);
        }

        _grown = [];
        EntriesAppended?.Invoke(this, EventArgs.Empty);
        return _all.Count + _dropped - before;
    }

    private string FormatOf(IReadOnlyList<LogEntry> entries) => _logs.Count > 1 && _textFormat is not null ? "text logs" : JsonLogs.Describe(entries);

    private void StartFollowing()
    {
        if (Follow && !_disposed && _following is null && _logs.Count > 0)
        {
            _ = FollowLoopAsync();
        }
    }

    private async Task FollowLoopAsync()
    {
        var cancel = new CancellationTokenSource();
        _following = cancel;
        try
        {
            while (true)
            {
                var watch = Stopwatch.StartNew();
                await PollAsync().ConfigureAwait(true);

                // With a million events each look takes a while: the app has to have time for the rest.
                var pause = watch.Elapsed * 5;
                await Task.Delay(pause > FollowInterval ? pause : FollowInterval, cancel.Token).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Following stopped.
        }
        finally
        {
            if (ReferenceEquals(_following, cancel))
            {
                _following = null;
            }

            cancel.Dispose();
        }
    }

    private void StopFollowing()
    {
        try
        {
            _following?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already stopped.
        }

        _following = null;
    }

    /// <summary>The tool was closed: nothing reads the file any more, and the events can go.</summary>
    public void Dispose()
    {
        _disposed = true;
        StopFollowing();
        _logs = [];
        _pasted = null;
        _files = [];
        _reading?.Cancel();
        _scrubber = null;
        _all.Clear();
        _matches = [];
        Entries = [];
        Groups = [];
        Queries = [];
        Overview = null;
        Timeline = null;
        Request = null;
        SelectedStep = null;
        Endpoints = [];
        Silences = null;
        SelectedSilence = null;
        SetMarks([]);
        Comparison = null;
        WholeTimeline = null;
        Selected = null;
    }

    /// <summary>
    /// Shows the list again. After following read more, <paramref name="tail"/> has the old events that were from
    /// <paramref name="from"/> on, where the list is another one: only those are filtered.
    /// </summary>
    private void Refresh(IReadOnlyCollection<LogEntry>? tail = null, int from = 0)
    {
        HasLog = _all.Count > 0;

        // Counted first and shown once: this runs every second while following, over every event.
        var counts = new int[Levels.Count];
        DateTimeOffset? first = null;
        DateTimeOffset? last = null;
        foreach (var entry in _all)
        {
            counts[(int)entry.Level]++;
            if (entry.Timestamp is { } time)
            {
                first = first is null || time < first ? time : first;
                last = last is null || time > last ? time : last;
            }
        }

        for (var i = 0; i < counts.Length; i++)
        {
            Levels[i].Count = counts[i];
        }

        _first = first;
        _last = last;
        var visible = Levels.Where(l => l.Count > 0).ToList();
        if (!visible.SequenceEqual(VisibleLevels))
        {
            VisibleLevels = visible;
        }

        // "-15m" counts from the newest event, which may be a new one.
        if (ReadRange() || tail is null)
        {
            Refilter(keepAround: tail is not null);
        }
        else
        {
            AppendFiltered(tail, from);
        }

        ShowTemplate = _textFormat is not null || (_all.Count == 0 && Source.Length > 0);
        TemplateNote = _textFormat switch
        {
            { IsTemplate: true } => "Read with your template.",
            not null when _template is not null => "No line fits your template: read by what the lines look like.",
            _ => string.Empty,
        };
        if (_all.Count == 0 && Source.Length > 0)
        {
            Summary = CanFollow
                ? "No log events yet." + (Follow ? " Following: new lines show up as they are written." : " Turn on Follow to see them as they are written.")
                : "No log events found. JSON logs have one object per line; in a text log each event starts with its time.";
        }
        else if (_all.Count > 0)
        {
            var span = first is null || last is null ? string.Empty
                : _all[0].IsTimeOnly ? $" · {first.Value.ToLocalTime():HH:mm:ss} → {last.Value.ToLocalTime():HH:mm:ss}"
                : first.Value.ToLocalTime().Date == last.Value.ToLocalTime().Date ? $" · {first.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss} → {last.Value.ToLocalTime():HH:mm:ss}"
                : $" · {first.Value.ToLocalTime():yyyy-MM-dd HH:mm} → {last.Value.ToLocalTime():yyyy-MM-dd HH:mm}";
            Summary = $"{_all.Count:N0} events · {_format}{span}{_note}" + (_dropped > 0 ? $" · the oldest {_dropped:N0} left the list" : string.Empty) + (_skipped > 0 ? $" · {_skipped:N0} lines skipped" : string.Empty);
        }
    }

    internal void Refilter(bool keepAround = false)
    {
        if (_quiet)
        {
            return;
        }

        IsAround &= keepAround;
        Request = keepAround ? Request : null;
        var filter = CurrentFilter();
        Show(JsonLogs.Filter(_all, filter));
        if (!keepAround)
        {
            ShowPicked?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The list as it was, without <paramref name="tail"/>, and then the events from <paramref name="from"/> on that fit the filter.</summary>
    private void AppendFiltered(IReadOnlyCollection<LogEntry> tail, int from)
    {
        var old = tail as IReadOnlySet<LogEntry> ?? new HashSet<LogEntry>(tail, ReferenceEqualityComparer.Instance);
        var keep = _matches.Count;
        while (keep > 0 && old.Contains(_matches[keep - 1]))
        {
            keep--;
        }

        var filter = CurrentFilter();
        Show([.. _matches.Take(keep), .. _all.Skip(from).Where(e => JsonLogs.Matches(e, filter))]);
    }

    private LogFilter CurrentFilter() => new(Levels.Where(l => l.IsChecked).Select(l => l.Level).ToHashSet(), UseRegex ? string.Empty : Search, OnlyExceptions)
    {
        When = _range,
        Pattern = _pattern,
        Group = _group?.Key,
        Endpoint = _endpoint,
    };

    private void Show(List<LogEntry> matches)
    {
        _matches = matches;
        if (IsRequest)
        {
            ReadRequest();
        }
        else if (!IsAround)
        {
            Arrange();
        }

        Timeline = LogTimeline.Of(matches);
        ShowView();
        ShowSavedFilters();
        OnPropertyChanged(nameof(ShownText));
        OnPropertyChanged(nameof(HasFilter));
        OnPropertyChanged(nameof(GroupText));
        OnPropertyChanged(nameof(HasGroup));
        OnPropertyChanged(nameof(IsNothingShown));
    }

    /// <summary>Puts the events that fit the filter in the list, in the order chosen.</summary>
    private void Arrange() => SetEntries(LogOrder.Sort(_matches, SortBy, IsDescending));

    private void SetEntries(IReadOnlyList<LogEntry> entries)
    {
        var previous = Selected is { } picked && _grown.TryGetValue(picked, out var grown) ? grown : Selected;
        Entries = entries;
        Selected = previous is not null && (entries.Any(e => ReferenceEquals(e, previous)) || (IsMarks && Marked.Contains(previous))) ? previous : null;
    }

    public string ShownText => HasLog ? $"{_matches.Count:N0} of {_all.Count:N0} shown" : string.Empty;
}
