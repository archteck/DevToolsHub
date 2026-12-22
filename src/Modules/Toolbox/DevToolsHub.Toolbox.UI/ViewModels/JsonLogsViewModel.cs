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

public sealed partial class JsonLogsViewModel : SmallToolViewModel, IAcceptsFiles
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
    private LogEntry? _partialEntry;
    private LogEntry? _beforePartial;
    private string _partialText = string.Empty;
    private CancellationTokenSource? _following;

    public JsonLogsViewModel(IToolHost host)
        : base(host)
    {
        Levels = [.. Enum.GetValues<LogLevel>().Select(l => new LevelToggle(this, l))];
        var saved = host.Settings.Load(SettingsId, LogViewerJsonContext.Default.LogViewerSettings);
        _outputTemplate = saved?.OutputTemplate ?? string.Empty;
        if (_outputTemplate.Length > 0)
        {
            _template = TextLogFormat.FromTemplate(_outputTemplate).Format;
        }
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

    /// <summary>The Serilog outputTemplate of the app's text logs; empty to work the format out from the lines.</summary>
    [ObservableProperty]
    private string _outputTemplate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTemplateNote))]
    private string _templateNote = string.Empty;

    /// <summary>The template only matters to a text log, or when nothing could be read.</summary>
    [ObservableProperty]
    private bool _showTemplate;

    public bool HasTemplateNote => TemplateNote.Length > 0;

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
        var path = await Host.Dialogs.OpenFileAsync("Open a log file",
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
            _pasted = null;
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
        Host.Settings.Save(SettingsId, new LogViewerSettings { OutputTemplate = text }, LogViewerJsonContext.Default.LogViewerSettings);
        if (_tail is { } tail)
        {
            await OpenFilesAsync([tail.Path]).ConfigureAwait(true);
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
        if (replace)
        {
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
            var first = _all.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).DefaultIfEmpty().Min();
            var last = _all.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).DefaultIfEmpty().Max();
            var span = first == default ? string.Empty
                : _all[0].IsTimeOnly ? $" · {first.ToLocalTime():HH:mm:ss} → {last.ToLocalTime():HH:mm:ss}"
                : $" · {first.ToLocalTime():yyyy-MM-dd HH:mm:ss} → {last.ToLocalTime():HH:mm:ss}";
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
