using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace DevToolsHub.Controls;

/// <summary>
/// What a pane shows while it has nothing: the tool's icon, what will be here and how to get it. The content is the
/// button that takes the next step, when there is one.
/// </summary>
public sealed class EmptyState : ContentControl
{
    private readonly List<IDisposable> _bindings = [];

    public static readonly StyledProperty<string?> TitleProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Title));

    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Text));

    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Icon));

    public static readonly StyledProperty<string?> GroupProperty = AvaloniaProperty.Register<EmptyState, string?>(nameof(Group));

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The name of an icon; without one, the icon of the open tool.</summary>
    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>The group whose colour the icon has: the open tool's.</summary>
    public string? Group
    {
        get => GetValue(GroupProperty);
        set => SetValue(GroupProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ToolHeader.GetHost(this) is not { } host)
        {
            return;
        }

        if (!IsSet(IconProperty))
        {
            _bindings.Add(Bind(IconProperty, host.GetObservable(ToolHeaderHost.IconProperty)));
        }

        _bindings.Add(Bind(GroupProperty, host.GetObservable(ToolHeaderHost.GroupProperty)));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        foreach (var binding in _bindings)
        {
            binding.Dispose();
        }

        _bindings.Clear();
    }
}
