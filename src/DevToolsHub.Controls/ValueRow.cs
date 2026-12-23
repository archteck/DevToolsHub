using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace DevToolsHub.Controls;

/// <summary>
/// One value with its name: the name on the left, the value in the middle, whole and easy to select, and a button to
/// copy it. The tools that show values (hashes, dates, a certificate...) all show them this way.
/// </summary>
public sealed class ValueRow : TemplatedControl
{
    /// <summary>The width of the names; inherited, so a view sets it once.</summary>
    public static readonly AttachedProperty<GridLength> LabelWidthProperty =
        AvaloniaProperty.RegisterAttached<ValueRow, Control, GridLength>("LabelWidth", new GridLength(160), inherits: true);

    public static readonly StyledProperty<string?> LabelProperty = AvaloniaProperty.Register<ValueRow, string?>(nameof(Label));

    public static readonly StyledProperty<string?> DetailProperty = AvaloniaProperty.Register<ValueRow, string?>(nameof(Detail));

    public static readonly StyledProperty<string?> ValueProperty = AvaloniaProperty.Register<ValueRow, string?>(nameof(Value));

    public static readonly StyledProperty<string?> CopyTextProperty = AvaloniaProperty.Register<ValueRow, string?>(nameof(CopyText));

    public static readonly StyledProperty<bool> CanCopyProperty = AvaloniaProperty.Register<ValueRow, bool>(nameof(CanCopy), true);

    public static readonly StyledProperty<TextWrapping> WrappingProperty =
        AvaloniaProperty.Register<ValueRow, TextWrapping>(nameof(Wrapping), TextWrapping.Wrap);

    public string? Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>A short note under the value.</summary>
    public string? Detail
    {
        get => GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public string? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>What the button copies when it isn't the text that shows.</summary>
    public string? CopyText
    {
        get => GetValue(CopyTextProperty);
        set => SetValue(CopyTextProperty, value);
    }

    public bool CanCopy
    {
        get => GetValue(CanCopyProperty);
        set => SetValue(CanCopyProperty, value);
    }

    public TextWrapping Wrapping
    {
        get => GetValue(WrappingProperty);
        set => SetValue(WrappingProperty, value);
    }

    public static GridLength GetLabelWidth(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        return control.GetValue(LabelWidthProperty);
    }

    public static void SetLabelWidth(Control control, GridLength value)
    {
        ArgumentNullException.ThrowIfNull(control);
        control.SetValue(LabelWidthProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnApplyTemplate(e);
        if (e.NameScope.Find<Grid>("PART_Grid") is { } grid)
        {
            grid.ColumnDefinitions[0].Bind(ColumnDefinition.WidthProperty, this.GetObservable(LabelWidthProperty));
        }

        ShowCopyText(e.NameScope.Find<CopyButton>("PART_Copy"));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty || change.Property == CopyTextProperty || change.Property == CanCopyProperty)
        {
            ShowCopyText(_copy);
        }
    }

    private CopyButton? _copy;

    private void ShowCopyText(CopyButton? copy)
    {
        _copy = copy;
        if (copy is not null)
        {
            copy.Text = CanCopy ? CopyText ?? Value : null;
            copy.IsVisible = !string.IsNullOrEmpty(copy.Text);
        }
    }
}
