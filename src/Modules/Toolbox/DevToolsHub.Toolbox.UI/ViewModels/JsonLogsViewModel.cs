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
    private IReadOnlyList<LogEntry> _all = [];

    public JsonLogsViewModel(IToolHost host)
        : base(host)
    {
        Levels = [.. Enum.GetValues<LogLevel>().Select(l => new LevelToggle(this, l))];
    }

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
    private string _summary = "Open a log file, drop one on the window or paste JSON log lines.";

    [ObservableProperty]
    private string _source = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _hasLog;

    public bool IsEmpty => !HasLog;

    public bool HasSelection => Selected is not null;

    partial void OnSearchChanged(string value) => Refilter();

    partial void OnOnlyExceptionsChanged(bool value) => Refilter();

    partial void OnSelectedChanged(LogEntry? value) => Details = value is null ? string.Empty : JsonLogs.Details(value);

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
            var info = new FileInfo(paths[0]);
            if (info.Length > MaxFile)
            {
                Host.Notifier.ShowError($"The file has {info.Length / 1024 / 1024:N0} MB; up to {MaxFile / 1024 / 1024} MB can be opened.");
                return;
            }

            // Logs are often still being written: open without locking the writer out.
            await using var stream = new FileStream(paths[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = await reader.ReadToEndAsync().ConfigureAwait(true);
            var result = await Task.Run(() => JsonLogs.Parse(text)).ConfigureAwait(true);
            Load(result, Path.GetFileName(paths[0]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the file: " + ex.Message);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        Load(new JsonLogResult([], 0, string.Empty), string.Empty);
        Summary = "Open a log file, drop one on the window or paste JSON log lines.";
    }

    [RelayCommand]
    private Task CopyDetailsAsync() => CopyCommand.ExecuteAsync(Details);

    /// <summary>Copies the events the filter shows, as JSON lines.</summary>
    [RelayCommand]
    private Task CopyShownAsync() => CopyCommand.ExecuteAsync(string.Join('\n', Entries.Select(e => e.Raw)));

    protected override string? Example => ToolExamples.JsonLogs;

    protected override void OnPaste(string text) => Load(JsonLogs.Parse(text), "pasted text");

    private void Load(JsonLogResult result, string source)
    {
        _all = result.Entries;
        Source = source;
        HasLog = _all.Count > 0;
        foreach (var level in Levels)
        {
            level.Count = _all.Count(e => e.Level == level.Level);
        }

        VisibleLevels = [.. Levels.Where(l => l.Count > 0)];
        Refilter();
        if (_all.Count == 0 && source.Length > 0)
        {
            Summary = "No JSON log events found. Each line should be one JSON object (Serilog compact or JSON, the JSON console logger, NLog...).";
        }
        else if (_all.Count > 0)
        {
            var first = _all.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).DefaultIfEmpty().Min();
            var last = _all.Where(e => e.Timestamp is not null).Select(e => e.Timestamp!.Value).DefaultIfEmpty().Max();
            var span = first == default ? string.Empty : $" · {first.ToLocalTime():yyyy-MM-dd HH:mm:ss} → {last.ToLocalTime():HH:mm:ss}";
            Summary = $"{_all.Count:N0} events · {result.Format}{span}" + (result.SkippedLines > 0 ? $" · {result.SkippedLines:N0} lines skipped" : string.Empty);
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
