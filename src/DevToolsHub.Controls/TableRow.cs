using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace DevToolsHub.Controls;

/// <summary>
/// One row of a table: its children go under the columns of the <see cref="TableHeader"/> of the list, by their
/// <c>Grid.Column</c>. As the items panel of a cell with <see cref="RestProperty"/>, each child takes the next column
/// from <see cref="First"/> on, for tables whose columns depend on the data.
/// </summary>
public class TableRow : Panel
{
    /// <summary>The columns of the table around a control; the header sets it on its list.</summary>
    public static readonly AttachedProperty<TableLayout?> LayoutProperty =
        AvaloniaProperty.RegisterAttached<TableRow, Control, TableLayout?>("Layout", inherits: true);

    /// <summary>A cell that takes every column from its own to the last one.</summary>
    public static readonly AttachedProperty<bool> RestProperty = AvaloniaProperty.RegisterAttached<TableRow, Control, bool>("Rest");

    public static readonly StyledProperty<int> FirstProperty = AvaloniaProperty.Register<TableRow, int>(nameof(First), -1);

    private TableLayout? _layout;

    /// <summary>Set for the panel of a cell with Rest: the column of its first child.</summary>
    public int First
    {
        get => GetValue(FirstProperty);
        set => SetValue(FirstProperty, value);
    }

    public static TableLayout? GetLayout(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(LayoutProperty);
    }

    public static void SetLayout(Control control, TableLayout? value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(LayoutProperty, value);
    }

    public static bool GetRest(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(RestProperty);
    }

    public static void SetRest(Control control, bool value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(RestProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(GetLayout(this));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Follow(null);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == LayoutProperty && this.IsAttachedToVisualTree())
        {
            Follow(GetLayout(this));
        }
    }

    private void Follow(TableLayout? layout)
    {
        if (ReferenceEquals(layout, _layout))
        {
            return;
        }

        if (_layout is not null)
        {
            _layout.Changed -= OnLayoutChanged;
            _layout.Scrolled -= OnScrolled;
        }

        _layout = layout;
        if (_layout is not null)
        {
            _layout.Changed += OnLayoutChanged;
            _layout.Scrolled += OnScrolled;
        }

        InvalidateMeasure();
    }

    private void OnLayoutChanged(object? sender, EventArgs e) => InvalidateMeasure();

    private void OnScrolled(object? sender, EventArgs e)
    {
        if (_layout is { Pinned: > 0 } && First < 0)
        {
            InvalidateArrange();
        }
    }

    /// <summary>The column of a child.</summary>
    internal int ColumnOf(Control child) => First >= 0 ? First + Children.IndexOf(child) : Grid.GetColumn(child);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_layout is not { } layout)
        {
            return base.MeasureOverride(availableSize);
        }

        foreach (var child in Children)
        {
            var column = ColumnOf(child);
            if (child.IsVisible && !GetRest(child) && layout.FollowsText(column))
            {
                child.Measure(Size.Infinity);
                layout.Report(column, child.DesiredSize.Width + TableLayout.Gap);
            }
        }

        double height = 0;
        foreach (var child in Children)
        {
            var before = child.Bounds.Size;
            child.Measure(new Size(WidthOf(layout, child), double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
            if (child.DesiredSize != before)
            {
                // Its place may be the same as before, and then a longer text would keep the size of the shorter one.
                child.InvalidateArrange();
            }
        }

        InvalidateArrange();

        return new Size(layout.Total - (First >= 0 ? layout.Left(First) : 0), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_layout is not { } layout)
        {
            return base.ArrangeOverride(finalSize);
        }

        var start = First >= 0 ? layout.Left(First) : 0;
        foreach (var child in Children)
        {
            var column = ColumnOf(child);
            Place(child, layout, column, layout.Left(column) - start, WidthOf(layout, child), finalSize.Height, First < 0);
        }

        return finalSize;
    }

    /// <summary>
    /// Puts a cell in its column. A pinned one moves along with the scrolling, and the others are cut where they would
    /// go under it: nothing has to be painted over them, so the row keeps the colour of its list, hovered or selected.
    /// </summary>
    internal static void Place(Control child, TableLayout layout, int column, double left, double width, double height, bool pins)
    {
        var pinned = pins ? layout.PinnedWidth : 0;
        if (pinned <= 0 || layout.ScrollX <= 0)
        {
            child.Clip = null;
        }
        else if (column < layout.Pinned)
        {
            child.Clip = null;
            left += layout.ScrollX;
        }
        else
        {
            var hidden = layout.ScrollX + pinned - left;
            child.Clip = hidden > 0 ? new RectangleGeometry(new Rect(hidden, -4, Math.Max(0, width - hidden) + TableLayout.Gap, height + 8)) : null;
        }

        child.Arrange(new Rect(left, 0, width, height));
    }

    private double WidthOf(TableLayout layout, Control child)
    {
        var column = ColumnOf(child);
        return GetRest(child)
            ? Math.Max(0, layout.Total - layout.Left(column))
            : Math.Max(0, layout.Width(column) - TableLayout.Gap);
    }

    /// <summary>What the list puts on the left and on the right of a row: paddings, margins and borders.</summary>
    internal (double Left, double Right) Inset()
    {
        double left = Margin.Left, right = Margin.Right;
        for (var parent = this.GetVisualParent(); parent is not null; parent = parent.GetVisualParent())
        {
            if (parent is ScrollContentPresenter scroller)
            {
                return (left + scroller.Padding.Left, right + scroller.Padding.Right);
            }

            if (parent is Control control)
            {
                left += control.Margin.Left;
                right += control.Margin.Right;
            }

            var edge = parent switch
            {
                Border border => border.Padding + border.BorderThickness,
                ContentPresenter presenter => presenter.Padding + presenter.BorderThickness,
                _ => default,
            };
            left += edge.Left;
            right += edge.Right;
        }

        return (left, right);
    }
}
