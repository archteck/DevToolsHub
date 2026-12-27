using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.Views;

/// <summary>Where in the whole request the wait before an event was, and how long: one under the other they show where the time went.</summary>
public sealed class LogStepBar : Control
{
    public static readonly StyledProperty<LogStep?> StepProperty = AvaloniaProperty.Register<LogStepBar, LogStep?>(nameof(Step));

    private const double Thickness = 8;
    private const double Narrowest = 2;

    static LogStepBar() => AffectsRender<LogStepBar>(StepProperty);

    public LogStep? Step
    {
        get => GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Step is not { } step || Bounds.Width <= Narrowest)
        {
            return;
        }

        var top = (Bounds.Height - Thickness) / 2;
        var width = Math.Max(Narrowest, step.Share * Bounds.Width);
        var start = Math.Min(step.From * Bounds.Width, Bounds.Width - width);
        context.FillRectangle(Brush("BadgeMutedBrush"), new Rect(0, top, Bounds.Width, Thickness), 2);
        context.FillRectangle(Brush(step.IsLongest ? "ChartWarningBrush" : "InfoBorderBrush"), new Rect(start, top, width, Thickness), 2);
    }

    private IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.Gray;
}
