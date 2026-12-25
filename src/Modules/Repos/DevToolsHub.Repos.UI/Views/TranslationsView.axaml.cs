using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class TranslationsView : UserControl
{
    public TranslationsView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is TranslationsViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
