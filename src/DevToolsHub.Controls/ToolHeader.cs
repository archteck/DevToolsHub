using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Metadata;
using Avalonia.VisualTree;

namespace DevToolsHub.Controls;

/// <summary>
/// What a tool puts in the window's title row, next to its name: its folder and its main buttons as the content, and
/// the <see cref="Summary"/> of its last scan under the title. It takes no room in the tool itself.
/// </summary>
public sealed class ToolHeader : Control
{
    private ToolHeaderHost? _host;

    /// <summary>Where the headers of the tools inside a control show; set by the window, inherited by the tools.</summary>
    public static readonly AttachedProperty<ToolHeaderHost?> HostProperty =
        AvaloniaProperty.RegisterAttached<ToolHeader, Control, ToolHeaderHost?>("Host", inherits: true);

    public static readonly StyledProperty<string?> SummaryProperty = AvaloniaProperty.Register<ToolHeader, string?>(nameof(Summary));

    public static readonly StyledProperty<bool> IsBusyProperty = AvaloniaProperty.Register<ToolHeader, bool>(nameof(IsBusy));

    public static readonly StyledProperty<Control?> ActionsProperty = AvaloniaProperty.Register<ToolHeader, Control?>(nameof(Actions));

    public string? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    /// <summary>Shows the thin progress line under the title row.</summary>
    public bool IsBusy
    {
        get => GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    [Content]
    public Control? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    public static ToolHeaderHost? GetHost(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(HostProperty);
    }

    public static void SetHost(Control control, ToolHeaderHost? value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(HostProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == ActionsProperty && change.GetNewValue<Control?>() is { } actions)
        {
            // The buttons live in the window's title row, but they are the tool's: its view model stays theirs.
            actions[!DataContextProperty] = this[!DataContextProperty];
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _host = GetHost(this);
        _host?.Show(this, this.FindAncestorOfType<UserControl>()?.KeyBindings ?? []);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _host?.Hide(this);
        _host = null;
    }
}

/// <summary>The place in the window's title row where the open tool's <see cref="ToolHeader"/> shows.</summary>
public sealed class ToolHeaderHost : ContentControl
{
    private readonly List<IDisposable> _bindings = [];
    private ToolHeader? _current;

    public static readonly StyledProperty<string?> SummaryProperty = ToolHeader.SummaryProperty.AddOwner<ToolHeaderHost>();

    public static readonly StyledProperty<bool> IsBusyProperty = ToolHeader.IsBusyProperty.AddOwner<ToolHeaderHost>();

    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<ToolHeaderHost, string?>(nameof(Icon));

    public static readonly StyledProperty<string?> GroupProperty = AvaloniaProperty.Register<ToolHeaderHost, string?>(nameof(Group));

    /// <summary>The open tool's icon, for its empty panes.</summary>
    public string? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    public string? Group
    {
        get => GetValue(GroupProperty);
        set => SetValue(GroupProperty, value);
    }

    public string? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public bool IsBusy
    {
        get => GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ContentControl);

    /// <summary>Shows a tool's header; <paramref name="keys"/> are the tool's own keys (F5, Esc...), so they work from here too.</summary>
    internal void Show(ToolHeader header, IReadOnlyList<KeyBinding> keys)
    {
        Clear();
        _current = header;
        _bindings.Add(Bind(SummaryProperty, header.GetObservable(ToolHeader.SummaryProperty)));
        _bindings.Add(Bind(IsBusyProperty, header.GetObservable(ToolHeader.IsBusyProperty)));
        KeyBindings.AddRange(keys);
        Content = header.Actions;
    }

    /// <summary>The next tool may have taken the place already: then there is nothing to clear.</summary>
    internal void Hide(ToolHeader header)
    {
        if (ReferenceEquals(_current, header))
        {
            Clear();
        }
    }

    private void Clear()
    {
        foreach (var binding in _bindings)
        {
            binding.Dispose();
        }

        _bindings.Clear();
        KeyBindings.Clear();
        Content = null;
        _current = null;
    }
}
