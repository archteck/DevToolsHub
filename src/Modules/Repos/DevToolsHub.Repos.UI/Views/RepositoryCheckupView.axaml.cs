using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class RepositoryCheckupView : UserControl
{
    public RepositoryCheckupView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is RepositoryCheckupViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
