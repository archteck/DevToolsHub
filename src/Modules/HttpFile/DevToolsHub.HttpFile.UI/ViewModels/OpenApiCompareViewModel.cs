using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Data.Converters;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Abstractions;
using DevToolsHub.HttpFile.Core.Services;
using DevToolsHub.HttpFile.Core.Services.OpenApi;
using DevToolsHub.HttpFile.UI.Services;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.HttpFile.UI.ViewModels;

/// <summary>An impact to its Pill class: bad, warn or good.</summary>
public static class OpenApiImpactConverters
{
    public static FuncValueConverter<OpenApiImpact?, bool> IsBreaks { get; } = new(i => i == OpenApiImpact.Breaks);

    public static FuncValueConverter<OpenApiImpact?, bool> IsMayBreak { get; } = new(i => i == OpenApiImpact.MayBreak);

    public static FuncValueConverter<OpenApiImpact?, bool> IsSafe { get; } = new(i => i == OpenApiImpact.Safe);
}

/// <summary>An impact in the summary, with how many changes have it. A click filters on it.</summary>
public sealed partial class OpenApiImpactChipViewModel(OpenApiImpact impact) : ObservableObject
{
    public OpenApiImpact Impact { get; } = impact;

    public string Tip { get; } = impact switch
    {
        OpenApiImpact.Breaks => "A call that works today fails, or loses something",
        OpenApiImpact.MayBreak => "Calls go through, but the client may trip on the answer, or stop compiling once it is generated again",
        _ => "Only an addition, or the API became less strict",
    };

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Text))]
    private int _count;

    [ObservableProperty]
    private bool _isSelected;

    public string Text => $"{OpenApiComparison.ImpactText(Impact)}  {Count}";
}

/// <summary>One change in the list.</summary>
public sealed class OpenApiChangeViewModel(OpenApiChange change)
{
    public OpenApiChange Change { get; } = change;

    public OpenApiImpact Impact => Change.Impact;

    public string ImpactText { get; } = OpenApiComparison.ImpactText(change.Impact);

    /// <summary>The place in the schemas, or the operation when the change is the operation's own.</summary>
    public string Title { get; } = change.Location.Length > 0 ? change.Location : change.OperationsText;

    public string What => Change.What;

    /// <summary>Next to the change; empty when the title already is the operation.</summary>
    public string OperationsText => Change.Location.Length > 0 ? Change.OperationsText : string.Empty;

    public bool HasBefore => Change.Before is not null;

    public bool HasAfter => Change.After is not null;

    public string Why => Change.Why + ".";

    public string ListTitle { get; } = change.Details.Count > 0 ? "CHANGES" : "OPERATIONS";

    public string List { get; } = string.Join(Environment.NewLine, change.Details.Count > 0 ? change.Details : change.Operations);

    public bool HasList => List.Length > 0;

    public bool Matches(string text) =>
        text.Length == 0 || ((string?[])[Title, What, Change.Before, Change.After, List]).Any(v => v?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);
}

/// <summary>Compares two versions of an OpenAPI description and shows what breaks the clients of the old one.</summary>
public sealed partial class OpenApiCompareViewModel(IToolHost host, IGitRunner git) : ViewModelBase, IDisposable, IAcceptsFiles, IHasExample
{
    private const string Intro = "Files (JSON or YAML, OpenAPI 2.0 to 3.2), addresses, such as https://localhost:5001/openapi/v1.json, or a version in git, such as main:docs/openapi.json. The descriptions are only read: the API isn't called.";

    private static readonly FileFilter[] s_descriptions = [new("OpenAPI descriptions", ["*.json", "*.yaml", "*.yml"]), new("All files", ["*"])];

    private const int LargestDescription = 64 * 1024 * 1024;

    private CancellationTokenSource? _work;
    private OpenApiComparison? _result;
    private IReadOnlyList<OpenApiChangeViewModel> _all = [];

    public ObservableCollection<OpenApiChangeViewModel> Changes { get; } = [];

    public IReadOnlyList<OpenApiImpactChipViewModel> Chips { get; } = [.. Enum.GetValues<OpenApiImpact>().Select(i => new OpenApiImpactChipViewModel(i))];

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    private string _oldSource = string.Empty;

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    private string _newSource = string.Empty;

    [ObservableProperty]
    private string _summary = Intro;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CompareCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelection))]
    private OpenApiChangeViewModel? _selected;

    public bool HasSelection => Selected is not null;

    public bool HasResult => _result is not null;

    public string Title => _result is null ? string.Empty : $"{_result.OldName}  →  {_result.NewName}";

    public IReadOnlyList<string> Notices => _result?.Notices ?? [];

    public bool HasNotices => Notices.Count > 0;

    public string NoticesTitle => Notices.Count == 1 ? "1 thing that isn't compared, or to check" : $"{Notices.Count} things that aren't compared, or to check";

    public bool HasExample => true;

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    // What is on screen would no longer be about what is in the boxes.
    partial void OnOldSourceChanged(string value) => Clear();

    partial void OnNewSourceChanged(string value) => Clear();

    private bool CanCompare => !IsBusy && !string.IsNullOrWhiteSpace(OldSource) && !string.IsNullOrWhiteSpace(NewSource);

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private Task CompareAsync() => RunAsync(async token =>
    {
        // The same answer about the localhost certificate as in the .http files tool.
        var trust = new SettingsStore(host.Settings).Load().TrustLocalhostCertificates;
        using var http = HttpSender.CreateClient(new SendOptions { Timeout = TimeSpan.FromSeconds(30), TrustLocalhostCertificates = trust });
        return await OpenApiComparer.CompareAsync(Unquote(OldSource), Unquote(NewSource), ReadFromGitAsync, http, token).ConfigureAwait(true);
    });

    private async Task<(byte[] Description, string Version)?> ReadFromGitAsync(string source, CancellationToken cancellationToken)
    {
        if (File.Exists(source) || FileInGit.TryParse(source) is not { } file)
        {
            return null;
        }

        // In the repository of the other file, or else the one of the workspace.
        var near = new[] { Unquote(OldSource), Unquote(NewSource) }.FirstOrDefault(File.Exists) ?? host.Workspace.Folder
            ?? throw new InvalidDataException($"Give the path of a file for the other version, to know which repository {file} is in.");
        return (await file.ReadAsync(git, near, LargestDescription, cancellationToken).ConfigureAwait(false), file.Version);
    }

    /// <summary>What clients use is what the main branch has: fills the old version and compares.</summary>
    [RelayCommand]
    private async Task UseMainAsync()
    {
        var file = new[] { Unquote(NewSource), Unquote(OldSource) }.FirstOrDefault(File.Exists);
        if (file is null)
        {
            HasError = true;
            Summary = "Pick the file of the new version first: the old one is the same file in the main branch.";
            return;
        }

        try
        {
            var main = await FileInGit.OnMainAsync(git, file).ConfigureAwait(true);
            (OldSource, NewSource) = (main.ToString(), file);
        }
        catch (InvalidDataException ex)
        {
            HasError = true;
            Summary = ex.Message;
            return;
        }

        if (CanCompare)
        {
            await CompareAsync().ConfigureAwait(true);
        }
    }

    private static string Unquote(string source) => source.Trim().Trim('"');

    private async Task RunAsync(Func<CancellationToken, Task<OpenApiComparison>> compare)
    {
        Clear();
        using var work = new CancellationTokenSource();
        _work = work;
        IsBusy = true;
        Summary = "Reading and comparing...";
        try
        {
            var result = await compare(work.Token).ConfigureAwait(true);
            if (ReferenceEquals(_work, work))
            {
                Show(result);
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            if (ReferenceEquals(_work, work))
            {
                Summary = "Cancelled.";
            }
        }
        catch (InvalidDataException ex)
        {
            if (ReferenceEquals(_work, work))
            {
                HasError = true;
                Summary = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_work, work))
            {
                _work = null;
                IsBusy = false;
            }
        }
    }

    private void Show(OpenApiComparison result)
    {
        _result = result;
        _all = [.. result.Changes.Select(c => new OpenApiChangeViewModel(c))];
        foreach (var chip in Chips)
        {
            chip.Count = result.Count(chip.Impact);
            chip.IsSelected = false;
        }

        Summary = $"{result.Verdict} · {result.OldOperations} operations before, {result.NewOperations} now.";
        ApplyFilter();
        ResultChanged();
    }

    private void Clear()
    {
        if (_work is { } work)
        {
            _work = null;
            work.Cancel();
            IsBusy = false;
        }

        HasError = false;
        Summary = Intro;
        _result = null;
        _all = [];
        Changes.Clear();
        Selected = null;
        ResultChanged();
    }

    private void ResultChanged()
    {
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Notices));
        OnPropertyChanged(nameof(HasNotices));
        OnPropertyChanged(nameof(NoticesTitle));
    }

    [RelayCommand]
    private void Cancel() => _work?.Cancel();

    [RelayCommand]
    private async Task BrowseOldAsync() => OldSource = await host.Dialogs.OpenFileAsync("Pick the version clients use today", s_descriptions).ConfigureAwait(true) ?? OldSource;

    [RelayCommand]
    private async Task BrowseNewAsync() => NewSource = await host.Dialogs.OpenFileAsync("Pick the new version", s_descriptions).ConfigureAwait(true) ?? NewSource;

    [RelayCommand]
    private async Task SwapAsync()
    {
        (OldSource, NewSource) = (NewSource, OldSource);
        if (CanCompare)
        {
            await CompareAsync().ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void ToggleImpact(OpenApiImpactChipViewModel? chip)
    {
        if (chip is not null)
        {
            chip.IsSelected = !chip.IsSelected;
            ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        var chosen = Chips.Where(c => c.IsSelected).Select(c => c.Impact).ToHashSet();
        var text = FilterText.Trim();
        var previous = Selected;
        Changes.Clear();
        foreach (var change in _all.Where(c => (chosen.Count == 0 || chosen.Contains(c.Impact)) && c.Matches(text)))
        {
            Changes.Add(change);
        }

        Selected = previous is not null && Changes.Contains(previous) ? previous : null;
    }

    [RelayCommand]
    private async Task CopyMarkdownAsync()
    {
        if (_result is { } result)
        {
            await host.Clipboard.SetTextAsync(result.ToMarkdown(Changes.Select(c => c.Change))).ConfigureAwait(true);
            host.Notifier.ShowInfo($"Copied {Changes.Count} changes as Markdown.");
        }
    }

    [RelayCommand]
    private async Task SaveMarkdownAsync()
    {
        if (_result is not { } result
            || await host.Dialogs.SaveFileAsync("Save the changes", "api-changes.md", [new FileFilter("Markdown", ["*.md"])]).ConfigureAwait(true) is not { } path)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, result.ToMarkdown(Changes.Select(c => c.Change)), new UTF8Encoding(false)).ConfigureAwait(true);
            host.Notifier.ShowInfo($"Saved {Changes.Count} changes to {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            host.Notifier.ShowError("Couldn't save: " + ex.Message);
        }
    }

    /// <summary>Two files are the old and the new version, in that order; one goes to the first empty box.</summary>
    public async Task OpenFilesAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count >= 2)
        {
            (OldSource, NewSource) = (paths[0], paths[1]);
        }
        else if (paths.Count == 1 && OldSource.Length == 0)
        {
            OldSource = paths[0];
        }
        else if (paths.Count == 1)
        {
            NewSource = paths[0];
        }

        if (CanCompare)
        {
            await CompareAsync().ConfigureAwait(true);
        }
    }

    public void LoadExample()
    {
        OldSource = NewSource = string.Empty;
        _ = RunAsync(token => OpenApiComparer.CompareTextAsync(OpenApiExample.Old, OpenApiExample.New, token));
    }

    public void Dispose()
    {
        var work = _work;
        _work = null;
        work?.Cancel();
    }
}
