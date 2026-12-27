using System.Collections.Frozen;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>An event that the user marked, with a note.</summary>
public sealed partial class LogMark(LogEntry entry, long key, int order) : ObservableObject
{
    /// <summary>Another one when the log is read again, or when the event gets more lines.</summary>
    [ObservableProperty]
    private LogEntry _entry = entry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = string.Empty;

    /// <summary>How long after the marked event before it.</summary>
    [ObservableProperty]
    private string _waitText = string.Empty;

    /// <summary>When it was; see <see cref="LogOrder.Keys"/>.</summary>
    public long Key { get; } = key;

    /// <summary>Its place in the log, for events of the same moment.</summary>
    public int Order { get; } = order;

    public bool HasNote => Note.Trim().Length > 0;
}

// The events marked while looking for what happened. They are only in memory, and stay when another log is opened.
public sealed partial class JsonLogsViewModel
{
    /// <summary>Oldest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMarks), nameof(MarksTitle), nameof(MarksText))]
    private IReadOnlyList<LogMark> _marks = [];

    /// <summary>The events of the marks, for the star in the lists.</summary>
    [ObservableProperty]
    private IReadOnlySet<LogEntry> _marked = FrozenSet<LogEntry>.Empty;

    [ObservableProperty]
    private LogMark? _selectedMark;

    /// <summary>The mark of the picked event; null when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPickedMarked), nameof(MarkText))]
    private LogMark? _pickedMark;

    public bool HasMarks => Marks.Count > 0;

    public bool IsPickedMarked => PickedMark is not null;

    public string MarkText => IsPickedMarked ? "★ Marked" : "☆ Mark";

    /// <summary>For the button of the view.</summary>
    public string MarksTitle => HasMarks ? $"Marked {Marks.Count:N0}" : "Marked";

    public string MarksText => $"{Marks.Count:N0} marked event{(Marks.Count == 1 ? string.Empty : "s")}, oldest first. Only in memory: copy or save them before you close the app.";

    partial void OnPickedMarkChanged(LogMark? value) => ShowActions();

    partial void OnSelectedMarkChanged(LogMark? value)
    {
        if (value is not null && IsMarks)
        {
            Selected = value.Entry;
        }
    }

    /// <summary>Marks the picked event, or takes its mark away.</summary>
    [RelayCommand]
    private async Task ToggleMarkAsync()
    {
        if (Selected is not { } picked)
        {
            return;
        }

        if (PickedMark is { } mark)
        {
            if (!mark.HasNote || await Host.Dialogs.ConfirmAsync("Remove the mark?", "Its note goes with it:\n\n" + mark.Note.Trim(), "Remove").ConfigureAwait(true))
            {
                SetMarks(Marks.Where(m => m != mark));
                Selected = IsMarks ? null : Selected;
            }

            return;
        }

        var at = _all.FindIndex(e => ReferenceEquals(e, picked));
        if (at >= 0)
        {
            SetMarks([.. Marks, new LogMark(picked, LogOrder.Keys(_all)[at], at)]);
        }
    }

    [RelayCommand]
    private async Task ClearMarksAsync()
    {
        if (HasMarks && await Host.Dialogs.ConfirmAsync("Remove all the marks?", $"The {Marks.Count:N0} marks and their notes are removed. The log stays as it is.", "Remove").ConfigureAwait(true))
        {
            SetMarks([]);
        }
    }

    [RelayCommand]
    private Task CopyMarksAsync() => CopyMarksAsync(markdown: false);

    [RelayCommand]
    private Task CopyMarksAsMarkdownAsync() => CopyMarksAsync(markdown: true);

    private async Task CopyMarksAsync(bool markdown)
    {
        if (HasMarks)
        {
            var (text, note) = WriteMarks(markdown);
            await Host.Clipboard.SetTextAsync(text).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Copied {Marks.Count:N0} marked event{(Marks.Count == 1 ? string.Empty : "s")}.{note}");
        }
    }

    [RelayCommand]
    private async Task SaveMarksAsync()
    {
        if (!HasMarks || await Host.Dialogs.SaveFileAsync("Save the marked events", "marked-events.md", [new FileFilter("Markdown", ["*.md"]), new FileFilter("Text", ["*.txt"])]).ConfigureAwait(true) is not { } path)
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
            var (text, note) = WriteMarks(Path.GetExtension(path).Equals(".md", StringComparison.OrdinalIgnoreCase));
            await File.WriteAllTextAsync(path, text, new UTF8Encoding(false)).ConfigureAwait(true);
            Host.Notifier.ShowInfo($"Saved {Marks.Count:N0} marked event{(Marks.Count == 1 ? string.Empty : "s")} to {path}.{note}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save: " + ex.Message);
        }
    }

    private (string Text, string Note) WriteMarks(bool markdown)
    {
        IReadOnlyList<LogNote> notes = [.. Marks.Select(m => new LogNote(m.Entry, m.Note, m.Key))];
        if (!HidePrivate)
        {
            return (LogStory.Write(notes, markdown), string.Empty);
        }

        var report = new ScrubReport();
        return (LogStory.Write(LogStory.Scrub(notes, Scrubber, report), markdown), PrivateReport(report));
    }

    private void SetMarks(IEnumerable<LogMark> marks)
    {
        List<LogMark> sorted = [.. marks.OrderBy(m => m.Key).ThenBy(m => m.Order)];
        var onlySeconds = sorted.TrueForAll(m => m.Key % TimeSpan.TicksPerSecond == 0);
        for (var i = 0; i < sorted.Count; i++)
        {
            sorted[i].WaitText = i == 0 ? string.Empty : LogStory.WaitText(sorted[i - 1].Key, sorted[i].Key, onlySeconds);
        }

        Marks = sorted;
        ShowMarked();
        PickMark();
    }

    private void ShowMarked() => Marked = Marks.Select(m => m.Entry).ToFrozenSet<LogEntry>(ReferenceEqualityComparer.Instance);

    private void PickMark()
    {
        PickedMark = Selected is { } picked ? Marks.FirstOrDefault(m => ReferenceEquals(m.Entry, picked)) : null;
        SelectedMark = PickedMark;
    }

    /// <summary>The log is about to go: the marks keep their events, and what is private in them is still known.</summary>
    private void KeepMarks()
    {
        if (!HasMarks)
        {
            _scrubber = null;
            return;
        }

        _ = Scrubber;
        foreach (var mark in Marks)
        {
            mark.Entry = mark.Entry.Alone();
        }
    }

    /// <summary>The marks find their events again in a log that was read again, such as with more days.</summary>
    private void FindMarks()
    {
        if (!HasMarks)
        {
            return;
        }

        _scrubber?.LearnNames(_all);
        var toFind = Marks.ToLookup(m => m.Entry.Timestamp);
        var found = new Dictionary<LogMark, LogEntry>();
        foreach (var entry in _all)
        {
            foreach (var mark in toFind[entry.Timestamp])
            {
                // Two events may be the same but for their line.
                if (entry.Level == mark.Entry.Level && entry.Raw == mark.Entry.Raw && (!found.ContainsKey(mark) || entry.Line == mark.Entry.Line))
                {
                    found[mark] = entry;
                }
            }
        }

        foreach (var (mark, entry) in found)
        {
            mark.Entry = entry;
        }

        ShowMarked();
    }

    /// <summary>A marked event got more lines while it was followed.</summary>
    private void GrowMarks()
    {
        foreach (var mark in Marks)
        {
            mark.Entry = _grown.GetValueOrDefault(mark.Entry, mark.Entry);
        }

        ShowMarked();
    }
}
