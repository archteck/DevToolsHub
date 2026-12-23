using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Threading;

namespace DevToolsHub.Controls;

/// <summary>
/// The small button next to a value that copies it, and shows a tick for a moment. The command that copies is set once
/// for a whole view, with <c>hub:CopyButton.CopyCommand</c>.
/// </summary>
[PseudoClasses(":copied")]
public sealed class CopyButton : Button
{
    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(1.4);
    private DispatcherTimer? _timer;

    /// <summary>Copies the text it gets as the parameter; inherited by everything inside a control.</summary>
    public static readonly AttachedProperty<ICommand?> CopyCommandProperty =
        AvaloniaProperty.RegisterAttached<CopyButton, Control, ICommand?>("CopyCommand", inherits: true);

    public static readonly StyledProperty<string?> TextProperty = AvaloniaProperty.Register<CopyButton, string?>(nameof(Text));

    public static readonly StyledProperty<string?> WhatProperty = AvaloniaProperty.Register<CopyButton, string?>(nameof(What));

    /// <summary>What it copies.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The name of the value, for the tip and screen readers: "Copy SHA-256".</summary>
    public string? What
    {
        get => GetValue(WhatProperty);
        set => SetValue(WhatProperty, value);
    }

    public static ICommand? GetCopyCommand(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(CopyCommandProperty);
    }

    public static void SetCopyCommand(Control control, ICommand? value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(CopyCommandProperty, value);
    }

    public CopyButton() => SetNames(null);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == WhatProperty)
        {
            SetNames(change.GetNewValue<string?>());
        }
        else if (change.Property == TextProperty)
        {
            IsVisible = !string.IsNullOrEmpty(change.GetNewValue<string?>());
        }
    }

    protected override void OnClick()
    {
        base.OnClick();
        if (GetCopyCommand(this) is not { } copy || !copy.CanExecute(Text))
        {
            return;
        }

        copy.Execute(Text);
        PseudoClasses.Set(":copied", true);
        _timer ??= new DispatcherTimer(s_tick, DispatcherPriority.Background, (_, _) => Untick());
        _timer.Stop();
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Untick();
    }

    private void Untick()
    {
        _timer?.Stop();
        PseudoClasses.Set(":copied", false);
    }

    private void SetNames(string? what)
    {
        var name = string.IsNullOrEmpty(what) ? "Copy" : $"Copy {what}";
        AutomationProperties.SetName(this, name);
        ToolTip.SetTip(this, name);
    }
}
