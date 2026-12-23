using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using DevToolsHub.Abstractions;
using DevToolsHub.Views;

namespace DevToolsHub.Services;

/// <summary>File pickers of the main window.</summary>
public sealed class DialogService(Func<TopLevel?> topLevel, Func<string?>? workspaceFolder = null) : IDialogService
{
    /// <summary>Pickers open in the workspace (the folder of the user's repositories) unless the tool names another folder.</summary>
    private async Task<IStorageFolder?> StartAsync(TopLevel top, string? folder)
    {
        folder = !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) ? folder : workspaceFolder?.Invoke();
        return folder is not null && Directory.Exists(folder) ? await top.StorageProvider.TryGetFolderFromPathAsync(folder) : null;
    }

    public async Task<string?> OpenFileAsync(string title, IReadOnlyList<FileFilter>? filters = null) =>
        await PickAsync(title, filters, multiple: false) is [var path, ..] ? path : null;

    public Task<IReadOnlyList<string>> OpenFilesAsync(string title, IReadOnlyList<FileFilter>? filters = null) => PickAsync(title, filters, multiple: true);

    private async Task<IReadOnlyList<string>> PickAsync(string title, IReadOnlyList<FileFilter>? filters, bool multiple)
    {
        if (topLevel() is not { } top)
        {
            return [];
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = multiple,
            FileTypeFilter = ToFileTypes(filters),
            SuggestedStartLocation = await StartAsync(top, null),
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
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
            SuggestedStartLocation = await StartAsync(top, null),
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string title, string? startFolder = null)
    {
        if (topLevel() is not { } top)
        {
            return null;
        }

        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false, SuggestedStartLocation = await StartAsync(top, startFolder) };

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
            : File.Exists(path) && !ProgramFiles.IsProgram(path) && await top.Launcher.LaunchFileInfoAsync(new FileInfo(path));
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
    IWorkspace? workspace = null, IToolOpener? tools = null) : IToolHost
{
    public IToolOpener Tools { get; } = tools ?? new NoTools();

    public IWorkspace Workspace { get; } = workspace ?? new Workspace();

    public IGlobalShortcuts Shortcuts { get; } = shortcuts;

    public ISettingsStore Settings { get; } = settings;

    public IDialogService Dialogs { get; } = dialogs;

    public IClipboardService Clipboard { get; } = clipboard;

    public INotifier Notifier { get; } = notifier;

    /// <summary>The same host for one tool, with its own view of the workspace (let go when the tool closes).</summary>
    public ToolHost WithWorkspace(IWorkspace toolWorkspace) => new(Settings, Dialogs, Clipboard, Notifier, Shortcuts, toolWorkspace, Tools);

    /// <summary>For a host without a window around it.</summary>
    private sealed class NoTools : IToolOpener
    {
        public Task OpenAsync(ToolTarget target) => Task.CompletedTask;

        public void OpenText(string toolId, string text)
        {
            // Nowhere to open it.
        }
    }
}
