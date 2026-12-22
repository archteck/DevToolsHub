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
    private CancellationTokenSource? _scan;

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
        IsScanning = true;
        _scan = new CancellationTokenSource();
        try
        {
            await ScanCoreAsync(folder, _scan.Token).ConfigureAwait(true);
            HasScanned = true;
            OnScanned();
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
    protected async Task OpenAtLineAsync(string path, int line, Func<IReadOnlyList<CodeOpener>> findEditors)
    {
        var saved = Host.Settings.Load(StackTraceViewModel.SettingsId, StackTraceJsonContext.Default.StackTraceToolSettings)?.Editor;
        var editors = await Task.Run(findEditors).ConfigureAwait(true);
        var editor = saved is null ? editors.Count > 0 ? editors[0] : null : editors.FirstOrDefault(e => e.Name == saved);
        if (!(editor?.Open(path, line) ?? await Host.Dialogs.OpenInSystemAsync(path).ConfigureAwait(true)))
        {
            Host.Notifier.ShowError($"Couldn't open {path}.");
        }
        else if (editor is null)
        {
            Host.Notifier.ShowInfo($"Opened {Path.GetFileName(path)}: go to line {line}.");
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
