using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>
/// What the repository tools share: the workspace folder (picked here, in the side bar or in any other tool),
/// a scan the first time the tool is shown, and a new scan when the workspace changes.
/// </summary>
public abstract partial class WorkspaceToolViewModel : ObservableObject
{
    private bool _started;

    protected WorkspaceToolViewModel(IToolHost host)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        Folder = host.Workspace.Folder;
        host.Workspace.FolderChanged += OnWorkspaceChanged;
    }

    protected IToolHost Host { get; }

    [ObservableProperty]
    private string? _folder;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>True once a scan finished: the empty-state text gives way to the results.</summary>
    [ObservableProperty]
    private bool _hasScanned;

    /// <summary>The first time the tool is shown: scan the workspace, if there is one.</summary>
    public async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        if (!string.IsNullOrWhiteSpace(Folder))
        {
            await ScanAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task BrowseAsync()
    {
        if (await Host.Dialogs.PickFolderAsync("The folder that holds your repositories", Folder).ConfigureAwait(true) is { } folder)
        {
            Folder = folder;
            await ScanAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var folder = Folder?.Trim().Trim('"');
        if (string.IsNullOrEmpty(folder))
        {
            Summary = "Pick the folder that holds your repositories.";
            return;
        }

        if (!Directory.Exists(folder))
        {
            Summary = $"{folder} doesn't exist.";
            return;
        }

        folder = Path.GetFullPath(folder);
        Folder = folder;
        Host.Workspace.SetFolder(folder);
        IsBusy = true;
        try
        {
            await ScanCoreAsync(folder).ConfigureAwait(true);
            HasScanned = true;
            OnScanned();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Summary = "The scan stopped: " + ex.Message;
            Host.Notifier.ShowError(Summary);
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected abstract Task ScanCoreAsync(string folder);

    /// <summary>After a scan, once <see cref="HasScanned"/> is set.</summary>
    protected virtual void OnScanned()
    {
    }

    [RelayCommand]
    private async Task OpenPathAsync(string? path)
    {
        if (!string.IsNullOrEmpty(path) && !await Host.Dialogs.OpenInSystemAsync(path).ConfigureAwait(true))
        {
            Host.Notifier.ShowError($"Couldn't open {path}.");
        }
    }

    [RelayCommand]
    private async Task CopyTextAsync(string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            await Host.Clipboard.SetTextAsync(text).ConfigureAwait(true);
            Host.Notifier.ShowInfo(text.Length > 80 ? $"Copied {text.Length:N0} characters." : $"Copied {text}");
        }
    }

    private async void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        var folder = Host.Workspace.Folder;
        if (folder is null || Workspace.SamePath(folder, Folder))
        {
            return;
        }

        Folder = folder;
        if (_started && !IsBusy)
        {
            await ScanAsync().ConfigureAwait(true);
        }
    }
}
