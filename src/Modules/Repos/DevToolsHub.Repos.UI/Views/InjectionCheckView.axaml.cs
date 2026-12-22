using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class InjectionCheckView : UserControl
{
    public InjectionCheckView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is InjectionCheckViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
