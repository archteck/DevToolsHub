using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class NuGetConfigView : UserControl
{
    public NuGetConfigView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is NuGetConfigViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
