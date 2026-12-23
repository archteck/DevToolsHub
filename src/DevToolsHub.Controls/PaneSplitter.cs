using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace DevToolsHub.Controls;

/// <summary>
/// The gap between two panes, to drag. Sizes are kept by <see cref="Key"/> (views are made again at each visit),
/// a pane can't be dragged out of sight, and a double click gives the panes their first sizes back.
/// Between two panes of a fixed width only the first one changes, and the last pane of the grid, which takes what is
/// left, gives or gets the room: a list can grow without crushing the list next to it.
/// </summary>
public class PaneSplitter : GridSplitter
{
    private const double SmallestPane = 140;

    public static readonly StyledProperty<string?> KeyProperty = AvaloniaProperty.Register<PaneSplitter, string?>(nameof(Key));

    private (GridLength Before, GridLength After)? _first;

    /// <summary>The sizes the user dragged, by key: "before|after". The shell loads them and saves them on <see cref="SizesChanged"/>.</summary>
    public static Dictionary<string, string> Sizes { get; } = new(StringComparer.Ordinal);

    public static event EventHandler? SizesChanged;

    /// <summary>Keeps the widths of a table next to the ones of the panes; an empty text forgets them.</summary>
    internal static void Remember(string key, string sizes)
    {
        if (sizes.Length == 0 ? Sizes.Remove(key) : !Sizes.TryGetValue(key, out var old) || old != sizes)
        {
            if (sizes.Length > 0)
            {
                Sizes[key] = sizes;
            }

            SizesChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    public string? Key
    {
        get => GetValue(KeyProperty);
        set => SetValue(KeyProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(GridSplitter);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Neighbours() is not { } panes)
        {
            return;
        }

        _first ??= (panes.Before, panes.After);
        if (Key is { } key && Sizes.TryGetValue(key, out var saved) && TryRead(saved, out var before, out var after))
        {
            SetSizes(before, after);
        }
    }

    protected override void OnDragDelta(VectorEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (!MoveFirst(IsColumns ? e.Vector.X : e.Vector.Y))
        {
            base.OnDragDelta(e);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var step = e.Key switch
        {
            Avalonia.Input.Key.Left when IsColumns => -KeyboardIncrement,
            Avalonia.Input.Key.Right when IsColumns => KeyboardIncrement,
            Avalonia.Input.Key.Up when !IsColumns => -KeyboardIncrement,
            Avalonia.Input.Key.Down when !IsColumns => KeyboardIncrement,
            _ => 0,
        };
        if (step != 0 && MoveFirst(step))
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    /// <summary>False when the panes aren't both fixed: the splitter of Avalonia does the rest well.</summary>
    private bool MoveFirst(double change)
    {
        if (Neighbours() is not { Before.IsAbsolute: true, After.IsAbsolute: true } || this.GetVisualParent() is not Grid grid)
        {
            return false;
        }

        if (IsColumns)
        {
            var pane = grid.ColumnDefinitions[Grid.GetColumn(this) - 1];
            var left = grid.ColumnDefinitions.Where(c => c.Width.IsStar).Sum(c => c.ActualWidth - SmallestPane);
            pane.Width = new GridLength(Resized(pane.ActualWidth, change, SmallestPane, left));
        }
        else
        {
            var pane = grid.RowDefinitions[Grid.GetRow(this) - 1];
            var left = grid.RowDefinitions.Where(r => r.Height.IsStar).Sum(r => r.ActualHeight - (SmallestPane / 2));
            pane.Height = new GridLength(Resized(pane.ActualHeight, change, SmallestPane / 2, left));
        }

        return true;
    }

    /// <summary>The new size of a pane: never under the smallest, never more than the room that is left for it.</summary>
    internal static double Resized(double size, double change, double smallest, double left) =>
        Math.Max(smallest, size + Math.Min(change, Math.Max(0, left)));

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Remember();
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e?.Key is Avalonia.Input.Key.Left or Avalonia.Input.Key.Right or Avalonia.Input.Key.Up or Avalonia.Input.Key.Down)
        {
            Remember();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.ClickCount == 2 && _first is { } first)
        {
            SetSizes(first.Before, first.After);
            if (Key is { } key && Sizes.Remove(key))
            {
                SizesChanged?.Invoke(this, EventArgs.Empty);
            }

            _skipRemember = true;
            e.Handled = true;
            return;
        }

        base.OnPointerPressed(e);
    }

    private bool _skipRemember;

    private void Remember()
    {
        if (_skipRemember)
        {
            _skipRemember = false;
            return;
        }

        if (Key is not { } key || Neighbours() is not { } panes || (_first is { } first && first == (panes.Before, panes.After)))
        {
            return;
        }

        var value = Write(panes.Before, panes.After);
        if (!Sizes.TryGetValue(key, out var old) || old != value)
        {
            Sizes[key] = value;
            SizesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal static string Write(GridLength before, GridLength after) => $"{before}|{after}";

    internal static bool TryRead(string text, out GridLength before, out GridLength after)
    {
        before = after = default;
        var parts = text.Split('|');
        if (parts.Length != 2)
        {
            return false;
        }

        try
        {
            before = GridLength.Parse(parts[0]);
            after = GridLength.Parse(parts[1]);
            return !before.IsAuto && !after.IsAuto;
        }
        catch (FormatException)
        {
            // A settings file edited by hand: the pane keeps its first size.
            return false;
        }
    }

    private bool IsColumns => ResizeDirection != GridResizeDirection.Rows;

    private (GridLength Before, GridLength After)? Neighbours()
    {
        if (this.GetVisualParent() is not Grid grid)
        {
            return null;
        }

        if (IsColumns)
        {
            var column = Grid.GetColumn(this);
            if (column < 1 || column + 1 >= grid.ColumnDefinitions.Count)
            {
                return null;
            }

            grid.ColumnDefinitions[column - 1].MinWidth = SmallestPane;
            grid.ColumnDefinitions[column + 1].MinWidth = SmallestPane;
            return (grid.ColumnDefinitions[column - 1].Width, grid.ColumnDefinitions[column + 1].Width);
        }

        var row = Grid.GetRow(this);
        if (row < 1 || row + 1 >= grid.RowDefinitions.Count)
        {
            return null;
        }

        grid.RowDefinitions[row - 1].MinHeight = SmallestPane / 2;
        grid.RowDefinitions[row + 1].MinHeight = SmallestPane / 2;
        return (grid.RowDefinitions[row - 1].Height, grid.RowDefinitions[row + 1].Height);
    }

    private void SetSizes(GridLength before, GridLength after)
    {
        if (this.GetVisualParent() is not Grid grid)
        {
            return;
        }

        if (IsColumns)
        {
            grid.ColumnDefinitions[Grid.GetColumn(this) - 1].Width = before;
            grid.ColumnDefinitions[Grid.GetColumn(this) + 1].Width = after;
        }
        else
        {
            grid.RowDefinitions[Grid.GetRow(this) - 1].Height = before;
            grid.RowDefinitions[Grid.GetRow(this) + 1].Height = after;
        }
    }
}
