using Avalonia;
using Avalonia.Controls;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Repos.UI.Views;

public partial class LaunchSettingsView : UserControl
{
    public LaunchSettingsView() => InitializeComponent();

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is LaunchSettingsViewModel vm)
        {
            await vm.StartAsync();
        }
    }
}
