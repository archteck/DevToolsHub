using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using DevToolsHub.ViewModels;

namespace DevToolsHub.Views;

/// <summary>One solution, with what the tools find in it. It is read when the page shows, and only again if its files changed.</summary>
public partial class SolutionView : UserControl
{
    private bool _attached;

    public SolutionView()
    {
        InitializeComponent();
        ChoiceList.Tapped += (_, _) => Pick();
        ChoiceList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Pick();
                e.Handled = true;
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Follow();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty)
        {
            Follow();
        }
    }

    private void Pick()
    {
        if (ChoiceList.SelectedItem is SolutionChoice choice && DataContext is SolutionViewModel vm)
        {
            ChoiceList.SelectedItem = null;
            vm.PickCommand.Execute(choice);
        }
    }

    private async void Follow()
    {
        if (_attached && IsVisible && DataContext is SolutionViewModel vm)
        {
            // For F5 and Esc.
            Focus();
            await vm.ShowAsync();
        }
    }
}
