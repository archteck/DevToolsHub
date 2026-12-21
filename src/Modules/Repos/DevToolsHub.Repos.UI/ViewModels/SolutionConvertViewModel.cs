using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A .sln of the workspace.</summary>
public sealed partial class SolutionRowViewModel(SolutionSummary summary, string root) : ObservableObject
{
    public SolutionSummary Summary { get; } = summary;

    public string Name => Path.GetFileName(Summary.Path);

    public string RelativePath => FolderWalker.Relative(root, Summary.Path);

    public string CountsText => $"{Plural(Summary.Projects.Count, "project")} · {Plural(Summary.Folders.Count, "folder")}";

    internal static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    internal static string Plural(int count, string noun, string plural) => count == 1 ? $"1 {noun}" : $"{count} {plural}";

    public string ProjectsText => Summary.Projects.Count == 0 ? "None." : string.Join(Environment.NewLine, Summary.Projects.Order(StringComparer.OrdinalIgnoreCase));

    public string ConfigurationsText => Summary.Configurations.Count == 0 ? "Default (Debug, Release)"
        : $"{string.Join(", ", Summary.Configurations)} · {string.Join(", ", Summary.Platforms)}";

    public string FoldersText => Summary.Folders.Count == 0 ? "None." : string.Join(", ", Summary.Folders);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateClass))]
    private bool _hasSlnx = summary.HasSlnx;

    public string StateText => HasSlnx ? ".slnx exists" : "To convert";

    public string StateClass => HasSlnx ? "good" : "warn";
}

/// <summary>
/// Finds the classic .sln files of the workspace and converts them to the XML .slnx with the SDK's own
/// <c>dotnet sln migrate</c>. The .sln stays until the user removes it.
/// </summary>
public sealed partial class SolutionConvertViewModel(IToolHost host, ISolutionMigrator migrator) : WorkspaceToolViewModel(host)
{
    private string? _root;

    public ObservableCollection<SolutionRowViewModel> Solutions { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private SolutionRowViewModel? _selected;

    /// <summary>The .slnx of the selected solution, once it exists.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSlnxText))]
    private string _slnxText = string.Empty;

    public bool HasSlnxText => SlnxText.Length > 0;

    public bool HasSelection => Selected is not null;

    public bool HasSolutions => Solutions.Count > 0;

    partial void OnSelectedChanged(SolutionRowViewModel? value) => _ = LoadSlnxAsync(value);

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for .sln files under {folder}...";
        var found = await Task.Run(() => SolutionFiles.Find(folder, cancellationToken).Select(SolutionFiles.Read).ToList()).ConfigureAwait(true);
        _root = folder;
        Solutions.Clear();
        foreach (var solution in found.OrderBy(s => s.HasSlnx).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase))
        {
            Solutions.Add(new SolutionRowViewModel(solution, folder));
        }

        OnPropertyChanged(nameof(HasSolutions));
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var pending = Solutions.Count(s => !s.HasSlnx);
        Summary = Solutions.Count == 0
            ? $"No .sln under {_root}."
            : $"{Solutions.Count} .sln files · {pending} without a .slnx next to them.";
    }

    [RelayCommand]
    private async Task ConvertAsync(SolutionRowViewModel? row)
    {
        row ??= Selected;
        if (row is null || IsBusy)
        {
            return;
        }

        if (row.HasSlnx && !await Host.Dialogs.ConfirmAsync("Convert again?",
                $"{Path.GetFileName(row.Summary.SlnxPath)} already exists. Converting writes it again from {row.Name}.", "Convert").ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        try
        {
            var (success, message) = await SolutionConverter.ConvertAsync(migrator, row.Summary.Path).ConfigureAwait(true);
            row.HasSlnx = row.Summary.HasSlnx;
            if (success)
            {
                Host.Notifier.ShowInfo(message);
            }
            else
            {
                Host.Notifier.ShowError(message);
            }
        }
        finally
        {
            IsBusy = false;
        }

        UpdateSummary();
        if (row == Selected)
        {
            await LoadSlnxAsync(row).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private async Task ConvertAllAsync()
    {
        var pending = Solutions.Where(s => !s.HasSlnx).ToList();
        if (pending.Count == 0 || IsBusy)
        {
            Host.Notifier.ShowInfo("Every .sln already has its .slnx.");
            return;
        }

        if (!await Host.Dialogs.ConfirmAsync("Convert every solution?",
                $"Writes a .slnx next to {pending.Count} .sln files. The .sln files stay: remove them once the .slnx opens fine.", "Convert all").ConfigureAwait(true))
        {
            return;
        }

        IsBusy = true;
        var failed = new List<string>();
        try
        {
            foreach (var row in pending)
            {
                var (success, message) = await SolutionConverter.ConvertAsync(migrator, row.Summary.Path).ConfigureAwait(true);
                row.HasSlnx = row.Summary.HasSlnx;
                if (!success)
                {
                    failed.Add(message);
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        UpdateSummary();
        if (failed.Count == 0)
        {
            Host.Notifier.ShowInfo($"Converted {pending.Count} solutions.");
        }
        else
        {
            Host.Notifier.ShowError($"{pending.Count - failed.Count} of {pending.Count} converted. {failed[0]}");
        }

        await LoadSlnxAsync(Selected).ConfigureAwait(true);
    }

    /// <summary>Removes the old .sln once its .slnx exists (CI scripts and docs that name it need a change too).</summary>
    [RelayCommand]
    private async Task DeleteSlnAsync(SolutionRowViewModel? row)
    {
        row ??= Selected;
        if (row is null || !row.HasSlnx)
        {
            return;
        }

        if (!await Host.Dialogs.ConfirmAsync("Remove the .sln?",
                $"Deletes {row.RelativePath}. Builds, pipelines and scripts that name it must use {Path.GetFileName(row.Summary.SlnxPath)} instead.", "Delete").ConfigureAwait(true))
        {
            return;
        }

        try
        {
            File.Delete(row.Summary.Path);
            Solutions.Remove(row);
            Selected = null;
            OnPropertyChanged(nameof(HasSolutions));
            UpdateSummary();
            Host.Notifier.ShowInfo($"Deleted {row.Name}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't delete it: " + ex.Message);
        }
    }

    private async Task LoadSlnxAsync(SolutionRowViewModel? row)
    {
        if (row is null || !row.Summary.HasSlnx)
        {
            SlnxText = string.Empty;
            return;
        }

        try
        {
            SlnxText = await File.ReadAllTextAsync(row.Summary.SlnxPath).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SlnxText = string.Empty;
        }
    }
}
