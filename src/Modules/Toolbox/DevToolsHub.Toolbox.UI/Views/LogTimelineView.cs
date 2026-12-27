using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.Views;

/// <summary>
/// The events over time as bars, errors at the bottom, then warnings, then the rest. Point at a bar for its numbers;
/// click it, or drag over several, to see only that time.
/// </summary>
public sealed class LogTimelineView : Control
{
    public static readonly StyledProperty<LogTimeline?> TimelineProperty = AvaloniaProperty.Register<LogTimelineView, LogTimeline?>(nameof(Timeline));

    public static readonly StyledProperty<DateTime?> MarkProperty = AvaloniaProperty.Register<LogTimelineView, DateTime?>(nameof(Mark));

    private const double LabelHeight = 16;
    private const double WidestBar = 24;
    private const double FontSize = 10.5;

    private int _hot = -1;
    private int _from = -1;

    static LogTimelineView() => AffectsRender<LogTimelineView>(TimelineProperty, MarkProperty);

    public LogTimelineView()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetShowDelay(this, 0);
        ToolTip.SetPlacement(this, PlacementMode.Pointer);
    }

    /// <summary>The time picked, up to the first moment after it.</summary>
    public event EventHandler<(DateTime Start, DateTime End)>? Picked;

    public LogTimeline? Timeline
    {
        get => GetValue(TimelineProperty);
        set => SetValue(TimelineProperty, value);
    }

    /// <summary>A moment to show with a line, such as a deploy.</summary>
    public DateTime? Mark
    {
        get => GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == TimelineProperty)
        {
            // While following, a drag goes on over the new bars only if there are as many.
            _from = change.GetOldValue<LogTimeline?>()?.Buckets.Count == Timeline?.Buckets.Count ? _from : -1;
            Point(-1);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        Point(IndexAt(e.GetPosition(this).X));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_from < 0)
        {
            Point(-1);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _from = IndexAt(e.GetPosition(this).X);
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        if (_from < 0 || Timeline is not { } timeline)
        {
            return;
        }

        var to = IndexAt(e.GetPosition(this).X);
        var (first, last) = (Math.Min(_from, to), Math.Max(_from, to));
        _from = -1;
        e.Pointer.Capture(null);
        e.Handled = true;
        InvalidateVisual();
        Picked?.Invoke(this, (timeline.Buckets[first].Start, timeline.Buckets[last].Start + timeline.Width));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _from = -1;
        InvalidateVisual();
    }

    private int IndexAt(double x) => Timeline is { } timeline && Bounds.Width > 0
        ? Math.Clamp((int)(x / Bounds.Width * timeline.Buckets.Count), 0, timeline.Buckets.Count - 1)
        : -1;

    private void Point(int index)
    {
        if (index == _hot && index >= 0)
        {
            return;
        }

        _hot = index;
        ToolTip.SetTip(this, index >= 0 && Timeline is { } timeline ? timeline.Describe(timeline.Buckets[index]) : null);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // So all of it can be pointed at.
        if (Timeline is not { } timeline)
        {
            return;
        }

        var buckets = timeline.Buckets;
        var height = Bounds.Height - LabelHeight;
        var step = Bounds.Width / buckets.Count;
        var most = buckets.Max(b => b.Total);
        var gap = step >= 4 ? Math.Min(2, step / 4) : 0;
        var thickness = Math.Clamp(step - gap, 1, WidestBar);
        var (errors, warnings, others) = (Brush("ChartErrorBrush"), Brush("ChartWarningBrush"), Brush("ChartOtherBrush"));
        if (_hot >= 0)
        {
            var from = _from < 0 ? _hot : _from;
            var (first, last) = (Math.Min(from, _hot), Math.Max(from, _hot));
            context.FillRectangle(Brush("AccentSoftBrush"), new Rect(first * step, 0, (last - first + 1) * step, height));
        }

        for (var i = 0; i < buckets.Count; i++)
        {
            var bucket = buckets[i];
            if (bucket.Total == 0)
            {
                continue;
            }

            // One error among thousands of events still shows.
            var full = Math.Max(2, height * bucket.Total / most);
            var bad = bucket.Errors == 0 ? 0 : Math.Max(2, full * bucket.Errors / bucket.Total);
            var warn = bucket.Warnings == 0 ? 0 : Math.Max(2, full * bucket.Warnings / bucket.Total);
            var rest = bucket.Total == bucket.Errors + bucket.Warnings ? 0 : Math.Max(0, full - bad - warn);
            var y = height;
            foreach (var (size, brush) in ((double, IBrush)[])[(bad, errors), (warn, warnings), (rest, others)])
            {
                y -= size;
                context.FillRectangle(brush, new Rect((i * step) + (Math.Max(0, step - thickness) / 2), y, thickness, size));
            }
        }

        context.FillRectangle(Brush("DividerBrush"), new Rect(0, height, Bounds.Width, 1));
        if (Mark is { } mark && mark >= buckets[0].Start && mark <= timeline.End)
        {
            var x = (mark - buckets[0].Start) / (timeline.End - buckets[0].Start) * Bounds.Width;
            context.FillRectangle(Brush("AccentTextBrush"), new Rect(Math.Clamp(x - 1, 0, Bounds.Width - 2), 0, 2, height + 4));
        }

        RenderLabels(context, timeline, height + 3, errors, warnings, others);
    }

    private void RenderLabels(DrawingContext context, LogTimeline timeline, double top, IBrush errors, IBrush warnings, IBrush others)
    {
        var format = timeline.IsTimeOnly ? "HH:mm:ss" : "yyyy-MM-dd HH:mm";
        var start = Label(timeline.Buckets[0].Start.ToString(format, CultureInfo.InvariantCulture));
        var end = Label(timeline.End.ToString(format, CultureInfo.InvariantCulture));
        context.DrawText(start, new Point(0, top));
        context.DrawText(end, new Point(Bounds.Width - end.Width, top));

        List<(FormattedText Text, IBrush? Mark)> legend = [(Label("errors"), errors), (Label("warnings"), warnings), (Label("other"), others), (Label($"a bar is {timeline.WidthText}"), null)];
        var width = legend.Sum(l => l.Text.Width + (l.Mark is null ? 0 : 11)) + ((legend.Count - 1) * 10);
        var x = (Bounds.Width - width) / 2;
        if (x < start.Width + 12 || x + width > Bounds.Width - end.Width - 12)
        {
            return; // No room: pointing at a bar says the same.
        }

        foreach (var (text, mark) in legend)
        {
            if (mark is not null)
            {
                context.FillRectangle(mark, new Rect(x, top + 3, 7, 7), 2);
                x += 11;
            }

            context.DrawText(text, new Point(x, top));
            x += text.Width + 10;
        }
    }

    private FormattedText Label(string text) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, FontSize, Brush("SubtleForegroundBrush"));

    private IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.Gray;
}
