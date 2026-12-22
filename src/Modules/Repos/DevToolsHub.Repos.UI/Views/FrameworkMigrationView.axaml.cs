using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class FrameworkMigrationView : UserControl
{
    public FrameworkMigrationView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is FrameworkMigrationViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
