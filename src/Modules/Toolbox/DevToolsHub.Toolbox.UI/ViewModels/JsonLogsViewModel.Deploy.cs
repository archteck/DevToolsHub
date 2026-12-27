using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

// The errors before and after a deploy.
public sealed partial class JsonLogsViewModel
{
    private const int MostStarts = 12;

    /// <summary>When the deploy was, as typed; see <see cref="LogTimeRange.ParseMoment"/>.</summary>
    [ObservableProperty]
    private string _deployAt = string.Empty;

    /// <summary>What to do, how the time was understood, or why it wasn't.</summary>
    [ObservableProperty]
    private string _deployNote = string.Empty;

    [ObservableProperty]
    private bool _isDeployWrong;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComparison), nameof(HasChanges), nameof(HasCaution), nameof(DeployMark), nameof(AfterText))]
    private LogComparison? _comparison;

    /// <summary>The whole log over time, to click where the deploy was.</summary>
    [ObservableProperty]
    private LogTimeline? _wholeTimeline;

    /// <summary>When the apps of the log started: one of them is likely the deploy.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStarts))]
    private IReadOnlyList<LogChoice> _starts = [];

    public bool HasStarts => Starts.Count > 0;

    public bool HasComparison => Comparison is not null;

    public bool HasChanges => Comparison is { Changes.Count: > 0 };

    public bool HasCaution => Comparison is { Caution.Length: > 0 };

    public DateTime? DeployMark => Comparison?.At;

    /// <summary>Which 14:30 it was, when only the time was typed.</summary>
    public string AfterText => Comparison is { } comparison ? "After " + LogTimeRange.Write(comparison.At, WholeTimeline?.IsTimeOnly == true) : string.Empty;

    partial void OnDeployAtChanged(string value)
    {
        if (IsDeploy)
        {
            Compare();
        }
    }

    /// <summary>What the view shows, of the whole log; it is only worked out while it is looked at.</summary>
    private void ShowDeploy()
    {
        WholeTimeline = LogTimeline.Of(_all);
        var starts = WholeTimeline is null ? [] : LogComparison.Starts(_all);
        var timeOnly = WholeTimeline?.IsTimeOnly == true;
        Starts = [.. starts.Take(MostStarts).Select(s => LogTimeRange.Write(s, timeOnly)).Distinct().Select(s => new LogChoice(s, () => DeployAt = s))];
        Compare();
    }

    private void Compare()
    {
        if (WholeTimeline is not { } timeline)
        {
            (Comparison, IsDeployWrong, DeployNote) = (null, false, "The events of this log have no time: there is no before and after.");
            return;
        }

        var newest = Newest();
        var (at, error) = LogTimeRange.ParseMoment(DeployAt, newest, timeline.IsTimeOnly, DateTimeOffset.Now);
        IsDeployWrong = error is not null;
        if (at is not { } moment)
        {
            Comparison = null;
            DeployNote = error ?? "When was the deploy? Type the time, or click the chart where it was."
                + (HasStarts ? " The app started at the times in App starts, and a deploy starts it again." : string.Empty);
            return;
        }

        var comparison = LogComparison.Of(_all, moment);
        var text = LogTimeRange.Write(moment, timeline.IsTimeOnly);
        IsDeployWrong = comparison.Before.Events == 0 || comparison.After.Events == 0;
        DeployNote = comparison.Before.Events == 0 ? $"The log starts after {text}: there is nothing to compare with. Open the days before it too."
            : comparison.After.Events == 0 ? $"The log ends before {text}."
            : comparison.Summary;
        Comparison = IsDeployWrong ? null : comparison;
    }

    /// <summary>In a log without dates, the day after midnight is another one: see <see cref="LogOrder.Keys"/>.</summary>
    private DateTime Newest() => new(LogOrder.Keys(_all).Max());

    /// <summary>The place of the chart that was clicked.</summary>
    public void DeployWasAt(DateTime time) => DeployAt = LogTimeRange.Write(time, WholeTimeline?.IsTimeOnly == true);

    private void CompareAt(string time)
    {
        View = LogView.Deploy;
        DeployAt = time;
    }

    /// <summary>Every time the error happened, before and after.</summary>
    [RelayCommand]
    private void ShowChange(LogChange? change)
    {
        if (change is not null)
        {
            ClearFilters();
            ShowGroup(change.Group);
        }
    }
}
