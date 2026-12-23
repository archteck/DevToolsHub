using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed partial class TimestampViewModel : SmallToolViewModel
{
    private readonly TimeProvider _clock;

    public TimestampViewModel(IToolHost host, TimeProvider? clock = null)
        : base(host)
    {
        _clock = clock ?? TimeProvider.System;
        Now();
    }

    [ObservableProperty]
    private string _input = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<TimestampView> _views = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    [ObservableProperty]
    private string _readAs = string.Empty;

    public bool HasError => Error is not null;

    /// <summary>The moment as a clock and a calendar say it, in the time of this computer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoment))]
    private string _time = string.Empty;

    [ObservableProperty]
    private string _day = string.Empty;

    [ObservableProperty]
    private string _relative = string.Empty;

    [ObservableProperty]
    private string _zone = string.Empty;

    public bool HasMoment => Time.Length > 0;

    partial void OnInputChanged(string value)
    {
        var (moment, unit) = Timestamps.Parse(value);
        if (moment is null)
        {
            Views = [];
            ReadAs = string.Empty;
            Time = string.Empty;
            Error = string.IsNullOrWhiteSpace(value)
                ? null
                : "Type Unix time (seconds or milliseconds), .NET ticks or a date such as 2026-12-17 18:30 or 2026-12-17T18:30:00Z.";
            return;
        }

        Error = null;
        ReadAs = $"Read as {unit}";
        var now = _clock.GetUtcNow();
        Views = Timestamps.Describe(moment.Value, now);
        var local = moment.Value.ToLocalTime();
        Day = local.ToString("dddd, d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        Relative = Timestamps.Relative(moment.Value - now);
        Zone = $"Your time, UTC{local.ToString("zzz", System.Globalization.CultureInfo.InvariantCulture)}";
        Time = local.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void Now() => Input = _clock.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

    protected override string? Example => ToolExamples.Timestamp;

    protected override void OnPaste(string text) => Input = text.Trim();
}
