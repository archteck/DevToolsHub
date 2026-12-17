using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DevToolsHub.Packages.UI.ViewModels;

namespace DevToolsHub.Packages.UI.Views;

public partial class PackagesView : UserControl
{
    public PackagesView()
    {
        InitializeComponent();
    }

    private PackagesViewModel? ViewModel => DataContext as PackagesViewModel;

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is { } vm)
        {
            await vm.InitializeAsync();
        }
    }

    private async void BrowseRoot_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm
            && await vm.Host.Dialogs.PickFolderAsync("Pick the folder with your projects", vm.ProjectRoot) is { } path)
        {
            vm.ProjectRoot = path;
            await vm.ScanCommand.ExecuteAsync(null);
        }
    }

    private async void OpenFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: SlotViewModel slot } || ViewModel is not { } vm)
        {
            return;
        }

        var path = slot.Slot.Location?.FilePath ?? slot.Slot.DeclaredIn;
        if (!await vm.Host.Dialogs.OpenInSystemAsync(path))
        {
            vm.StatusMessage = $"Couldn't open {path}.";
        }
    }

    private async void OpenNuGet_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { SelectedPackageUrl: { } url } vm
            && (TopLevel.GetTopLevel(this) is not { } top || !await top.Launcher.LaunchUriAsync(url)))
        {
            vm.StatusMessage = $"Couldn't open {url}.";
        }
    }
}
