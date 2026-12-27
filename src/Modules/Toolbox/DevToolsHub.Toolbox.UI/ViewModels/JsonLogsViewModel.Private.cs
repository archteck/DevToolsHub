using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

// Copying a log without what is private in it.
public sealed partial class JsonLogsViewModel
{
    private const string NothingPrivate = "Nothing private found. It is a guess: read it before you share it.";

    /// <summary>More events than these take some seconds.</summary>
    private const int SlowToScrub = 10_000;

    private LogScrubber? _scrubber;
    private string _savedWords = string.Empty;

    /// <summary>The picked event is shown, and events are copied and saved, with made-up names in the place of what is private.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrivateNote))]
    private bool _hidePrivate;

    /// <summary>What else is private: the name of a company or of a project.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrivateWordsText))]
    private string _privateWords = string.Empty;

    /// <summary>What was replaced in the picked event.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrivateNote))]
    private string _privateNote = string.Empty;

    public bool HasPrivateNote => HidePrivate && PrivateNote.Length > 0;

    public string PrivateWordsText => LogScrubber.SplitWords(PrivateWords).Count is > 0 and var count ? $"Your words ({count:N0})" : "Your words...";

    /// <summary>One for each log, so a value keeps its made-up name from one copy to the next.</summary>
    private LogScrubber Scrubber
    {
        get
        {
            if (_scrubber is null)
            {
                _scrubber = new(LogScrubber.SplitWords(PrivateWords));
                _scrubber.LearnNames(_all);
            }

            return _scrubber;
        }
    }

    partial void OnHidePrivateChanged(bool value)
    {
        SaveSettings();
        ShowDetails();
    }

    partial void OnPrivateWordsChanged(string value)
    {
        // Typing a space or a comma changes nothing.
        var words = string.Join(", ", LogScrubber.SplitWords(value));
        if (words == _savedWords)
        {
            return;
        }

        _savedWords = words;
        _scrubber = _scrubber is null ? null : new(LogScrubber.SplitWords(value), _scrubber);
        SaveSettings();
        ShowDetails();
    }

    private void ShowDetails()
    {
        if (Selected is not { } picked)
        {
            (Details, PrivateNote) = (string.Empty, string.Empty);
            return;
        }

        if (!HidePrivate)
        {
            (Details, PrivateNote) = (JsonLogs.Details(picked), string.Empty);
            return;
        }

        var report = new ScrubReport();
        Details = JsonLogs.Details(Scrubber.Scrub(picked, report));
        PrivateNote = report.IsEmpty ? NothingPrivate : $"Replaced: {report}. It is a guess: read it before you share it.";
    }

    /// <summary>The events that the list shows, as the log has them or without what is private, and what to say of it.</summary>
    private async Task<(IReadOnlyList<string> Lines, string Note)> ReadShownAsync()
    {
        var entries = Entries;
        if (!HidePrivate)
        {
            return (await Task.Run(() => entries.Select(e => e.Raw).ToList()).ConfigureAwait(true), string.Empty);
        }

        if (entries.Count > SlowToScrub)
        {
            Host.Notifier.ShowInfo($"Replacing the private data of {entries.Count:N0} events...");
        }

        var (scrubber, report) = (Scrubber, new ScrubReport());
        var lines = await Task.Run(() => scrubber.ScrubRaw(entries, report)).ConfigureAwait(true);
        return (lines, PrivateReport(report));
    }

    private static string PrivateReport(ScrubReport report) => " " + (report.IsEmpty ? NothingPrivate : $"Replaced: {report}. Read it before you share it.");
}
