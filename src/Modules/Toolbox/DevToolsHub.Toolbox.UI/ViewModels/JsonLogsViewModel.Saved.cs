using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Toolbox.UI.ViewModels;

/// <summary>A filter of the log viewer kept with a name: what was typed and picked, never anything of a log.</summary>
public sealed record SavedLogFilter
{
    public string Name { get; init; } = string.Empty;

    public string Search { get; init; } = string.Empty;

    public bool UseRegex { get; init; }

    public bool OnlyExceptions { get; init; }

    /// <summary>As typed: "-15m" is always back from the newest event.</summary>
    public string From { get; init; } = string.Empty;

    public string To { get; init; } = string.Empty;

    /// <summary>The levels that don't show, with commas: a level that no log had yet when it was saved shows.</summary>
    public string HiddenLevels { get; init; } = string.Empty;

    /// <summary>What it does, for the list.</summary>
    internal string Description
    {
        get
        {
            var hidden = HiddenLevels.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var shown = Enum.GetNames<LogLevel>().Except(hidden).ToList();
            string[] parts =
            [
                hidden.Length == 0 ? string.Empty : shown.Count <= hidden.Length ? "Only " + string.Join(", ", shown) : "Without " + string.Join(", ", hidden),
                OnlyExceptions ? "with exception" : string.Empty,
                From.Length > 0 && To.Length > 0 ? $"{From} to {To}" : From.Length > 0 ? $"from {From}" : To.Length > 0 ? $"to {To}" : string.Empty,
                UseRegex && Search.Length > 0 ? "regex " + Search : Search,
            ];
            return string.Join(" · ", parts.Where(p => p.Length > 0));
        }
    }
}

/// <summary>A saved filter in the list.</summary>
public sealed class SavedLogFilterItem(SavedLogFilter filter, bool isActive)
{
    public SavedLogFilter Filter { get; } = filter;

    public string Name => Filter.Name;

    public string Description { get; } = filter.Description;

    /// <summary>It is the filter in use.</summary>
    public bool IsActive { get; } = isActive;
}

// The filters saved with a name.
public sealed partial class JsonLogsViewModel
{
    private List<SavedLogFilter> _saved = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedFilters))]
    private IReadOnlyList<SavedLogFilterItem> _savedFilters = [];

    /// <summary>The name to save the filter in use with.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveFilterText))]
    [NotifyCanExecuteChangedFor(nameof(SaveFilterCommand))]
    private string _filterName = string.Empty;

    /// <summary>The name of the saved filter in use, or what the button is for.</summary>
    [ObservableProperty]
    private string _savedFiltersText = "Saved filters";

    /// <summary>Why the filter in use can't be saved; empty when it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveFilterHint))]
    [NotifyCanExecuteChangedFor(nameof(SaveFilterCommand))]
    private string _saveFilterHint = string.Empty;

    public bool HasSaveFilterHint => SaveFilterHint.Length > 0;

    public bool HasSavedFilters => SavedFilters.Count > 0;

    public string SaveFilterText => Find(FilterName) is null ? "Save" : "Replace";

    private bool CanSave => !HasSaveFilterHint && FilterName.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void SaveFilter()
    {
        var filter = FilterInUse() with { Name = FilterName.Trim() };
        if (Find(filter.Name) is { } old)
        {
            _saved[_saved.IndexOf(old)] = filter;
        }
        else
        {
            _saved.Add(filter);
            _saved.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }

        FilterName = string.Empty;
        SaveSettings();
        ShowSavedFilters();
        Host.Notifier.ShowInfo($"Filter saved: {filter.Name}.");
    }

    /// <summary>Filters with it, in place of the filter in use.</summary>
    [RelayCommand]
    private void UseFilter(SavedLogFilterItem? item)
    {
        if (item?.Filter is not { } filter)
        {
            return;
        }

        if (!IsList)
        {
            View = LogView.Events; // The other views are always of the whole log.
        }

        var hidden = filter.HiddenLevels.Split(',');
        Change(() =>
        {
            (_group, _endpoint) = (null, null);
            (Search, UseRegex, OnlyExceptions, From, To) = (filter.Search, filter.UseRegex, filter.OnlyExceptions, filter.From, filter.To);
            foreach (var level in Levels)
            {
                level.IsChecked = !hidden.Contains(level.Level.ToString());
            }
        });
    }

    [RelayCommand]
    private void DeleteFilter(SavedLogFilterItem? item)
    {
        if (item is not null && _saved.Remove(item.Filter))
        {
            // Back in the box: saving it again is one click while it is the one in use.
            FilterName = item.IsActive ? item.Name : FilterName;
            SaveSettings();
            ShowSavedFilters();
            OnPropertyChanged(nameof(SaveFilterText));
            Host.Notifier.ShowInfo($"Filter deleted: {item.Name}.");
        }
    }

    private SavedLogFilter? Find(string name) => _saved.Find(f => f.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    private SavedLogFilter FilterInUse() => new()
    {
        Search = Search.Trim(),
        UseRegex = UseRegex,
        OnlyExceptions = OnlyExceptions,
        From = From.Trim(),
        To = To.Trim(),
        HiddenLevels = string.Join(',', Levels.Where(l => !l.IsChecked).Select(l => l.Level)),
    };

    private void ShowSavedFilters()
    {
        var now = FilterInUse();
        SaveFilterHint = now == new SavedLogFilter() ? "There is nothing in the filter yet: search, hide a level or give a time first."
            : IsWhenWrong || HasSearchError ? "The filter in use has a mistake: put it right first."
            : string.Empty;

        // This runs at every change of the filter and, following a log, at every read of it.
        var active = !HasGroup ? _saved.Find(f => f with { Name = string.Empty } == now) : null;
        if (SavedFilters.Count != _saved.Count || SavedFilters.Any(i => i.IsActive != (i.Filter == active)) || SavedFilters.Where((item, i) => item.Filter != _saved[i]).Any())
        {
            SavedFilters = [.. _saved.Select(f => new SavedLogFilterItem(f, f == active))];
        }

        SavedFiltersText = active?.Name ?? "Saved filters";
    }
}
