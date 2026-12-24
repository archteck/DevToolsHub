using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A finding as the list shows it.</summary>
public sealed class SecretRowViewModel(SecretFinding finding, string root) : ReviewedRow
{
    public SecretFinding Finding { get; } = finding;

    public override string? ReviewKey { get; } = ReviewedFindings.KeyOf(finding);

    public string File => FolderWalker.Relative(root, Finding.File);

    public string Location => $"{File}:{Finding.Line}";

    public string FileName => $"{Path.GetFileName(Finding.File)}:{Finding.Line}";

    public string FolderText => Path.GetDirectoryName(File)?.Replace('\\', '/') ?? string.Empty;

    public string FullLocation => $"{Finding.File}:{Finding.Line}";

    public string Folder => Path.GetDirectoryName(Finding.File) ?? root;

    public string Name => Finding.Name;

    /// <summary>The project whose user secrets are the place for the value; null when there is none.</summary>
    public string? SecretsProject { get; } = SecretScanner.SecretsProjectOf(finding.File);

    public bool CanMoveToSecrets => SecretsProject is not null;

    public string What => Finding.What;

    public string Masked => Finding.MaskedValue;

    public string KindText => Finding.Kind switch
    {
        SecretKind.ConnectionStringPassword => "Connection string",
        SecretKind.KnownKey => "Key",
        _ => "Setting",
    };

    public string GitText => Finding.TrackedByGit switch
    {
        true => "in git",
        false => "not in git",
        null => Finding.Repository is null ? "no repository" : "?",
    };

    /// <summary>A file git keeps: the secret is in the repository's history, not just on this disk.</summary>
    public bool IsTracked => Finding.TrackedByGit == true;

    public string GitTip => Finding.TrackedByGit switch
    {
        true => "Committed: the value is in the history. Change the password or key, then take it out of the file.",
        false => "Untracked or ignored by git: only on this computer. Still better in user secrets.",
        _ => "Not in a git repository, or git couldn't tell.",
    };

    public bool Matches(string text) =>
        text.Length == 0 || File.Contains(text, StringComparison.OrdinalIgnoreCase) || Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || What.Contains(text, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Secrets left in configuration files of the workspace's repositories.</summary>
public sealed partial class SecretScanViewModel(IToolHost host, TrackedFiles tracked) : ReviewingToolViewModel(host, ToolId)
{
    public const string ToolId = "secret-scan";

    private List<SecretRowViewModel> _all = [];

    public ObservableCollection<SecretRowViewModel> Findings { get; } = [];

    [ObservableProperty]
    private string _filterText = string.Empty;

    /// <summary>Only what git keeps: the findings that are in a repository's history.</summary>
    [ObservableProperty]
    private bool _onlyTracked;

    [ObservableProperty]
    private SecretRowViewModel? _selected;

    protected override IEnumerable<ReviewedRow> Rows => _all;

    protected override IReadOnlyList<ReviewedRow> Shown => Findings;

    protected override void PickRow(ReviewedRow? row) => Selected = row as SecretRowViewModel;

    protected override void ClearFilters()
    {
        FilterText = string.Empty;
        OnlyTracked = false;
    }

    public bool HasFindings => _all.Count > 0;

    public bool NoFindings => HasScanned && _all.Count == 0;

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    partial void OnOnlyTrackedChanged(bool value) => ApplyFilter();

    protected override void OnScanned() => OnPropertyChanged(nameof(NoFindings));

    protected override async Task ScanCoreAsync(string folder, CancellationToken cancellationToken)
    {
        Summary = $"Reading the configuration files under {folder}...";
        var found = await Task.Run(() => SecretScanner.Scan(folder, cancellationToken), cancellationToken).ConfigureAwait(true);
        found = await tracked.MarkAsync(found, cancellationToken).ConfigureAwait(true);
        _all = [.. found
            .OrderByDescending(f => f.TrackedByGit == true)
            .ThenBy(f => f.File, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Line)
            .Select(f => new SecretRowViewModel(f, folder))];
        ReadMarks();
        ApplyFilter();
        OnPropertyChanged(nameof(HasFindings));
        OnPropertyChanged(nameof(NoFindings));
        ShowSummary();
    }

    protected override void ShowSummary()
    {
        var left = _all.Where(r => !r.IsFine).ToList();
        var files = left.Select(r => r.Finding.File).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var inGit = left.Count(r => r.IsTracked);
        Summary = _all.Count == 0
            ? "Nothing found: no password, key or token in the appsettings, .config, .env and launchSettings files."
            : $"{SolutionRowViewModel.Plural(left.Count, "possible secret")} in {SolutionRowViewModel.Plural(files, "file")}; {inGit} in files that git keeps{FineSummary}. Values are masked.";
    }

    [RelayCommand]
    private Task OpenSecretsAsync() => Selected is { SecretsProject: { } project } row
        ? Host.Tools.OpenAsync(new ToolTarget("user-secrets", row.Finding.Repository ?? row.Folder, project)) : Task.CompletedTask;

    protected override void ApplyFilter()
    {
        var text = FilterText.Trim();
        Findings.Clear();
        foreach (var row in _all.Where(r => IsInView(r) && r.Matches(text) && (!OnlyTracked || r.IsTracked)))
        {
            Findings.Add(row);
        }

        IsAllFine = !ShowFine && _all.Count > 0 && _all.TrueForAll(r => r.IsFine);
    }
}
