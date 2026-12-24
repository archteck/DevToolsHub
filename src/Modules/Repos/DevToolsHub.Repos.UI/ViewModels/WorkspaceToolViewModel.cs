using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>
/// What the repository tools share: the workspace folder (picked here, in the side bar or in any other tool),
/// a scan the first time the tool is shown, and a new scan when the workspace changes.
/// </summary>
public abstract partial class WorkspaceToolViewModel : ObservableObject, IDisposable
{
    private bool _started;
    private bool _closed;
    private CancellationTokenSource? _scan;
    private ToolTarget? _target;

    // A folder outside the workspace that another tool asked to see: only this one goes there.
    private string? _visited;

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
    private bool _isScanning;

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
            OnShownAgain();
            return;
        }

        _started = true;
        if (!string.IsNullOrWhiteSpace(Folder))
        {
            await ScanAsync().ConfigureAwait(true);
        }
    }

    /// <summary>The tool is on screen again, with what its last scan found.</summary>
    protected virtual void OnShownAgain()
    {
    }

    /// <summary>
    /// For a tool that others open at what they found: shows the target now, or when a scan has it. The folder changes, only
    /// in this tool, when the target isn't in it.
    /// </summary>
    protected async Task ShowTargetAsync(ToolTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        if (string.IsNullOrWhiteSpace(Folder) || !Workspace.IsIn(target.Folder, Folder))
        {
            _scan?.Cancel();
            Folder = _visited = target.Folder;
        }
        else if (HasScanned && !IsBusy && TryShow(target))
        {
            _target = null;
            return;
        }

        // The first scan, or the one in progress, shows it when it ends.
        if (_started && !IsBusy)
        {
            await ScanAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Goes to what another tool asked for. False when the last scan doesn't have it.</summary>
    protected virtual bool TryShow(ToolTarget target) => false;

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
        var wanted = _target;
        if (string.IsNullOrEmpty(folder))
        {
            Summary = "Pick the folder that holds your repositories.";
            return;
        }

        if (!Directory.Exists(folder))
        {
            _target = null;
            Summary = $"{folder} doesn't exist.";
            return;
        }

        folder = Path.GetFullPath(folder);
        Folder = folder;
        if (!Workspace.SamePath(folder, _visited))
        {
            Host.Workspace.SetFolder(folder);
        }

        IsBusy = true;
        IsScanning = true;
        _scan = new CancellationTokenSource();
        try
        {
            await ScanCoreAsync(folder, _scan.Token).ConfigureAwait(true);
            HasScanned = true;
            OnScanned();
            if (_target is { } target && Workspace.IsIn(target.Folder, folder))
            {
                wanted = target;
                if (!TryShow(target) && target.Item is not null)
                {
                    Host.Notifier.ShowInfo("It isn't there any more: this is what there is now.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Summary = "The scan stopped: " + ex.Message;
            Host.Notifier.ShowError(Summary);
        }
        catch (OperationCanceledException)
        {
            Summary = "Scan cancelled: what shows is from before, or only a part.";
        }
        finally
        {
            _scan.Dispose();
            _scan = null;
            IsScanning = false;
            IsBusy = false;
        }

        // Another folder was asked for while this one was being read.
        var again = _target is not null && _target != wanted && !_closed;
        if (again)
        {
            await ScanAsync().ConfigureAwait(true);
        }
        else
        {
            _target = null;
        }
    }

    /// <summary>The tool was closed: a scan still running stops, and lets go of its token by itself.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closed = true;
            _scan?.Cancel();
        }
    }

    /// <summary>Stops the scan (the Cancel button that takes Scan's place, or Esc).</summary>
    [RelayCommand]
    private void CancelScan() => _scan?.Cancel();

    protected abstract Task ScanCoreAsync(string folder, CancellationToken cancellationToken);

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

    /// <summary>Opens a source file in the editor picked in the stack trace tool, or in the first one installed.</summary>
    protected Task OpenAtLineAsync(string path, int line, Func<IReadOnlyList<CodeOpener>> findEditors) => CodeEditors.OpenAtLineAsync(Host, path, line, findEditors);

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
