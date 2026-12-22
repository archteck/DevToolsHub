using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class PrCheckView : UserControl
{
    public PrCheckView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is PrCheckViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
