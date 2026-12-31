using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace DevToolsHub.Controls;

/// <summary>The title of a column that orders the table: a click orders by it, another the other way round, a third as it was before.</summary>
public sealed class SortTitle : Button
{
    public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<SortTitle, string>(nameof(Text), string.Empty);

    public static readonly StyledProperty<string> ColumnProperty = AvaloniaProperty.Register<SortTitle, string>(nameof(Column), string.Empty);

    public static readonly StyledProperty<TableSort?> SortProperty = AvaloniaProperty.Register<SortTitle, TableSort?>(nameof(Sort));

    public static readonly StyledProperty<bool> DescendsFirstProperty = AvaloniaProperty.Register<SortTitle, bool>(nameof(DescendsFirst));

    private readonly TextBlock _title = new() { Classes = { "Section" }, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>Always there, so that a title says it can be clicked and its column keeps its width.</summary>
    private readonly TextBlock _arrow = new() { Classes = { "Section", "Arrow" } };
    private TableSort? _followed;

    public SortTitle()
    {
        Classes.AddRange(["Subtle", "Order", "SortTitle"]);

        // A long title in a narrow column is cut; the arrow stays.
        DockPanel.SetDock(_arrow, Dock.Right);
        Content = new DockPanel { Children = { _arrow, _title } };
    }

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The name that the tool knows the column by.</summary>
    public string Column
    {
        get => GetValue(ColumnProperty);
        set => SetValue(ColumnProperty, value);
    }

    public TableSort? Sort
    {
        get => GetValue(SortProperty);
        set => SetValue(SortProperty, value);
    }

    /// <summary>The first click puts the biggest, or the newest, on top.</summary>
    public bool DescendsFirst
    {
        get => GetValue(DescendsFirstProperty);
        set => SetValue(DescendsFirstProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnClick()
    {
        base.OnClick();
        Sort?.Toggle(Column, DescendsFirst);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == SortProperty && VisualRoot is not null)
        {
            Follow(Sort);
        }
        else if (change.Property == TextProperty || change.Property == ColumnProperty)
        {
            Write();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(Sort);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Follow(null);
    }

    /// <summary>The tool lives longer than its view: a title that isn't on screen lets go of it.</summary>
    private void Follow(TableSort? sort)
    {
        if (_followed is not null)
        {
            _followed.PropertyChanged -= OnSorted;
        }

        _followed = sort;
        if (sort is not null)
        {
            sort.PropertyChanged += OnSorted;
        }

        Write();
    }

    private void OnSorted(object? sender, PropertyChangedEventArgs e) => Write();

    private void Write()
    {
        var isSorted = _followed is { } sort && sort.Column == Column;
        var isDescending = _followed?.IsDescending == true;
        _title.Text = Text;
        _arrow.Text = !isSorted ? "↕" : isDescending ? "↓" : "↑";
        _title.Classes.Set("Sorted", isSorted);
        _arrow.Classes.Set("Sorted", isSorted);
        ToolTip.SetTip(this, !isSorted ? "Order by this" : isDescending == DescendsFirst ? "Order the other way round" : "Back to the usual order");
        AutomationProperties.SetName(this, $"Order by {Text}" + (isSorted ? isDescending ? ", descending" : ", ascending" : string.Empty));
    }
}
