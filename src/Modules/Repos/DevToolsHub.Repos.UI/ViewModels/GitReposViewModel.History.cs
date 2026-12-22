using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>The history of the selected repository, over the lists until it is closed.</summary>
public sealed partial class GitReposViewModel
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowsLists))]
    private GitHistoryViewModel? _history;

    public bool ShowsLists => History is null;

    /// <summary>Shows the commits of a branch, or of the current one when none is given.</summary>
    [RelayCommand]
    private async Task ShowHistoryAsync(BranchRowViewModel? branch)
    {
        if (SelectedRepository is not { } repository)
        {
            return;
        }

        CloseHistory();
        var history = new GitHistoryViewModel(Host, git.History, repository.Path, repository.Name, _branchList?.WithoutDuplicates() ?? [], branch?.Branch.FullRef, _clock);
        History = history;
        await history.LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void CloseHistory()
    {
        var history = History;
        History = null;
        history?.Dispose();
    }

    /// <summary>F5: the history when it shows, or else a new scan.</summary>
    [RelayCommand]
    private Task RefreshAsync() => History is { } history ? history.LoadAsync() : ScanCommand.ExecuteAsync(null);

    /// <summary>Esc: back from the history, or else stops the scan.</summary>
    [RelayCommand]
    private void GoBack()
    {
        if (History is null)
        {
            CancelScanCommand.Execute(null);
        }
        else
        {
            CloseHistory();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CloseHistory();
        }

        base.Dispose(disposing);
    }
}
