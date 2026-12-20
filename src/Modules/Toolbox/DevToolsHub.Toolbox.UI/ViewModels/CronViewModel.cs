using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

public sealed record CronExample(string Expression, string Meaning);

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
    private IReadOnlyList<string> _nextRuns = [];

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
            return;
        }

        Description = cron.Describe();
        var now = _clock.GetLocalNow().DateTime;
        NextRuns = [.. cron.Next(now, 10).Select(t => t.ToString(cron.HasSeconds ? "ddd yyyy-MM-dd  HH:mm:ss" : "ddd yyyy-MM-dd  HH:mm", CultureInfo.InvariantCulture))];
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
