using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A repository of the workspace and its .gitignore.</summary>
public sealed partial class GitIgnoreRepoViewModel(string path, string name) : ObservableObject
{
    public string Path { get; } = path;

    public string Name { get; } = name;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(StateClass))]
    private int _patternCount = -1;

    public string StateText => PatternCount switch
    {
        < 0 => string.Empty,
        0 => "No .gitignore",
        1 => "1 pattern",
        _ => $"{PatternCount} patterns",
    };

    public string StateClass => PatternCount == 0 ? "warn" : "good";
}

/// <summary>A block of lines that can be added, and how much of it the file already has.</summary>
public sealed partial class GitIgnoreBlockViewModel(GitIgnoreBlock block) : ObservableObject
{
    public GitIgnoreBlock Block { get; } = block;

    public string Title => Block.Title;

    public string Description => Block.Description;

    public string Preview => string.Join(Environment.NewLine, Block.Lines);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StateText), nameof(IsComplete))]
    private int _present;

    public int Total => Block.Patterns.Count();

    public bool IsComplete => Present == Total;

    public string StateText => Present == Total ? "All in" : Present == 0 ? "Not in" : $"{Present} of {Total}";
}

/// <summary>
/// Creates and edits the .gitignore of each repository of the workspace: the SDK's own Visual Studio / .NET
/// template (<c>dotnet new gitignore --force</c>, keeping the lines the old file had and the template hasn't),
/// small blocks for editors, OSes and secrets, and the files git still tracks although they are now ignored.
/// </summary>
public sealed partial class GitIgnoreViewModel(IToolHost host, IGitRunner git, IDotnetCli dotnet) : WorkspaceToolViewModel(host), IClosingGuard
{
    private string _saved = string.Empty;
    private bool _loading;
    private bool _switching;

    public ObservableCollection<GitIgnoreRepoViewModel> Repositories { get; } = [];

    public IReadOnlyList<GitIgnoreBlockViewModel> Blocks { get; } = [.. GitIgnore.Blocks.Select(b => new GitIgnoreBlockViewModel(b))];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private GitIgnoreRepoViewModel? _selected;

    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>The file as it was when it was opened, before what is changed here, saved or not.</summary>
    [ObservableProperty]
    private string _openedText = string.Empty;

    [ObservableProperty]
    private bool _isDirty;

    /// <summary>Null until checked; then whether <c>dotnet new gitignore</c> can run here.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TemplateHint), nameof(CanUseTemplate))]
    private bool? _hasDotnetSdk;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasTrackedIgnored), nameof(TrackedIgnoredText))]
    private IReadOnlyList<string> _trackedIgnored = [];

    public bool HasSelection => Selected is not null;

    public bool CanUseTemplate => HasDotnetSdk == true;

    public bool HasRepositories => Repositories.Count > 0;

    public bool HasTrackedIgnored => TrackedIgnored.Count > 0;

    public string TrackedIgnoredText => string.Join(Environment.NewLine, TrackedIgnored.Take(300))
        + (TrackedIgnored.Count > 300 ? $"{Environment.NewLine}... and {TrackedIgnored.Count - 300:N0} more" : string.Empty);

    public string TemplateHint => HasDotnetSdk switch
    {
        true => "The SDK's full Visual Studio / .NET file (dotnet new gitignore --force). Lines your file has and the template hasn't are kept at the end.",
        false => "No .NET SDK found: dotnet new gitignore needs one. The blocks below cover the usual .NET files.",
        _ => "Checking for the .NET SDK...",
    };

    partial void OnTextChanged(string value)
    {
        IsDirty = !_loading && value != _saved;
        foreach (var block in Blocks)
        {
            block.Present = GitIgnore.PresentCount(value, block.Block);
        }
    }

    partial void OnSelectedChanged(GitIgnoreRepoViewModel? oldValue, GitIgnoreRepoViewModel? newValue) => _ = SwitchAsync(oldValue, newValue);

    private async Task SwitchAsync(GitIgnoreRepoViewModel? oldValue, GitIgnoreRepoViewModel? newValue)
    {
        if (_switching)
        {
            return;
        }

        if (IsDirty && oldValue is not null && newValue != oldValue)
        {
            var choice = await Host.Dialogs.ChooseAsync("Unsaved .gitignore",
                $"The .gitignore of {oldValue.Name} has changes that aren't saved.", ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true);
            if (choice == 0)
            {
                Save(oldValue);
            }
            else if (choice != 1)
            {
                _switching = true;
                Selected = oldValue;
                _switching = false;
                return;
            }
        }

        await LoadAsync(newValue).ConfigureAwait(true);
    }

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Looking for repositories under {folder}...";
        HasDotnetSdk ??= await DotnetGitIgnoreTemplate.IsAvailableAsync(dotnet, cancellationToken).ConfigureAwait(true);
        var found = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken)
            .Select(r => (Path: r, Count: GitIgnore.Patterns(GitIgnore.Read(r)).Count)).ToList()).ConfigureAwait(true);
        var previous = Selected?.Path;
        Repositories.Clear();
        foreach (var (path, count) in found)
        {
            var name = Workspace.SamePath(path, folder) ? System.IO.Path.GetFileName(path) : FolderWalker.Relative(folder, path);
            Repositories.Add(new GitIgnoreRepoViewModel(path, name) { PatternCount = count });
        }

        OnPropertyChanged(nameof(HasRepositories));
        Summarise(folder);
        if (!IsDirty)
        {
            Selected = Repositories.FirstOrDefault(r => r.Path == previous) ?? Repositories.FirstOrDefault(r => r.PatternCount == 0) ?? Repositories.FirstOrDefault();
        }
    }

    private void Summarise(string folder)
    {
        var missing = Repositories.Count(r => r.PatternCount == 0);
        Summary = Repositories.Count == 0 ? $"No git repositories under {folder}."
            : (Repositories.Count == 1 ? "1 repository" : $"{Repositories.Count} repositories")
              + (missing > 0 ? $" · {missing} without a .gitignore." : ".");
    }

    private async Task LoadAsync(GitIgnoreRepoViewModel? repo)
    {
        _loading = true;
        try
        {
            _saved = repo is null ? string.Empty : GitIgnore.Read(repo.Path);
            OpenedText = _saved;
            Text = _saved;
            IsDirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't read the .gitignore: " + ex.Message);
        }
        finally
        {
            _loading = false;
        }

        await CheckTrackedAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task UseDotnetTemplateAsync()
    {
        if (Selected is null || IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var (template, error) = await DotnetGitIgnoreTemplate.CreateAsync(dotnet).ConfigureAwait(true);
            if (template is null)
            {
                HasDotnetSdk = false;
                Host.Notifier.ShowError(error ?? "dotnet new gitignore failed.");
                return;
            }

            Text = GitIgnore.MergeTemplate(template, Text.Length == 0 ? null : Text);
            Host.Notifier.ShowInfo("The .NET template is in the editor: check it and Save.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void AddBlock(GitIgnoreBlockViewModel? block)
    {
        if (block is null || Selected is null)
        {
            return;
        }

        Text = GitIgnore.AddBlock(Text, block.Block);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Selected is { } repo && Save(repo))
        {
            await CheckTrackedAsync().ConfigureAwait(true);
        }
    }

    private bool Save(GitIgnoreRepoViewModel repo)
    {
        try
        {
            GitIgnore.Write(repo.Path, Text);
            _saved = GitIgnore.Read(repo.Path);
            _loading = true;
            Text = _saved;
            _loading = false;
            IsDirty = false;
            repo.PatternCount = GitIgnore.Patterns(_saved).Count;
            Summarise(Folder ?? string.Empty);
            Host.Notifier.ShowInfo($"Saved {System.IO.Path.Combine(repo.Name, GitIgnore.FileName)}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Host.Notifier.ShowError("Couldn't save the .gitignore: " + ex.Message);
            return false;
        }
    }

    [RelayCommand]
    private Task ReloadAsync() => LoadAsync(Selected);

    private async Task CheckTrackedAsync()
    {
        TrackedIgnored = Selected is null ? [] : await GitIgnore.TrackedButIgnoredAsync(git, Selected.Path).ConfigureAwait(true) ?? [];
    }

    /// <summary>git rm --cached for the tracked files the .gitignore now ignores: they stay on disk, the removal is staged.</summary>
    [RelayCommand]
    private async Task UntrackAsync()
    {
        if (Selected is not { } repo || TrackedIgnored.Count == 0)
        {
            return;
        }

        if (!await Host.Dialogs.ConfirmAsync("Stop tracking these files?",
                $"Runs git rm --cached on {SolutionRowViewModel.Plural(TrackedIgnored.Count, "file")} in {repo.Name}. They stay on disk; " +
                "the removal is staged for your next commit (git restore --staged undoes it).", "Stop tracking").ConfigureAwait(true))
        {
            return;
        }

        var result = await GitIgnore.UntrackAsync(git, repo.Path, TrackedIgnored).ConfigureAwait(true);
        if (result is { Success: true })
        {
            Host.Notifier.ShowInfo($"{SolutionRowViewModel.Plural(TrackedIgnored.Count, "file")} no longer tracked. Commit when ready.");
        }
        else
        {
            Host.Notifier.ShowError("git rm --cached failed: " + (result?.FirstLine ?? "git wasn't found."));
        }

        await CheckTrackedAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private Task CopyUntrackCommandAsync() =>
        CopyTextCommand.ExecuteAsync("git rm -r --cached -- " + string.Join(' ', TrackedIgnored.Select(f => f.Contains(' ', StringComparison.Ordinal) ? $"\"{f}\"" : f)));

    public async Task<bool> CanCloseAsync()
    {
        if (!IsDirty || Selected is null)
        {
            return true;
        }

        var choice = await Host.Dialogs.ChooseAsync("Unsaved .gitignore",
            $"The .gitignore of {Selected.Name} has changes that aren't saved.", ["Save", "Discard", "Cancel"], defaultIndex: 2).ConfigureAwait(true);
        return choice switch
        {
            0 => Save(Selected),
            1 => true,
            _ => false,
        };
    }
}
