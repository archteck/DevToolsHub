using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class DotnetUpgradeView : UserControl
{
    public DotnetUpgradeView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is DotnetUpgradeViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
