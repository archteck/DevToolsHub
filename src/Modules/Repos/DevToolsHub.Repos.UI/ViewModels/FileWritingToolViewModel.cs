using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A workspace tool that writes files of a repository: all of them or none, with Undo while it is open.</summary>
public abstract partial class FileWritingToolViewModel(IToolHost host) : WorkspaceToolViewModel(host)
{
    /// <summary>The files written last, to undo them.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanUndo), nameof(UndoText))]
    private FileBatch? _lastWrite;

    public bool CanUndo => LastWrite is not null;

    public string UndoText => LastWrite is null ? string.Empty : $"Undo ({SolutionRowViewModel.Plural(LastWrite.Count, "file")})";

    /// <summary>False, with a message, when nothing was written.</summary>
    protected async Task<bool> WriteAsync(IReadOnlyList<FileChange> changes, string done)
    {
        try
        {
            LastWrite = await FileBatch.WriteAsync(changes).ConfigureAwait(true);
            Host.Notifier.ShowInfo(done);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't write: " + ex.Message);
            return false;
        }
    }

    /// <summary>After an undo: read the files again.</summary>
    protected abstract Task AfterUndoAsync();

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (LastWrite is not { } batch || IsBusy)
        {
            return;
        }

        try
        {
            var edited = batch.Undo();
            if (edited.Count > 0)
            {
                Host.Notifier.ShowError($"Not undone: {string.Join(", ", edited)} changed since. Use git to go back.");
                return;
            }

            LastWrite = null;
            Host.Notifier.ShowInfo($"Put {SolutionRowViewModel.Plural(batch.Count, "file")} back as before.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't undo: " + ex.Message);
        }

        await AfterUndoAsync().ConfigureAwait(true);
    }
}
