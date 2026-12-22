using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DevToolsHub.Controls;

/// <summary>
/// A tool's icon in the colour of its group, alone or on a soft square of the same colour. The colours are the
/// <c>Group&lt;name&gt;Brush</c> resources of the app.
/// </summary>
public sealed class ToolIcon : Control
{
    private const double TileOpacity = 0.13;

    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<ToolIcon, string?>(nameof(Kind));

    public static readonly StyledProperty<string?> GroupProperty = AvaloniaProperty.Register<ToolIcon, string?>(nameof(Group));

    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<ToolIcon, double>(nameof(Size), 18);

    public static readonly StyledProperty<double> TileProperty = AvaloniaProperty.Register<ToolIcon, double>(nameof(Tile));

    static ToolIcon()
    {
        AffectsRender<ToolIcon>(KindProperty, GroupProperty);
        AffectsMeasure<ToolIcon>(SizeProperty, TileProperty);
    }

    public ToolIcon() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public string? Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>The tool's group: "Repositories", "DataAndSql"...</summary>
    public string? Group
    {
        get => GetValue(GroupProperty);
        set => SetValue(GroupProperty, value);
    }

    /// <summary>Side of the icon.</summary>
    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    /// <summary>Side of the square behind the icon; 0 for none.</summary>
    public double Tile
    {
        get => GetValue(TileProperty);
        set => SetValue(TileProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!this.TryFindResource($"Group{Group}Brush", ActualThemeVariant, out var resource) || resource is not IBrush brush)
        {
            return;
        }

        var bounds = new Rect(Bounds.Size);
        if (Tile > 0)
        {
            using (context.PushOpacity(TileOpacity))
            {
                context.DrawRectangle(brush, null, bounds.CenterRect(new Rect(0, 0, Tile, Tile)), Tile / 4, Tile / 4);
            }
        }

        Icon.Draw(context, Kind, brush, bounds.CenterRect(new Rect(0, 0, Size, Size)));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var side = Math.Max(Size, Tile);
        return new Size(side, side);
    }
}
