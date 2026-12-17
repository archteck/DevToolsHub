using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.Controls;

/// <summary>A diff line's text, with the words that changed on a stronger background.</summary>
public sealed class DiffTextBlock : TextBlock
{
    public static readonly StyledProperty<DiffLine?> LineProperty =
        AvaloniaProperty.Register<DiffTextBlock, DiffLine?>(nameof(Line));

    private static readonly IBrush s_added = new SolidColorBrush(Color.FromArgb(0x66, 0x22, 0xC5, 0x5E));
    private static readonly IBrush s_removed = new SolidColorBrush(Color.FromArgb(0x66, 0xEF, 0x44, 0x44));

    public DiffLine? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(TextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == LineProperty)
        {
            Build(Line);
        }
    }

    private void Build(DiffLine? line)
    {
        Inlines?.Clear();
        if (line?.Segments is not { } segments)
        {
            Text = line?.Text;
            return;
        }

        Text = null;
        Inlines ??= [];
        var strong = line.Kind == DiffKind.Added ? s_added : s_removed;
        foreach (var segment in segments)
        {
            Inlines.Add(segment.Changed ? new Run(segment.Text) { Background = strong } : new Run(segment.Text));
        }
    }
}
