using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DevToolsHub.Controls;

/// <summary>
/// One of the app's icons (<c>tools/icons/generate.py</c> lists them), drawn on its own 20 px grid so every icon keeps
/// the weight it was drawn with, and coloured by <see cref="Foreground"/> (inherited, like text).
/// </summary>
public class Icon : Control
{
    private const double GridSize = 20;
    private static readonly Dictionary<string, Geometry> s_geometries = new(StringComparer.Ordinal);

    public static readonly StyledProperty<string?> KindProperty = AvaloniaProperty.Register<Icon, string?>(nameof(Kind));

    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<Icon, double>(nameof(Size), 16);

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextBlock.ForegroundProperty.AddOwner<Icon>();

    static Icon()
    {
        AffectsRender<Icon>(KindProperty, ForegroundProperty);
        AffectsMeasure<Icon>(SizeProperty);
    }

    /// <summary>The icon's name: "Search", "GitRepos"...</summary>
    public string? Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double Size
    {
        get => GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>True when the app has an icon with that name.</summary>
    public static bool Exists(string kind) => IconPaths.All.ContainsKey(kind);

    public override void Render(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Draw(context, Kind, Foreground, new Rect(Bounds.Size).CenterRect(new Rect(0, 0, Size, Size)));
    }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    internal static void Draw(DrawingContext context, string? kind, IBrush? brush, Rect place)
    {
        if (kind is null || brush is null || Geometry(kind) is not { } geometry)
        {
            return;
        }

        var scale = place.Width / GridSize;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(place.X, place.Y)))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }

    private static Geometry? Geometry(string kind)
    {
        if (!s_geometries.TryGetValue(kind, out var geometry) && IconPaths.All.TryGetValue(kind, out var path))
        {
            // F1: the non-zero fill rule, SVG's default.
            geometry = StreamGeometry.Parse("F1 " + path);
            s_geometries[kind] = geometry;
        }

        return geometry;
    }
}
