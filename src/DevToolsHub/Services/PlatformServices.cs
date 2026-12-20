using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using DevToolsHub.Abstractions;
using DevToolsHub.Views;

namespace DevToolsHub.Services;

/// <summary>File pickers of the main window.</summary>
public sealed class DialogService(Func<TopLevel?> topLevel) : IDialogService
{
    public async Task<string?> OpenFileAsync(string title, IReadOnlyList<FileFilter>? filters = null)
    {
        if (topLevel() is not { } top)
        {
            return null;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = ToFileTypes(filters),
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FileFilter>? filters = null)
    {
        if (topLevel() is not { } top)
        {
            return null;
        }

        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            FileTypeChoices = ToFileTypes(filters),
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string title, string? startFolder = null)
    {
        if (topLevel() is not { } top)
        {
            return null;
        }

        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
        if (startFolder is not null && Directory.Exists(startFolder))
        {
            options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(startFolder);
        }

        var folders = await top.StorageProvider.OpenFolderPickerAsync(options);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    public async Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> buttons, int defaultIndex = 0, int accentIndex = 0)
    {
        if (topLevel() is not Window owner)
        {
            return -1;
        }

        return await new ChoiceDialog(title, message, buttons, defaultIndex, accentIndex).ShowDialog<int?>(owner) ?? -1;
    }

    public async Task<bool> OpenInSystemAsync(string path)
    {
        if (topLevel() is not { } top)
        {
            return false;
        }

        if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(path, UriKind.Absolute, out var uri))
        {
            return await top.Launcher.LaunchUriAsync(uri);
        }

        return Directory.Exists(path)
            ? await top.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path))
            : File.Exists(path) && await top.Launcher.LaunchFileInfoAsync(new FileInfo(path));
    }

    private static List<FilePickerFileType>? ToFileTypes(IReadOnlyList<FileFilter>? filters) =>
        filters is null ? null : [.. filters.Select(f => new FilePickerFileType(f.Name) { Patterns = [.. f.Patterns] })];
}

public sealed class ClipboardService(Func<TopLevel?> topLevel) : IClipboardService
{
    public async Task SetTextAsync(string text)
    {
        if (topLevel()?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    public async Task<string?> GetTextAsync() =>
        topLevel()?.Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null;
}

/// <summary>What every module gets from the shell.</summary>
public sealed class ToolHost(ISettingsStore settings, IDialogService dialogs, IClipboardService clipboard, INotifier notifier, IGlobalShortcuts shortcuts,
    IWorkspace? workspace = null) : IToolHost
{
    public IWorkspace Workspace { get; } = workspace ?? new Workspace();

    public IGlobalShortcuts Shortcuts { get; } = shortcuts;

    public ISettingsStore Settings { get; } = settings;

    public IDialogService Dialogs { get; } = dialogs;

    public IClipboardService Clipboard { get; } = clipboard;

    public INotifier Notifier { get; } = notifier;
}
