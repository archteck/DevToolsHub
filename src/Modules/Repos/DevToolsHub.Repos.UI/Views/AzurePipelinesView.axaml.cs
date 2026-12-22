using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class AzurePipelinesView : UserControl
{
    public AzurePipelinesView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is AzurePipelinesViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
