using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

public sealed partial class BuildFolderRowViewModel(BuildFolder folder, string root, DateTime now, Action changed) : ObservableObject
{
    public BuildFolder Folder { get; } = folder;

    public string RelativePath { get; } = FolderWalker.Relative(root, folder.Path);

    public string SizeText { get; } = BuildOutputViewModel.Size(folder.Bytes);

    public string FilesText { get; } = folder.Files == 1 ? "1 file" : $"{folder.Files:N0} files";

    public int Days { get; } = Math.Max(0, (int)(now - folder.LastWrite).TotalDays);

    public string AgeText => Days switch { 0 => "today", 1 => "yesterday", _ => $"{Days} days ago" };

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => changed();
}

/// <summary>The bin and obj folders of the workspace: how much they take, and delete the ones picked.</summary>
public sealed partial class BuildOutputViewModel(IToolHost host, BuildOutput output) : WorkspaceToolViewModel(host)
{
    private bool _selecting;

    public ObservableCollection<BuildFolderRowViewModel> Folders { get; } = [];

    public bool HasFolders => Folders.Count > 0;

    private List<BuildFolderRowViewModel> Selected => [.. Folders.Where(f => f.IsSelected)];

    public string DeleteText => Selected is { Count: > 0 } picked ? $"Delete {picked.Count} ({Size(picked.Sum(f => f.Folder.Bytes))})" : "Delete";

    public bool CanDelete => IsIdle && Folders.Any(f => f.IsSelected);

    [ObservableProperty]
    private string _keptText = string.Empty;

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.0} GB"),
        >= 1L << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 20):0.0} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB"),
    };

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Measuring the bin and obj folders under {folder}...";
        var scan = await output.ScanAsync(folder, cancellationToken).ConfigureAwait(true);
        var now = DateTime.Now;
        Folders.Clear();
        foreach (var found in scan.Folders)
        {
            Folders.Add(new BuildFolderRowViewModel(found, folder, now, OnSelectionChanged));
        }

        KeptText = scan.KeptByGit.Count == 0 ? string.Empty
            : "Left out, because git keeps files in them (or didn't answer): " + string.Join(", ", scan.KeptByGit.Select(p => FolderWalker.Relative(folder, p))) + ".";
        OnPropertyChanged(nameof(HasFolders));
        OnSelectionChanged();
        Summary = Folders.Count == 0 ? $"No bin or obj folder under {folder}."
            : $"{SolutionRowViewModel.Plural(Folders.Count, "folder")} · {Size(Folders.Sum(f => f.Folder.Bytes))} in all.";
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            OnPropertyChanged(nameof(CanDelete));
        }
    }

    private void OnSelectionChanged()
    {
        if (!_selecting)
        {
            OnPropertyChanged(nameof(DeleteText));
            OnPropertyChanged(nameof(CanDelete));
        }
    }

    private void Select(Func<BuildFolderRowViewModel, bool> wanted)
    {
        _selecting = true;
        foreach (var row in Folders)
        {
            row.IsSelected = wanted(row);
        }

        _selecting = false;
        OnSelectionChanged();
    }

    [RelayCommand]
    private void SelectAll() => Select(_ => true);

    [RelayCommand]
    private void SelectNone() => Select(_ => false);

    /// <summary>The projects nobody built for a month: deleting those costs nothing today.</summary>
    [RelayCommand]
    private void SelectOld() => Select(f => f.Days >= 30);

    [RelayCommand]
    private async Task DeleteAsync()
    {
        var picked = Selected;
        if (picked.Count == 0 || IsBusy)
        {
            return;
        }

        if (!await Host.Dialogs.ConfirmAsync("Delete these folders?",
                $"{SolutionRowViewModel.Plural(picked.Count, "bin or obj folder", "bin and obj folders")}, {Size(picked.Sum(f => f.Folder.Bytes))}. They are deleted for good (not to the recycle bin); the next build makes them again. Close the apps and debug sessions that run from them first.",
                "Delete").ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        var failed = new List<string>();
        long freed = 0;
        try
        {
            for (var i = 0; i < picked.Count; i++)
            {
                Summary = $"Deleting {i + 1} of {picked.Count}: {picked[i].RelativePath}";
                if (await output.DeleteAsync(picked[i].Folder).ConfigureAwait(true) is { } problem)
                {
                    failed.Add($"{picked[i].RelativePath}: {problem}");
                }
                else
                {
                    freed += picked[i].Folder.Bytes;
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        if (failed.Count > 0)
        {
            Host.Notifier.ShowError($"Freed {Size(freed)}. {SolutionRowViewModel.Plural(failed.Count, "folder")} not deleted, or only in part: {string.Join("; ", failed)}");
        }
        else
        {
            Host.Notifier.ShowInfo($"Freed {Size(freed)}.");
        }

        await ScanCommand.ExecuteAsync(null).ConfigureAwait(true);
    }
}
