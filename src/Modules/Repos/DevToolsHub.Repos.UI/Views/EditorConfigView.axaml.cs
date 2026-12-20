using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class EditorConfigView : UserControl
{
    public EditorConfigView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is EditorConfigViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
