using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls.Syntax;

namespace DevToolsHub.Controls;

/// <summary>A diff line's text: the colours of the code, and the words that changed on a stronger background.</summary>
public sealed class DiffTextBlock : TextBlock
{
    public static readonly StyledProperty<DiffRow?> RowProperty = AvaloniaProperty.Register<DiffTextBlock, DiffRow?>(nameof(Row));

    private static readonly IBrush s_added = new SolidColorBrush(Color.FromArgb(0x59, 0x22, 0xC5, 0x5E));
    private static readonly IBrush s_removed = new SolidColorBrush(Color.FromArgb(0x4D, 0xEF, 0x44, 0x44));

    public DiffTextBlock() => ActualThemeVariantChanged += (_, _) => Build();

    public DiffRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == RowProperty)
        {
            Build();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // The colours are resources of the view around it.
        Build();
    }

    private void Build()
    {
        Inlines?.Clear();
        if (Row is not { } row || (row.Line.Segments is null && row.Spans.Count == 0))
        {
            Text = Row?.Line.Text;
            return;
        }

        Text = null;
        Inlines ??= [];
        var strong = row.Line.Kind == DiffKind.Added ? s_added : s_removed;
        foreach (var (start, length, kind, changed) in Pieces(row))
        {
            var run = new Run(row.Line.Text.Substring(start, length));
            if (changed)
            {
                run.Background = strong;
            }

            if (kind is { } found && this.TryFindResource($"Syntax{found}Brush", ActualThemeVariant, out var brush) && brush is IBrush colour)
            {
                run.Foreground = colour;
            }

            Inlines.Add(run);
        }
    }

    /// <summary>The line cut where the colour or the change does.</summary>
    internal static IEnumerable<(int Start, int Length, SyntaxKind? Kind, bool Changed)> Pieces(DiffRow row)
    {
        var length = row.Line.Text.Length;
        var kinds = new SyntaxKind?[length];
        foreach (var span in row.Spans)
        {
            Array.Fill(kinds, span.Kind, span.Start, Math.Min(span.Length, length - span.Start));
        }

        var changed = new bool[length];
        var at = 0;
        foreach (var segment in row.Line.Segments ?? [])
        {
            var size = Math.Min(segment.Text.Length, length - at);
            Array.Fill(changed, segment.Changed, at, size);
            at += size;
        }

        var start = 0;
        for (var i = 1; i <= length; i++)
        {
            if (i == length || kinds[i] != kinds[start] || changed[i] != changed[start])
            {
                yield return (start, i - start, kinds[start], changed[start]);
                start = i;
            }
        }
    }
}
