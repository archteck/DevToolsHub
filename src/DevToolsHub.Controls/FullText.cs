using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace DevToolsHub.Controls;

/// <summary>A text cut with "..." shows whole in a tooltip, in every tool, unless the control says something better.</summary>
public static class FullText
{
    private static readonly AttachedProperty<string?> s_ownTip = AvaloniaProperty.RegisterAttached<TextBlock, string?>("OwnTip", typeof(FullText));

    private static bool s_enabled;

    /// <summary>Called once, when the app starts.</summary>
    public static void Enable()
    {
        if (!s_enabled)
        {
            s_enabled = true;
            InputElement.PointerEnteredEvent.AddClassHandler<TextBlock>((text, _) => Update(text));
        }
    }

    internal static void Update(TextBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var tip = ToolTip.GetTip(block);
        var own = block.GetValue(s_ownTip);
        if (tip is not null && !ReferenceEquals(tip, own))
        {
            return;
        }

        var full = IsCut(block) ? TipFor(block.Text!, Around(block)) : null;
        if (full == own)
        {
            return;
        }

        block.SetValue(s_ownTip, full);
        ToolTip.SetTip(block, full);
    }

    /// <summary>The text, then what a control around it already says; nothing when that has the text or isn't a text.</summary>
    internal static string? TipFor(string text, object? around) => around switch
    {
        null => text,
        string said when !said.Contains(text, StringComparison.Ordinal) => text + "\n" + said,
        _ => null,
    };

    private static bool IsCut(TextBlock block) =>
        !string.IsNullOrEmpty(block.Text) && block.TextLayout.TextLines.Any(l => l.HasCollapsed);

    private static object? Around(TextBlock block)
    {
        foreach (var parent in block.GetVisualAncestors().OfType<Control>())
        {
            if (ToolTip.GetTip(parent) is { } tip)
            {
                return tip;
            }
        }

        return null;
    }
}
