using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record CronExample(string Expression, string Meaning);

public sealed record CronRun(string Day, string Time, string When);

/// <summary>One hour of the week map; <paramref name="Strength"/> goes from 0 (it doesn't run) to 1 (it runs all the time).</summary>
public sealed record CronHour(string Tip, double Strength);

public sealed record CronDay(string Name, IReadOnlyList<CronHour> Hours);

public sealed partial class CronViewModel : SmallToolViewModel
{
    private readonly TimeProvider _clock;

    public CronViewModel(IToolHost host, TimeProvider? clock = null)
        : base(host)
    {
        _clock = clock ?? TimeProvider.System;
        Expression = "0 8 * * 1-5";
    }

    public IReadOnlyList<CronExample> Examples { get; } =
    [
        new("*/5 * * * *", "Every 5 minutes"),
        new("0 * * * *", "Every hour"),
        new("30 2 * * *", "Every day at 02:30"),
        new("0 8 * * 1-5", "Weekdays at 08:00"),
        new("0 0 1 * *", "First day of the month"),
        new("0 9,18 * * MON-FRI", "09:00 and 18:00 on weekdays"),
        new("0 */30 9-17 * * *", "Every 30 min, 09-17 (with seconds)"),
    ];

    [ObservableProperty]
    private string _expression = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRuns))]
    private IReadOnlyList<CronRun> _nextRuns = [];

    /// <summary>The next seven days, hour by hour.</summary>
    [ObservableProperty]
    private IReadOnlyList<CronDay> _week = [];

    public bool HasRuns => NextRuns.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => Error is not null;

    partial void OnExpressionChanged(string value)
    {
        var (cron, error) = CronExpression.Parse(value);
        Error = string.IsNullOrWhiteSpace(value) ? null : error;
        if (cron is null)
        {
            Description = string.Empty;
            NextRuns = [];
            Week = [];
            return;
        }

        Description = cron.Describe();
        var now = _clock.GetLocalNow().DateTime;
        var inv = CultureInfo.InvariantCulture;
        NextRuns = [.. cron.Next(now, 10).Select(t => new CronRun(
            t.ToString("ddd yyyy-MM-dd", inv), t.ToString(cron.HasSeconds ? "HH:mm:ss" : "HH:mm", inv), Timestamps.Relative(t - now)))];
        Week = [.. Enumerable.Range(0, 7).Select(d => DayOf(cron, now.Date.AddDays(d)))];
    }

    private static CronDay DayOf(CronExpression cron, DateTime day)
    {
        var name = day.ToString("ddd d", CultureInfo.InvariantCulture);
        return new CronDay(name, [.. cron.RunsByHour(day).Select((runs, hour) => new CronHour(
            $"{name}, {hour:00}:00 to {hour:00}:59: {(runs == 0 ? "doesn't run" : runs == 1 ? "runs once" : $"runs {runs} times")}",
            runs == 0 ? 0 : Math.Min(1, 0.4 + (Math.Log(runs) / 7))))]);
    }

    [RelayCommand]
    private void Use(string? expression)
    {
        if (expression is not null)
        {
            Expression = expression;
        }
    }

    protected override string? Example => ToolExamples.Cron;

    protected override void OnPaste(string text) => Expression = text.Trim();
}
