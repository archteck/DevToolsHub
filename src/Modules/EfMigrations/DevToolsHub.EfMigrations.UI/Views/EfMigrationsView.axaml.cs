using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DevToolsHub.EfMigrations.UI.ViewModels;

namespace DevToolsHub.EfMigrations.UI.Views;

public partial class EfMigrationsView : UserControl
{
    private EfMigrationsViewModel? _subscribed;

    public EfMigrationsView() => InitializeComponent();

    private EfMigrationsViewModel? ViewModel => DataContext as EfMigrationsViewModel;

    private TopLevel? Top => TopLevel.GetTopLevel(this);

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (ViewModel is not { } vm)
        {
            return;
        }

        if (_subscribed != vm)
        {
            _subscribed = vm;
            // Keep the newest output in view.
            vm.Log.CollectionChanged += (_, args) =>
            {
                if (args.Action == NotifyCollectionChangedAction.Add)
                {
                    Dispatcher.UIThread.Post(() => LogScroller.ScrollToEnd(), DispatcherPriority.Background);
                }
            };
        }

        await vm.InitializeAsync();
    }

    private async void BrowseRoot_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm || Top is not { } top)
        {
            return;
        }

        var options = new FolderPickerOpenOptions { Title = "Pick the folder that holds your repositories", AllowMultiple = false };
        if (!string.IsNullOrWhiteSpace(vm.ProjectRoot) && Directory.Exists(vm.ProjectRoot))
        {
            options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(vm.ProjectRoot);
        }

        var folders = await top.StorageProvider.OpenFolderPickerAsync(options);
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            vm.ProjectRoot = path;
            await vm.ScanCommand.ExecuteAsync(null);
        }
    }

    private async void OpenProjectFolder_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { OpenContext: { } item } vm && Top is { } top
            && !await top.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(item.Project.Directory)))
        {
            vm.StatusMessage = $"Couldn't open {item.Project.Directory}.";
        }
    }

    private async void OpenMigrationFile_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { MigrationCodePath: { } path } vm && Top is { } top
            && !await top.Launcher.LaunchFileInfoAsync(new FileInfo(path)))
        {
            vm.StatusMessage = $"Couldn't open {path}.";
        }
    }

    private async void CopyCommand_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { LastCommand: { } command } vm)
        {
            await CopyAsync(command);
            vm.StatusMessage = "Copied the command. A connection string you typed shows as ***.";
        }
    }

    private async void CopyLog_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm)
        {
            await CopyAsync(vm.LogText());
            vm.StatusMessage = "Copied the output.";
        }
    }

    private async void CopyScript_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { HasScript: true } vm)
        {
            await CopyAsync(vm.ScriptText);
            vm.StatusMessage = "Copied the SQL script.";
        }
    }

    private async void SaveScript_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { HasScript: true } vm || Top is not { } top)
        {
            return;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the SQL script",
            SuggestedFileName = $"{vm.OpenContext?.Context.Name ?? "migrations"}.sql",
            DefaultExtension = "sql",
            FileTypeChoices = [new FilePickerFileType("SQL script") { Patterns = ["*.sql"] }, FilePickerFileTypes.All],
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            await vm.SaveScriptAsync(path);
        }
    }

    private async Task CopyAsync(string text)
    {
        if (Top?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }
}
