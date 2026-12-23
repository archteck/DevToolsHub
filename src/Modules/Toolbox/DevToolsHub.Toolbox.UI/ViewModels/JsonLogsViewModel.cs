using System.Text;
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
    private LogTail? _tail;
    private string? _pasted;
    private TextLogFormat? _textFormat;
    private TextLogFormat? _template;
    private string _savedTemplate = string.Empty;
    private LogEntry? _partialEntry;
    private LogEntry? _beforePartial;
    private string _partialText = string.Empty;
    private CancellationTokenSource? _following;
    private int _load;
    private int _limit;
    private int _dropped;
    private bool _disposed;

    public JsonLogsViewModel(IToolHost host)
        : base(host)
    {
        Levels = [.. Enum.GetValues<LogLevel>().Select(l => new LevelToggle(this, l))];
        var saved = host.Settings.Load(SettingsId, LogViewerJsonContext.Default.LogViewerSettings);
        _outputTemplate = _savedTemplate = saved?.OutputTemplate ?? string.Empty;
        _isDescending = saved?.NewestFirst ?? false;
        if (_outputTemplate.Length > 0)
        {
            _template = TextLogFormat.FromTemplate(_outputTemplate).Format;
        }
    }

    /// <summary>New events arrived while following: the view scrolls to the last one.</summary>
    public event EventHandler? EntriesAppended;

    /// <summary>How often a followed file is read.</summary>
    internal TimeSpan FollowInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Following a log for days must not fill the memory: past this many events (or as many as the file had when it
    /// was opened, if more), the oldest leave the list.
    /// </summary>
    internal int MaxFollowedEvents { get; set; } = 200_000;

    public IReadOnlyList<LevelToggle> Levels { get; }

    [ObservableProperty]
    private IReadOnlyList<LevelToggle> _visibleLevels = [];

    [ObservableProperty]
    private IReadOnlyList<LogEntry> _entries = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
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

    /// <summary>True when the log came from a file, which can then be followed as it grows.</summary>
    [ObservableProperty]
    private bool _canFollow;

    /// <summary>Reads what the writer adds to the file, every second, like tail -f.</summary>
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
        if (value && !_disposed && _tail is not null)
        {
            _ = FollowLoopAsync();
        }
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

        try
        {
            var tail = new LogTail(paths[0]);
            var length = new FileInfo(paths[0]).Length;

            // Logs are often still being written: the file is opened without locking the writer out.
            // A file too big to open whole shows its last part, the part worth following.
            var read = await Task.Run(() => length > MaxFile ? tail.ReadLast(LargeFileTail) : tail.ReadFromStart()).ConfigureAwait(true);
            if (_disposed)
            {
                return;
            }

            StopFollowing();
            _tail = tail;
            _pasted = null;
            _files = [];
            _group = null;
            ReadingText = string.Empty;
            View = LogView.Events;
            _note = length > MaxFile ? $" · last {LargeFileTail / 1024 / 1024} MB of {length / 1024 / 1024:N0} MB" : string.Empty;
            await LoadReadAsync(read, Path.GetFileName(paths[0]), replace: true).ConfigureAwait(true);
            CanFollow = !_disposed;
            if (Follow && !_disposed)
            {
                _ = FollowLoopAsync();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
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
        if (_tail is { } tail)
        {
            await OpenFilesAsync([tail.Path]).ConfigureAwait(true);
        }
        else if (_files.Count > 0)
        {
            var (files, source) = (_files, Source);
            await OpenTogetherAsync(() => files, source).ConfigureAwait(true);
        }
        else if (_pasted is not null)
        {
            LoadPasted(_pasted);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        StopFollowing();
        _tail = null;
        _pasted = null;
        _textFormat = null;
        CanFollow = false;
        Follow = false;
        _note = string.Empty;
        _files = [];
        LeaveFolder();
        View = LogView.Events;
        ClearFilters();
        Load(new JsonLogResult([], 0, string.Empty), string.Empty);
        Summary = EmptySummary;
    }

    [RelayCommand]
    private Task CopyDetailsAsync() => CopyCommand.ExecuteAsync(Details);

    /// <summary>Copies the events the filter shows, as the log has them.</summary>
    [RelayCommand]
    private Task CopyShownAsync() => CopyCommand.ExecuteAsync(string.Join('\n', Entries.Select(e => e.Raw)));

    protected override string? Example => ToolExamples.JsonLogs;

    protected override void OnPaste(string text)
    {
        StopFollowing();
        _tail = null;
        CanFollow = false;
        Follow = false;
        _note = string.Empty;
        _files = [];
        LeaveFolder();
        View = LogView.Events;
        LoadPasted(text);
    }

    private void LoadPasted(string text)
    {
        _pasted = text;
        _textFormat = TextLogFormat.Choose(text, _template);
        Load(JsonLogs.Parse(text, _textFormat), "pasted text");
    }

    private void Load(JsonLogResult result, string source)
    {
        _load++;
        ReadingText = string.Empty;
        _group = null;
        _dropped = 0;
        _all.Clear();
        _all.AddRange(result.Entries);
        _skipped = result.SkippedLines;
        _format = result.Format;
        _partialEntry = null;
        _beforePartial = null;
        _partialText = string.Empty;
        Source = source;
        Refresh();
    }

    /// <summary>Puts the lines of a read in the list: after what is there, or instead of it.</summary>
    private async Task<int> LoadReadAsync(TailRead read, string source, bool replace)
    {
        // What is shown and may change: the last event can get more lines, and an unfinished one is taken back.
        List<LogEntry> tail = replace ? [] : [.. _all.TakeLast(2)];
        if (replace)
        {
            _load++;
            _dropped = 0;
            _all.Clear();
            _skipped = 0;
            _textFormat = null;
            Source = source;
        }
        else if (_partialEntry is not null && _all.Count > 0 && ReferenceEquals(_all[^1], _partialEntry))
        {
            // The unfinished line read last time comes again, whole, in this read: take it back.
            _all.RemoveAt(_all.Count - 1);
            if (_beforePartial is not null)
            {
                _all.Add(_beforePartial);
            }
        }

        var load = _load;

        // Parsed away from the UI thread into a list of its own. It starts with the last event, so lines that
        // are no JSON (a stack trace) can still join it.
        var seed = _all.Count > 0 ? _all[^1] : null;
        var (known, template) = (_textFormat, _template);
        var (parsed, skipped, partial, beforePartial, format) = await Task.Run(() =>
        {
            var list = seed is null ? new List<LogEntry>() : [seed];
            var textFormat = known ?? (seed is null ? TextLogFormat.Choose(read.Text.Length > 0 ? read.Text : read.Partial, template) : null);
            var skippedLines = Parse(read.Text, read.FirstLine);
            LogEntry? partialEntry = null;
            LogEntry? before = null;
            if (read.Partial.Trim().Length > 0)
            {
                // A line of its own, or more of the last event (then that event is kept as it was, to go back to).
                var count = list.Count;
                before = count > 0 ? list[^1] : null;
                Parse(read.Partial, read.PartialLine);
                partialEntry = list.Count > 0 ? list[^1] : null;
                before = list.Count > count ? null : before;
            }

            return (list, skippedLines, partialEntry, before, textFormat);

            int Parse(string text, int firstLine) => textFormat is null
                ? JsonLogs.ParseLines(text, firstLine, list)
                : TextLogs.ParseLines(text, firstLine, list, textFormat);
        }).ConfigureAwait(true);
        if (load != _load)
        {
            // Another log was opened, or this one closed, while these lines were read.
            return 0;
        }

        _textFormat = format;

        var before = _all.Count;
        if (seed is not null)
        {
            _all[^1] = parsed[0];
            parsed.RemoveAt(0);
        }

        _all.AddRange(parsed);
        _skipped += skipped;
        _partialEntry = partial;
        _beforePartial = beforePartial;
        _partialText = read.Partial;
        _format = JsonLogs.Describe(_all);
        var added = _all.Count - before;
        if (replace)
        {
            _limit = Math.Max(MaxFollowedEvents, _all.Count);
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
            Refresh(tail, Math.Max(0, before - 1));
        }

        return added;
    }

    /// <summary>Reads what was added to the followed file; returns how many events came in.</summary>
    internal async Task<int> PollAsync()
    {
        if (_tail is not { } tail)
        {
            return 0;
        }

        TailRead read;
        try
        {
            read = await Task.Run(() => tail.ReadNew(includePartial: true)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        if (!ReferenceEquals(tail, _tail))
        {
            return 0;
        }

        switch (read.Change)
        {
            case TailChange.Restarted:
                _note = string.Empty;
                var again = await Task.Run(() => tail.ReadFromStart(MaxFile)).ConfigureAwait(true);
                if (!ReferenceEquals(tail, _tail))
                {
                    return 0;
                }

                var count = await LoadReadAsync(again, Source, replace: true).ConfigureAwait(true);
                Host.Notifier.ShowInfo($"{Source} started over (truncated or replaced): read again.");
                EntriesAppended?.Invoke(this, EventArgs.Empty);
                return count;
            case TailChange.Appended when read.Text.Length > 0 || read.Partial != _partialText:
                var added = await LoadReadAsync(read, Source, replace: false).ConfigureAwait(true);
                EntriesAppended?.Invoke(this, EventArgs.Empty);
                return added;
            default:
                return 0;
        }
    }

    private async Task FollowLoopAsync()
    {
        StopFollowing();
        var cancel = new CancellationTokenSource();
        _following = cancel;
        try
        {
            using var timer = new PeriodicTimer(FollowInterval);
            await PollAsync().ConfigureAwait(true);
            while (await timer.WaitForNextTickAsync(cancel.Token).ConfigureAwait(true))
            {
                await PollAsync().ConfigureAwait(true);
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
        _load++;
        StopFollowing();
        _tail = null;
        _pasted = null;
        _files = [];
        _reading?.Cancel();
        _all.Clear();
        _matches = [];
        Entries = [];
        Groups = [];
        Queries = [];
        Overview = null;
        Timeline = null;
        Selected = null;
    }

    /// <summary>
    /// Shows the list again. After following read more, <paramref name="tail"/> has the old events that may have
    /// changed and <paramref name="from"/> is where the new ones start: only those are filtered.
    /// </summary>
    private void Refresh(IReadOnlyList<LogEntry>? tail = null, int from = 0)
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
            Summary = CanFollow || _tail is not null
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
        var filter = CurrentFilter();
        Show(JsonLogs.Filter(_all, filter));
        if (!keepAround)
        {
            ShowPicked?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The list as it was, without <paramref name="tail"/>, and then the events from <paramref name="from"/> on that fit the filter.</summary>
    private void AppendFiltered(IReadOnlyList<LogEntry> tail, int from)
    {
        var keep = _matches.Count;
        while (keep > 0 && tail.Any(e => ReferenceEquals(e, _matches[keep - 1])))
        {
            keep--;
        }

        // Of the old last events, the ones still in the log come back from it.
        var start = Math.Min(from, _all.Count);
        while (start > 0 && tail.Any(e => ReferenceEquals(e, _all[start - 1])))
        {
            start--;
        }

        var filter = CurrentFilter();
        Show([.. _matches.Take(keep), .. _all.Skip(start).Where(e => JsonLogs.Matches(e, filter))]);
    }

    private LogFilter CurrentFilter() => new(Levels.Where(l => l.IsChecked).Select(l => l.Level).ToHashSet(), UseRegex ? string.Empty : Search, OnlyExceptions)
    {
        When = _range,
        Pattern = _pattern,
        Group = _group?.Key,
    };

    private void Show(List<LogEntry> matches)
    {
        _matches = matches;
        if (!IsAround)
        {
            Arrange();
        }

        Timeline = LogTimeline.Of(matches);
        ShowView();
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
        var previous = Selected;
        Entries = entries;
        Selected = previous is not null && entries.Any(e => ReferenceEquals(e, previous)) ? previous : null;
    }

    public string ShownText => HasLog ? $"{_matches.Count:N0} of {_all.Count:N0} shown" : string.Empty;
}
