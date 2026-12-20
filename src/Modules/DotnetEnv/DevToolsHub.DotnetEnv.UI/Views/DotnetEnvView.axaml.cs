using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.UI.ViewModels;

namespace DevToolsHub.DotnetEnv.UI.Views;

public partial class DotnetEnvView : UserControl
{
    public DotnetEnvView()
    {
        InitializeComponent();
    }

    private DotnetEnvViewModel? ViewModel => DataContext as DotnetEnvViewModel;

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is not { } vm)
        {
            return;
        }

        vm.ConfirmRemoval = ShowRemovalDialogAsync;
        await vm.InitializeAsync();
    }

    // The view model outlives this view: don't let it hold on to it.
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (ViewModel is { } vm)
        {
            vm.ConfirmRemoval = null;
        }
    }

    private Task<bool> ShowRemovalDialogAsync(RemovalPlan plan) =>
        TopLevel.GetTopLevel(this) is Window owner ? new RemovalDialog(plan).ShowDialog<bool>(owner) : Task.FromResult(false);

    private async void BrowseFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && await PickFolderAsync("Pick a project folder", vm.FolderPath) is { } path)
        {
            vm.FolderPath = path;
            await vm.CheckFolderCommand.ExecuteAsync(null);
        }
    }

    private async void BrowseRoot_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && await PickFolderAsync("Pick the folder that holds your repositories", vm.ProjectRoot) is { } path)
        {
            vm.ProjectRoot = path;
            await vm.ScanCommand.ExecuteAsync(null);
        }
    }

    private Task<string?> PickFolderAsync(string title, string? current) =>
        ViewModel?.Host.Dialogs.PickFolderAsync(title, current) ?? Task.FromResult<string?>(null);
}
