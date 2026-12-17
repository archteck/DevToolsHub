using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DevToolsHub.Secrets.UI.ViewModels;

namespace DevToolsHub.Secrets.UI.Views;

public partial class SecretsView : UserControl
{
    public SecretsView()
    {
        InitializeComponent();
    }

    private SecretsViewModel? ViewModel => DataContext as SecretsViewModel;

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
            && await vm.Host.Dialogs.PickFolderAsync("Pick the folder that holds your repositories", vm.ProjectRoot) is { } path)
        {
            vm.ProjectRoot = path;
            await vm.ScanCommand.ExecuteAsync(null);
        }
    }

    private async void OpenFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
        {
            return;
        }

        // The store's folder when it exists, else the folder that holds every store.
        var folder = vm.StorePath is { } path ? Path.GetDirectoryName(path) : null;
        if (folder is null || !Directory.Exists(folder))
        {
            folder = vm.SecretsRoot;
        }

        if (!Directory.Exists(folder))
        {
            vm.StatusMessage = $"{folder} doesn't exist yet: save a secret first.";
            return;
        }

        if (!await vm.Host.Dialogs.OpenInSystemAsync(folder))
        {
            vm.StatusMessage = $"Couldn't open {folder}.";
        }
    }

    private async void CopyValue_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SecretEntryViewModel entry } && ViewModel is { } vm)
        {
            await vm.Host.Clipboard.SetTextAsync(entry.Value);
            vm.StatusMessage = $"Copied the value of {entry.Key}.";
        }
    }

    private async void CopyJson_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            await vm.Host.Clipboard.SetTextAsync(vm.ExportJson());
            vm.StatusMessage = "Copied the secrets as JSON.";
        }
    }

    private async void CopyEnv_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            await vm.Host.Clipboard.SetTextAsync(vm.ExportEnvironment());
            vm.StatusMessage = "Copied the secrets as environment variables.";
        }
    }
}
