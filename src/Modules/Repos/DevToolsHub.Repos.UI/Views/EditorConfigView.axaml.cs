using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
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

    /// <summary>What the button is about to change in the file is the thing to look at next.</summary>
    private void ShowChanges_OnClick(object? sender, RoutedEventArgs e) => ChangesTab.IsChecked = true;
}
