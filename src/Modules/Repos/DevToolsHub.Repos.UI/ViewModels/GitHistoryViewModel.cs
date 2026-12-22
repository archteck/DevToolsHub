using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>One commit in the list.</summary>
public sealed class CommitRowViewModel(GitCommit commit, string ago)
{
    public GitCommit Commit { get; } = commit;

    public string Subject => Commit.Subject.Length > 0 ? Commit.Subject : "(no message)";

    public bool IsMerge => Commit.IsMerge;

    public IReadOnlyList<string> Refs => Commit.Refs;

    public bool HasRefs => Refs.Count > 0;

    public string RefsText => Refs.Count > 1 ? $"{Refs[0]} +{Refs.Count - 1}" : HasRefs ? Refs[0] : string.Empty;

    public string RefsTip => string.Join('\n', Refs);

    public string InfoText { get; } = $"{commit.Author} · {ago} · {commit.ShortHash}";

    public string FullInfoText => $"{Commit.Author} · {Commit.When.ToLocalTime().ToString("f", CultureInfo.CurrentCulture)}";
}

/// <summary>One file the selected commit changed.</summary>
public sealed class ChangedFileRowViewModel(GitChangedFile file)
{
    public GitChangedFile File { get; } = file;

    public string PathText => File.OldPath is { } old ? $"{old} → {File.Path}" : File.Path;

    public string ChangeText => File.Change switch
    {
        GitFileChange.Added => "added",
        GitFileChange.Deleted => "deleted",
        GitFileChange.Renamed => "renamed",
        _ => "changed",
    };

    public bool IsAdded => File.Change == GitFileChange.Added;

    public bool IsDeleted => File.Change == GitFileChange.Deleted;

    public bool IsRenamed => File.Change == GitFileChange.Renamed;

    public string AddedText => File.Added is > 0 and var n ? $"+{n}" : string.Empty;

    public string RemovedText => File switch
    {
        { Added: null } => "binary",
        { Removed: > 0 and var n } => $"−{n}",
        _ => string.Empty,
    };
}

/// <summary>A branch to see the history of; <see cref="Revision"/> is what git gets.</summary>
public sealed record HistoryBranch(string Name, string Revision);

/// <summary>The commits of one repository, the files each one changed and what changed in them. It only reads.</summary>
public sealed partial class GitHistoryViewModel : ObservableObject, IDisposable
{
    private const string CurrentBranch = "HEAD";

    public static IReadOnlyList<string> SearchKinds { get; } = ["Message or hash", "Author", "File"];

    private readonly IToolHost _host;
    private readonly GitHistory _git;
    private readonly string _repository;
    private readonly TimeProvider _clock;
    private CancellationTokenSource? _log;
    private CancellationTokenSource? _details;
    private CancellationTokenSource? _patch;
    private string _searched = string.Empty;
    private int _skip;
    private bool _isStarted;
    private bool _isClosed;

    public GitHistoryViewModel(IToolHost host, GitHistory git, string repository, string name, IReadOnlyList<GitBranch> branches, string? branch, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(branches);
        (_host, _git, _repository, _clock) = (host, git, repository, clock);
        Title = "History of " + name;
        var current = branches.FirstOrDefault(b => b.IsCurrent);
        Branches =
        [
            new HistoryBranch(current is null ? "Current commit" : $"{current.Name} (current)", CurrentBranch),
            new HistoryBranch("All branches", GitHistory.AllBranches),
            .. branches.Where(b => !b.IsCurrent).Select(b => new HistoryBranch(b.Name, b.FullRef)),
        ];
        _selectedBranch = Branches.FirstOrDefault(b => b.Revision == branch) ?? Branches[0];
    }

    public string Title { get; }

    public IReadOnlyList<HistoryBranch> Branches { get; }

    [ObservableProperty]
    private HistoryBranch _selectedBranch;

    [ObservableProperty]
    private string _selectedSearchKind = SearchKinds[0];

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _hasMore;

    public ObservableCollection<CommitRowViewModel> Commits { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCommit))]
    private CommitRowViewModel? _selectedCommit;

    public bool HasCommit => SelectedCommit is not null;

    /// <summary>The message below its first line, which is already the title.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = string.Empty;

    public bool HasMessage => Message.Length > 0;

    [ObservableProperty]
    private string _filesText = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<ChangedFileRowViewModel> _files = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasFile))]
    private ChangedFileRowViewModel? _selectedFile;

    public bool HasFile => SelectedFile is not null;

    [ObservableProperty]
    private IReadOnlyList<DiffLine> _lines = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasNote))]
    private string? _note;

    public bool HasNote => !string.IsNullOrEmpty(Note);

    [ObservableProperty]
    private bool _ignoreWhitespace;

    async partial void OnSelectedBranchChanged(HistoryBranch value) => await ReloadAsync().ConfigureAwait(true);

    async partial void OnSelectedSearchKindChanged(string value)
    {
        if (SearchText.Trim().Length > 0)
        {
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    async partial void OnSearchTextChanged(string value)
    {
        // Emptied: every commit again, without asking for Enter.
        if (value.Length == 0 && _searched.Length > 0)
        {
            await ReloadAsync().ConfigureAwait(true);
        }
    }

    async partial void OnSelectedCommitChanged(CommitRowViewModel? value) => await ShowCommitAsync(value).ConfigureAwait(true);

    async partial void OnSelectedFileChanged(ChangedFileRowViewModel? value) => await ShowPatchAsync().ConfigureAwait(true);

    async partial void OnIgnoreWhitespaceChanged(bool value) => await ShowPatchAsync().ConfigureAwait(true);

    private Task ReloadAsync() => _isStarted ? LoadAsync() : Task.CompletedTask;

    /// <summary>Reads the first page of commits again.</summary>
    [RelayCommand]
    public async Task LoadAsync()
    {
        // The view lets go of its selections when it closes: nothing to read then.
        if (_isClosed || SelectedBranch is null)
        {
            return;
        }

        _isStarted = true;
        _searched = SearchText.Trim();
        _skip = 0;
        Commits.Clear();
        SelectedCommit = null;
        HasMore = false;
        Summary = _searched.Length > 0 ? "Searching..." : "Reading the commits...";
        await LoadPageAsync().ConfigureAwait(true);
        SelectedCommit ??= Commits.FirstOrDefault();
    }

    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        if (HasMore && !IsLoading)
        {
            await LoadPageAsync().ConfigureAwait(true);
        }
    }

    private async Task LoadPageAsync()
    {
        var token = Restart(ref _log);
        IsLoading = true;
        try
        {
            var log = await _git.LogAsync(_repository, SelectedBranch.Revision, Kind, _searched, _skip, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            if (log.Error is not null)
            {
                Summary = log.Error;
                return;
            }

            // A commit made since the first page moves the others down: don't show one twice.
            _skip += log.Commits.Count;
            var known = Commits.Select(c => c.Commit.Hash).ToHashSet(StringComparer.Ordinal);
            foreach (var commit in log.Commits.Where(c => known.Add(c.Hash)))
            {
                Commits.Add(new CommitRowViewModel(commit, GitReposViewModel.Ago(commit.When, _clock)));
            }

            HasMore = log.HasMore;
            Summary = (Commits.Count, _searched.Length > 0) switch
            {
                (0, true) => "No commit matches.",
                (0, false) => "No commits yet.",
                (1, _) => "1 commit",
                _ => $"{Commits.Count:N0} commits" + (HasMore ? ", and more" : string.Empty),
            };
        }
        catch (OperationCanceledException)
        {
            // Another branch or search took its place, or the history was closed.
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    private GitSearchKind Kind => SelectedSearchKind switch
    {
        "Author" => GitSearchKind.Author,
        "File" => GitSearchKind.File,
        _ => GitSearchKind.Message,
    };

    private async Task ShowCommitAsync(CommitRowViewModel? row)
    {
        var token = _isClosed ? CancellationToken.None : Restart(ref _details);
        SelectedFile = null;
        Files = [];
        Message = string.Empty;
        FilesText = string.Empty;
        if (row is null || _isClosed)
        {
            return;
        }

        try
        {
            var details = await _git.DetailsAsync(_repository, row.Commit, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            if (details.Error is not null)
            {
                FilesText = details.Error;
                return;
            }

            var newLine = details.Message.IndexOf('\n', StringComparison.Ordinal);
            Message = newLine < 0 ? string.Empty : details.Message[newLine..].Trim();
            Files = [.. details.Files.Select(f => new ChangedFileRowViewModel(f))];
            FilesText = Describe(details, row.IsMerge);
            SelectedFile = Files.FirstOrDefault(f => _searched.Length > 0 && Kind == GitSearchKind.File
                && f.PathText.Contains(_searched, StringComparison.OrdinalIgnoreCase)) ?? (Files.Count > 0 ? Files[0] : null);
        }
        catch (OperationCanceledException)
        {
            // Another commit was selected.
        }
    }

    private static string Describe(GitCommitDetails details, bool isMerge)
    {
        var count = details.Files.Count;
        var text = count switch
        {
            0 => "No files changed",
            1 => "1 file",
            _ => $"{count:N0} files",
        };
        if (count > 0)
        {
            text += $" · +{details.Files.Sum(f => (long)(f.Added ?? 0)):N0} −{details.Files.Sum(f => (long)(f.Removed ?? 0)):N0} lines";
        }

        return text + (details.Truncated ? " · too many to list them all" : string.Empty) + (isMerge ? " · what the merge brought in" : string.Empty);
    }

    private async Task ShowPatchAsync()
    {
        var token = _isClosed ? CancellationToken.None : Restart(ref _patch);
        Lines = [];
        Note = null;
        if (_isClosed || SelectedCommit is not { } commit || SelectedFile is not { } file)
        {
            return;
        }

        try
        {
            var patch = await _git.PatchAsync(_repository, commit.Commit, file.File, IgnoreWhitespace, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Lines = patch.Lines;
            Note = patch.Note;
        }
        catch (OperationCanceledException)
        {
            // Another file was selected.
        }
    }

    [RelayCommand]
    private async Task CopyAsync(string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            await _host.Clipboard.SetTextAsync(text).ConfigureAwait(true);
            _host.Notifier.ShowInfo($"Copied {text}");
        }
    }

    // Only the last request counts: the one before stops.
    private static CancellationToken Restart(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        source = new CancellationTokenSource();
        return source.Token;
    }

    /// <summary>Closed: git stops if it is still reading.</summary>
    public void Dispose()
    {
        _isClosed = true;
        foreach (var source in new[] { _log, _details, _patch })
        {
            source?.Cancel();
            source?.Dispose();
        }

        (_log, _details, _patch) = (null, null, null);
    }
}
