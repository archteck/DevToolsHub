using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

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

public sealed partial class JsonLogsViewModel : SmallToolViewModel, IAcceptsFiles
{
    private const long MaxFile = 200L * 1024 * 1024;
    private const long LargeFileTail = 50L * 1024 * 1024;
    private const string EmptySummary = "Open a log file, drop one on the window or paste JSON log lines.";

    private readonly List<LogEntry> _all = [];
    private int _skipped;
    private string _format = string.Empty;
    private string _note = string.Empty;
    private LogTail? _tail;
    private LogEntry? _partialEntry;
    private string _partialText = string.Empty;
    private CancellationTokenSource? _following;

    public JsonLogsViewModel(IToolHost host)
        : base(host)
    {
        Levels = [.. Enum.GetValues<LogLevel>().Select(l => new LevelToggle(this, l))];
    }

    /// <summary>New events arrived while following: the view scrolls to the last one.</summary>
    public event EventHandler? EntriesAppended;

    /// <summary>How often a followed file is read.</summary>
    internal TimeSpan FollowInterval { get; set; } = TimeSpan.FromSeconds(1);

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
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _hasLog;

    /// <summary>True when the log came from a file, which can then be followed as it grows.</summary>
    [ObservableProperty]
    private bool _canFollow;

    /// <summary>Reads what the writer adds to the file, every second, like tail -f.</summary>
    [ObservableProperty]
    private bool _follow;

    public bool IsEmpty => !HasLog && !CanFollow;

    public bool HasSelection => Selected is not null;

    partial void OnSearchChanged(string value) => Refilter();

    partial void OnOnlyExceptionsChanged(bool value) => Refilter();

    partial void OnSelectedChanged(LogEntry? value) => Details = value is null ? string.Empty : JsonLogs.Details(value);

    partial void OnCanFollowChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    partial void OnFollowChanged(bool value)
    {
        StopFollowing();
        if (value && _tail is not null)
        {
            _ = FollowLoopAsync();
        }
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await Host.Dialogs.OpenFileAsync("Open a JSON log file",
            [new FileFilter("Logs", ["*.json", "*.clef", "*.log", "*.txt", "*.ndjson", "*.jsonl"]), new FileFilter("All files", ["*"])]).ConfigureAwait(true);
        if (path is not null)
        {
            await OpenFilesAsync([path]).ConfigureAwait(true);
        }
    }

    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            var tail = new LogTail(paths[0]);
            var length = new FileInfo(paths[0]).Length;

            // Logs are often still being written: the file is opened without locking the writer out.
            // A file too big to open whole shows its last part, the part worth following.
            var read = await Task.Run(() => length > MaxFile ? tail.ReadLast(LargeFileTail) : tail.ReadFromStart()).ConfigureAwait(true);
            StopFollowing();
            _tail = tail;
            _note = length > MaxFile ? $" · last {LargeFileTail / 1024 / 1024} MB of {length / 1024 / 1024:N0} MB" : string.Empty;
            await LoadReadAsync(read, Path.GetFileName(paths[0]), replace: true).ConfigureAwait(true);
            CanFollow = true;
            if (Follow)
            {
                _ = FollowLoopAsync();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        StopFollowing();
        _tail = null;
        CanFollow = false;
        Follow = false;
        _note = string.Empty;
        Load(new JsonLogResult([], 0, string.Empty), string.Empty);
        Summary = EmptySummary;
    }

    [RelayCommand]
    private Task CopyDetailsAsync() => CopyCommand.ExecuteAsync(Details);

    /// <summary>Copies the events the filter shows, as JSON lines.</summary>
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
        Load(JsonLogs.Parse(text), "pasted text");
    }

    private void Load(JsonLogResult result, string source)
    {
        _all.Clear();
        _all.AddRange(result.Entries);
        _skipped = result.SkippedLines;
        _format = result.Format;
        _partialEntry = null;
        _partialText = string.Empty;
        Source = source;
        Refresh();
    }

    /// <summary>Puts the lines of a read in the list: after what is there, or instead of it.</summary>
    private async Task<int> LoadReadAsync(TailRead read, string source, bool replace)
    {
        if (replace)
        {
            _all.Clear();
            _skipped = 0;
            Source = source;
        }
        else if (_partialEntry is not null && _all.Count > 0 && ReferenceEquals(_all[^1], _partialEntry))
        {
            // The unfinished line read last time comes again, whole, in this read.
            _all.RemoveAt(_all.Count - 1);
        }

        // Parsed away from the UI thread into a list of its own. It starts with the last event, so lines that
        // are no JSON (a stack trace) can still join it.
        var seed = _all.Count > 0 ? _all[^1] : null;
        var (parsed, skipped, partial) = await Task.Run(() =>
        {
            var list = seed is null ? new List<LogEntry>() : [seed];
            var skippedLines = JsonLogs.ParseLines(read.Text, read.FirstLine, list);
            LogEntry? partialEntry = null;
            if (read.Partial.Trim().Length > 0)
            {
                var count = list.Count;
                JsonLogs.ParseLines(read.Partial, read.PartialLine, list);
                partialEntry = list.Count > count ? list[^1] : null;
            }

            return (list, skippedLines, partialEntry);
        }).ConfigureAwait(true);

        var before = _all.Count;
        if (seed is not null)
        {
            _all[^1] = parsed[0];
            parsed.RemoveAt(0);
        }

        _all.AddRange(parsed);
        _skipped += skipped;
        _partialEntry = partial;
        _partialText = read.Partial;
        _format = JsonLogs.Describe(_all);
        Refresh();
        return _all.Count - before;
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

    private void Refresh()
    {
        HasLog = _all.Count > 0;
        foreach (var level in Levels)
        {
            level.Count = 0;
        }

        foreach (var entry in _all)
        {
            Levels[(int)entry.Level].Count++;
        }

        VisibleLevels = [.. Levels.Where(l => l.Count > 0)];
        Refilter();
        if (_all.Count == 0 && Source.Length > 0)
        {
            Summary = CanFollow || _tail is not null
                ? "No JSON log events yet." + (Follow ? " Following: new lines show up as they are written." : " Turn on Follow to see them as they are written.")
                : "No JSON log events found. Each line should be one JSON object (Serilog compact or JSON, the JSON console logger, NLog...).";
        }
        else if (_all.Count > 0)
        {
            var first = _all.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).DefaultIfEmpty().Min();
            var last = _all.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).DefaultIfEmpty().Max();
            var span = first == default ? string.Empty : $" · {first.ToLocalTime():yyyy-MM-dd HH:mm:ss} → {last.ToLocalTime():HH:mm:ss}";
            Summary = $"{_all.Count:N0} events · {_format}{span}{_note}" + (_skipped > 0 ? $" · {_skipped:N0} lines skipped" : string.Empty);
        }
    }

    internal void Refilter()
    {
        var levels = Levels.Where(l => l.IsChecked).Select(l => l.Level).ToHashSet();
        var filter = new LogFilter(levels, Search, OnlyExceptions);
        var previous = Selected;
        Entries = [.. _all.Where(e => JsonLogs.Matches(e, filter))];
        Selected = previous is not null && Entries.Contains(previous) ? previous : null;
        OnPropertyChanged(nameof(ShownText));
    }

    public string ShownText => HasLog ? $"{Entries.Count:N0} of {_all.Count:N0} shown" : string.Empty;
}
