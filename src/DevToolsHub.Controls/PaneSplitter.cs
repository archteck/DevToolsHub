using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace DevToolsHub.Controls;

/// <summary>
/// The gap between two panes, to drag. Sizes are kept by <see cref="Key"/> (views are made again at each visit),
/// a pane can't be dragged out of sight, and a double click gives the panes their first sizes back.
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
            return !before.IsAuto && !after.IsAuto && (before.IsStar || after.IsStar);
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
