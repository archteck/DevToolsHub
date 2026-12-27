using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>The shortest silence to show.</summary>
/// <param name="Least">Null to go by the pace of the app.</param>
public sealed record LeastSilence(string Text, TimeSpan? Least)
{
    public override string ToString() => Text;
}

// When the apps wrote nothing, and when they started again.
public sealed partial class JsonLogsViewModel
{
    public IReadOnlyList<LeastSilence> LeastSilences { get; } =
    [
        new("Longer than usual", null), new("1 minute or more", TimeSpan.FromMinutes(1)), new("5 minutes or more", TimeSpan.FromMinutes(5)), new("15 minutes or more", TimeSpan.FromMinutes(15)),
        new("30 minutes or more", TimeSpan.FromMinutes(30)), new("1 hour or more", TimeSpan.FromHours(1)), new("4 hours or more", TimeSpan.FromHours(4)),
    ];

    [ObservableProperty]
    private LeastSilence? _silencesFrom;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSilences), nameof(SilencesText), nameof(SilencesHint))]
    private LogSilences? _silences;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SilenceMark))]
    private LogSilence? _selectedSilence;

    public bool HasSilences => Silences is { Items.Count: > 0 };

    public string SilencesText => WholeTimeline is null ? "The events of this log have no time: there is no way to know when it was silent." : Silences?.Summary ?? string.Empty;

    /// <summary>What "longer than usual" is in this log.</summary>
    public string SilencesHint => SilencesFrom?.Least is not null || Silences is null || WholeTimeline is null ? string.Empty
        : Silences.Least is { } least ? $"By the pace of this log, that is {LogRequests.Text(least, onlySeconds: true)} or more"
        : "Each log goes by its own pace";

    /// <summary>For the chart.</summary>
    public DateTime? SilenceMark => SelectedSilence?.From;

    partial void OnSilencesFromChanged(LeastSilence? value)
    {
        if (IsSilences)
        {
            ShowSilences();
        }
    }

    /// <summary>What the view shows, of the whole log; it is only worked out while it is looked at.</summary>
    private void ShowSilences()
    {
        var picked = SelectedSilence;
        WholeTimeline = LogTimeline.Of(_all);
        Silences = LogSilences.Of(_all, SilencesFrom?.Least);
        SelectedSilence = picked is null ? null : Silences.Items.FirstOrDefault(s => s.From == picked.From && s.App == picked.App);
    }

    /// <summary>The last events before it and the first after, whatever the filter. Of that app alone: the others may have written thousands meanwhile.</summary>
    [RelayCommand]
    private void ShowSilence(LogSilence? silence)
    {
        if (silence is not null)
        {
            Selected = silence.Edge;
            ShowAround(silence.App);
        }
    }
}
