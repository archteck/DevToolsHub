using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace DevToolsHub.Controls;

/// <summary>
/// The titles of a table's columns, over the list that <see cref="List"/> names. Drag the line between two titles to
/// change a column, double-click it to fit the text; the menu fits or resets them all. Widths are kept by <see cref="Key"/>
/// next to the ones of the panes. A table wider than its pane scrolls, and the titles scroll with it.
/// </summary>
public sealed class TableHeader : Panel
{
    private const double GripReach = 6;

    public static readonly StyledProperty<string?> KeyProperty = AvaloniaProperty.Register<TableHeader, string?>(nameof(Key));

    public static readonly StyledProperty<string> ColumnsProperty = AvaloniaProperty.Register<TableHeader, string>(nameof(Columns), "*");

    public static readonly StyledProperty<string?> RepeatedProperty = AvaloniaProperty.Register<TableHeader, string?>(nameof(Repeated));

    public static readonly StyledProperty<int> RepeatProperty = AvaloniaProperty.Register<TableHeader, int>(nameof(Repeat));

    public static readonly StyledProperty<Control?> ListProperty = AvaloniaProperty.Register<TableHeader, Control?>(nameof(List));

    public static readonly StyledProperty<int> PinnedProperty = AvaloniaProperty.Register<TableHeader, int>(nameof(Pinned));

    public static readonly StyledProperty<object?> ScopeProperty = AvaloniaProperty.Register<TableHeader, object?>(nameof(Scope));

    private static readonly Cursor s_resize = new(StandardCursorType.SizeWestEast);

    private readonly TableLayout _layout = new();
    private readonly Lines _lines;
    private ScrollViewer? _scroll;
    private Control? _hooked;
    private (double Left, double Right) _inset = (14, 14);
    private (int Column, double Pointer, double Width)? _drag;

    public TableHeader()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        _lines = new Lines(this);
        VisualChildren.Add(_lines);
        _layout.Changed += (_, _) =>
        {
            InvalidateMeasure();
            InvalidateArrange();
        };

        var fit = new MenuItem { Header = "Fit every column to its text" };
        fit.Click += (_, _) => FitAll();
        var reset = new MenuItem { Header = "Reset the columns" };
        reset.Click += (_, _) => ResetAll();
        ContextFlyout = new MenuFlyout { Items = { fit, reset } };
    }

    /// <summary>The name its widths are kept under.</summary>
    public string? Key
    {
        get => GetValue(KeyProperty);
        set => SetValue(KeyProperty, value);
    }

    /// <summary>The columns, as <see cref="TableLayout"/> reads them.</summary>
    public string Columns
    {
        get => GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>One more column like this for each <see cref="Repeat"/>.</summary>
    public string? Repeated
    {
        get => GetValue(RepeatedProperty);
        set => SetValue(RepeatedProperty, value);
    }

    public int Repeat
    {
        get => GetValue(RepeatProperty);
        set => SetValue(RepeatProperty, value);
    }

    /// <summary>The list (or the ScrollViewer) with the <see cref="TableRow"/>s.</summary>
    public Control? List
    {
        get => GetValue(ListProperty);
        set => SetValue(ListProperty, value);
    }

    /// <summary>The first columns that stay in view when the table scrolls sideways.</summary>
    public int Pinned
    {
        get => GetValue(PinnedProperty);
        set => SetValue(PinnedProperty, value);
    }

    /// <summary>What the list shows: when it changes, the columns follow the new text.</summary>
    public object? Scope
    {
        get => GetValue(ScopeProperty);
        set => SetValue(ScopeProperty, value);
    }

    internal TableLayout Layout => _layout;

    private string SizeKey => "table:" + Key;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == ColumnsProperty || change.Property == RepeatedProperty || change.Property == RepeatProperty)
        {
            _layout.Define(Columns, Repeated, Repeat);
        }
        else if (change.Property == PinnedProperty)
        {
            _layout.Pinned = Pinned;
        }
        else if (change.Property == ScopeProperty)
        {
            _layout.ForgetText();
        }
        else if (change.Property == ListProperty)
        {
            Unhook();
            if (this.IsAttachedToVisualTree())
            {
                Hook();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _layout.Define(Columns, Repeated, Repeat);
        _layout.Read(Key is not null && PaneSplitter.Sizes.TryGetValue(SizeKey, out var saved) ? saved : null);
        Hook();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Unhook();
    }

    // ---------------------------------------------------------------- the list

    private void Hook()
    {
        if (List is not { } list || _hooked is not null)
        {
            return;
        }

        _hooked = list;
        TableRow.SetLayout(list, _layout);
        TableRow.SetLayout(this, _layout);
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        list.LayoutUpdated += OnListLayout;
        list.AddHandler(RequestBringIntoViewEvent, OnBringIntoView, RoutingStrategies.Bubble, handledEventsToo: true);
        list.PropertyChanged += OnListPropertyChanged;
    }

    private void Unhook()
    {
        if (_scroll is not null)
        {
            _scroll.ScrollChanged -= OnScrolled;
            _scroll = null;
        }

        if (_hooked is { } list)
        {
            list.LayoutUpdated -= OnListLayout;
            list.RemoveHandler(RequestBringIntoViewEvent, OnBringIntoView);
            list.PropertyChanged -= OnListPropertyChanged;
            list.ClearValue(TableRow.LayoutProperty);
            _hooked = null;
        }
    }

    private void OnListPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ItemsControl.ItemsSourceProperty)
        {
            _layout.ForgetText();
        }
    }

    private void OnListLayout(object? sender, EventArgs e)
    {
        if (_scroll is null && _hooked is { } list)
        {
            _scroll = list as ScrollViewer ?? list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (_scroll is not null)
            {
                _scroll.ScrollChanged += OnScrolled;
            }
        }

        if (_scroll is not { } scroll)
        {
            return;
        }

        if (FirstRow() is { } row && row.Inset() is var inset && inset != _inset)
        {
            _inset = inset;
            InvalidateArrange();
        }

        _layout.Available = Math.Max(0, scroll.Viewport.Width - _inset.Left - _inset.Right);
    }

    private TableRow? FirstRow() => Rows().FirstOrDefault();

    private IEnumerable<TableRow> Rows() =>
        _hooked?.GetVisualDescendants().OfType<TableRow>().Where(r => r.IsEffectivelyVisible) ?? [];

    private void OnScrolled(object? sender, ScrollChangedEventArgs e)
    {
        _layout.ScrollTo(_scroll?.Offset.X ?? 0);
        InvalidateArrange();
    }

    /// <summary>A click on a row wider than the pane brings the row into view: up and down, never sideways.</summary>
    private void OnBringIntoView(object? sender, RequestBringIntoViewEventArgs e)
    {
        if (e.TargetObject is ListBoxItem item && _scroll is { } scroll)
        {
            e.TargetRect = new Rect(scroll.Offset.X - item.Bounds.X, e.TargetRect.Y, 1, e.TargetRect.Height);
        }
    }

    // ---------------------------------------------------------------- the titles

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0;
        foreach (var child in Children)
        {
            var column = Grid.GetColumn(child);
            if (!TableRow.GetRest(child) && _layout.FollowsText(column))
            {
                child.Measure(Size.Infinity);
                _layout.Report(column, child.DesiredSize.Width + TableLayout.Gap);
            }

            child.Measure(new Size(WidthOf(child), double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        _lines.Measure(availableSize);
        return new Size(0, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var start = Start;
        foreach (var child in Children)
        {
            // The titles move by themselves (no ScrollViewer moves them), so a pinned one stays by adding the scroll back.
            var column = Grid.GetColumn(child);
            TableRow.Place(child, _layout, column, start + _layout.Left(column), WidthOf(child), finalSize.Height, pins: false);
            if (_layout.PinnedWidth is > 0 and var pinned && _layout.ScrollX > 0)
            {
                PlacePinned(child, column, pinned, finalSize.Height);
            }
        }

        _lines.Arrange(new Rect(finalSize));
        _lines.InvalidateVisual();
        return finalSize;
    }

    private void PlacePinned(Control child, int column, double pinned, double height)
    {
        var left = Start + _layout.Left(column);
        if (column < _layout.Pinned)
        {
            child.Arrange(new Rect(left + _layout.ScrollX, 0, WidthOf(child), height));
            return;
        }

        var hidden = _inset.Left + pinned - left;
        if (hidden > 0)
        {
            child.Clip = new RectangleGeometry(new Rect(hidden, 0, Math.Max(0, WidthOf(child) - hidden), height));
        }
    }

    /// <summary>Where the right border of a column shows, or null when it is under the pinned ones.</summary>
    private double? EdgeOf(int column)
    {
        var edge = Start + _layout.Left(column) + _layout.Width(column) - TableLayout.Gap / 2;
        var pinned = _layout.ScrollX > 0 ? _layout.PinnedWidth : 0;
        if (pinned <= 0)
        {
            return edge;
        }

        if (column < _layout.Pinned)
        {
            return edge + _layout.ScrollX;
        }

        return edge > _inset.Left + pinned ? edge : null;
    }

    private double Start => _inset.Left - (_scroll?.Offset.X ?? 0);

    private double WidthOf(Control child)
    {
        var column = Grid.GetColumn(child);
        return Math.Max(0, TableRow.GetRest(child) ? _layout.Total - _layout.Left(column) : _layout.Width(column) - TableLayout.Gap);
    }

    // ---------------------------------------------------------------- dragging

    /// <summary>The column whose right border is under the pointer, or -1.</summary>
    private int GripAt(double x)
    {
        var best = -1;
        var distance = GripReach + 0.1;
        for (var i = 0; i < _layout.Count; i++)
        {
            if (EdgeOf(i) is { } edge && Math.Abs(edge - x) < distance)
            {
                best = i;
                distance = Math.Abs(edge - x);
            }
        }

        return best;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerMoved(e);
        var x = e.GetPosition(this).X;
        if (_drag is { } drag)
        {
            _layout.SetWidth(drag.Column, drag.Width + x - drag.Pointer);
            e.Handled = true;
            return;
        }

        var grip = GripAt(x);
        Cursor = grip >= 0 ? s_resize : null;
        _lines.Hot = grip;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_drag is null)
        {
            _lines.Hot = -1;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerPressed(e);
        var x = e.GetPosition(this).X;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || GripAt(x) is not (>= 0 and var column))
        {
            return;
        }

        e.Handled = true;
        if (e.ClickCount == 2)
        {
            _drag = null;
            Fit(column);
            Remember();
            return;
        }

        _drag = (column, x, _layout.Width(column));
        e.Pointer.Capture(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPointerReleased(e);
        if (_drag is null)
        {
            return;
        }

        _drag = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        Remember();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = null;
    }

    private void Fit(int column)
    {
        double text = 0;
        foreach (var row in Rows().Cast<Panel>().Append(this))
        {
            foreach (var child in row.Children)
            {
                if ((row is TableRow r ? r.ColumnOf(child) : Grid.GetColumn(child)) == column && !TableRow.GetRest(child) && child.IsVisible)
                {
                    child.Measure(Size.Infinity);
                    text = Math.Max(text, child.DesiredSize.Width);
                }
            }

            row.InvalidateMeasure();
        }

        if (text > 0)
        {
            _layout.SetWidth(column, Math.Ceiling(text) + TableLayout.Gap);
        }
    }

    internal void FitAll()
    {
        for (var i = 0; i < _layout.Count; i++)
        {
            Fit(i);
        }

        Remember();
    }

    internal void ResetAll()
    {
        _layout.Reset();
        Remember();
    }

    private void Remember()
    {
        if (Key is not null)
        {
            PaneSplitter.Remember(SizeKey, _layout.Write());
        }
    }

    /// <summary>The thin lines between the titles: they say the columns can be dragged.</summary>
    private sealed class Lines : Control
    {
        private readonly TableHeader _header;
        private int _hot = -1;

        public Lines(TableHeader header)
        {
            _header = header;
            IsHitTestVisible = false;
        }

        public int Hot
        {
            set
            {
                if (_hot != value)
                {
                    _hot = value;
                    InvalidateVisual();
                }
            }
        }

        public override void Render(DrawingContext context)
        {
            var line = Brush("CardBorderBrush");
            var hot = Brush("AccentTextBrush");
            for (var i = 0; i < _header._layout.Count; i++)
            {
                if (_header.EdgeOf(i) is not { } x)
                {
                    continue;
                }

                var isHot = i == _hot;
                context.FillRectangle(isHot ? hot : line, new Rect(Math.Round(x) - (isHot ? 1 : 0.5), 1, isHot ? 2 : 1, Math.Max(0, Bounds.Height - 2)));
            }
        }

        private IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var found) && found is IBrush brush ? brush : Brushes.Gray;
    }
}
