using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class ProjectInventoryView : UserControl
{
    public ProjectInventoryView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is ProjectInventoryViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
