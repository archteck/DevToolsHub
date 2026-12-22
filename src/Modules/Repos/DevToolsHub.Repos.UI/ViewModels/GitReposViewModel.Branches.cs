using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>The branches of the selected repository: see them, switch, and delete the merged ones.</summary>
public sealed partial class GitReposViewModel
{
    public static IReadOnlyList<string> BranchFilters { get; } = ["All branches", "Local", "Only on the remote", "Merged", "Remote deleted"];

    private bool _isFiltering;
    private int _branchLoad;
    private BranchList? _branchList;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private RepoRowViewModel? _selectedRepository;

    public bool HasSelection => SelectedRepository is not null;

    public ObservableCollection<BranchRowViewModel> Branches { get; } = [];

    [ObservableProperty]
    private string _branchFilterText = string.Empty;

    [ObservableProperty]
    private string _selectedBranchFilter = BranchFilters[0];

    [ObservableProperty]
    private string _branchSummary = string.Empty;

    partial void OnBranchFilterTextChanged(string value) => ShowBranches();

    partial void OnSelectedBranchFilterChanged(string value) => ShowBranches();

    async partial void OnSelectedRepositoryChanged(RepoRowViewModel? value)
    {
        if (_isFiltering)
        {
            return;
        }

        ClearBranches();
        if (value is not null)
        {
            BranchSummary = "Reading branches...";
            await LoadBranchesAsync(value).ConfigureAwait(true);
        }
    }

    private void ClearBranches()
    {
        _branchLoad++;
        _branchList = null;
        Branches.Clear();
        BranchSummary = string.Empty;
    }

    private async Task LoadBranchesAsync(RepoRowViewModel row)
    {
        // Another repository can be selected while git answers: only the last request counts.
        var load = ++_branchLoad;
        var list = await git.BranchesAsync(row.Path).ConfigureAwait(true);
        if (load != _branchLoad)
        {
            return;
        }

        _branchList = list;
        ShowBranches();
    }

    private void ShowBranches()
    {
        if (_branchList is not { } list || SelectedRepository is not { } repository)
        {
            return;
        }

        Branches.Clear();
        if (list.Error is not null)
        {
            BranchSummary = list.Error;
            return;
        }

        var all = list.WithoutDuplicates();
        var text = BranchFilterText.Trim();
        foreach (var branch in all.Where(b => SelectedBranchFilter switch
                 {
                     "Local" => !b.IsRemote,
                     "Only on the remote" => b.IsRemote,
                     "Merged" => b.IsMerged,
                     "Remote deleted" => b.UpstreamGone,
                     _ => true,
                 }).Where(b => b.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                               || b.Author.Contains(text, StringComparison.OrdinalIgnoreCase)
                               || b.Subject.Contains(text, StringComparison.OrdinalIgnoreCase)))
        {
            Branches.Add(new BranchRowViewModel(branch, repository.Status, list.DefaultBranch, branch.LastCommit is { } when ? Ago(when) : string.Empty));
        }

        var local = all.Count(b => !b.IsRemote);
        BranchSummary = all.Count == 0
            ? "No branches yet: the repository has no commits."
            : $"{local} local · {all.Count - local} only on the remote"
              + (list.DefaultBranch is { } main ? $" · {all.Count(b => b.IsMerged)} merged into {main}" : string.Empty)
              + (Branches.Count < all.Count ? $" · {Branches.Count} shown" : string.Empty);
    }

    [RelayCommand]
    private async Task SwitchBranchAsync(BranchRowViewModel? branch)
    {
        if (branch is not null)
        {
            await ChangeBranchAsync(row => git.SwitchAsync(row.Path, branch.Branch)).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task DeleteBranchAsync(BranchRowViewModel? branch)
    {
        if (branch is null || SelectedRepository is not { } repository
            || !await Host.Dialogs.ConfirmAsync($"Delete {branch.Name}?",
                $"Deletes the local branch of {repository.Name}. {branch.MergedTip}, so no commit is lost. The branch on the remote, if there is one, stays.",
                "Delete").ConfigureAwait(true)
            || repository != SelectedRepository)
        {
            return;
        }

        await ChangeBranchAsync(row => git.DeleteAsync(row.Path, branch.Branch)).ConfigureAwait(true);
    }

    private async Task ChangeBranchAsync(Func<RepoRowViewModel, Task<BranchOutcome>> change)
    {
        if (IsBusy || SelectedRepository is not { IsWorking: false } row)
        {
            return;
        }

        // Busy for the whole tool: a pull or a fetch shouldn't start while the files change.
        IsBusy = true;
        row.IsWorking = true;
        try
        {
            var outcome = await change(row).ConfigureAwait(true);
            row.Note = outcome.Done ? null : outcome.Message;
            await RefreshRowAsync(row).ConfigureAwait(true);
            Summarise();
            if (outcome.Done)
            {
                Host.Notifier.ShowInfo($"{row.Name}: {outcome.Message}");
            }
            else
            {
                Host.Notifier.ShowError($"{row.Name}: {outcome.Message}");
            }
        }
        finally
        {
            row.IsWorking = false;
            IsBusy = false;
        }
    }
}
