using Avalonia;
using Avalonia.Controls;
using DevToolsHub.ViewModels;

namespace DevToolsHub.Views;

/// <summary>The first page: how the workspace is, and the tools used most. It reads the workspace only while it shows.</summary>
public partial class HomeView : UserControl
{
    private bool _attached;

    public HomeView() => InitializeComponent();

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
        Follow();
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

    private async void Follow()
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (_attached && IsVisible)
        {
            await vm.Home.ShowAsync();
        }
        else
        {
            vm.Home.Hide();
        }
    }
}
