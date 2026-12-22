using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;

namespace DevToolsHub.ViewModels;

/// <summary>A row of the side bar: a group header or a tool.</summary>
public abstract class NavEntry : ObservableObject
{
    public abstract bool IsSelectable { get; }
}

public sealed class GroupHeaderViewModel(string title, bool isCollapsed = false, int count = 0, bool canFold = false) : NavEntry
{
    public string Title { get; } = title;

    public bool IsCollapsed { get; } = isCollapsed;

    public bool CanFold { get; } = canFold;

    /// <summary>The arrow at the end of the title: to the right when folded, down when open.</summary>
    public string? Chevron => !CanFold ? null : IsCollapsed ? "ChevronRight" : "ChevronDown";

    /// <summary>How many tools a folded group hides.</summary>
    public string CountText => IsCollapsed ? count.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    public override bool IsSelectable => false;
}

/// <summary>A group of tools on the home page.</summary>
public sealed class HomeGroupViewModel(string title, string groupKey, IReadOnlyList<ToolItemViewModel> tools)
{
    public string Title { get; } = title;

    public string GroupKey { get; } = groupKey;

    public IReadOnlyList<ToolItemViewModel> Tools { get; } = tools;
}

/// <summary>A tool in the side bar.</summary>
public sealed partial class ToolItemViewModel(IToolModule module) : NavEntry
{
    public override bool IsSelectable => true;

    public string Icon => Module.Icon;

    /// <summary>Colours the icon: "Generate", "Repositories"...</summary>
    public string GroupKey => Module.Group.ToString();

    public IToolModule Module { get; } = module;

    public string Id => Module.Id;

    public string Title => Module.Title;

    public string Description => Module.Description;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FavoriteIcon), nameof(FavoriteTip))]
    private bool _isFavorite;

    /// <summary>The first result of a search, the one Enter opens.</summary>
    [ObservableProperty]
    private bool _isBestMatch;

    public string GroupTitle => ModuleCatalog.GroupTitle(Module.Group);

    /// <summary>The header of the part of the list this tool is in (a group, or favourites).</summary>
    public string? Header { get; set; }

    public string FavoriteIcon => IsFavorite ? "StarFilled" : "Star";

    public string FavoriteTip => IsFavorite ? "Take it out of Favourites" : "Keep it in Favourites";

    public bool Matches(string search) => string.IsNullOrWhiteSpace(search) || Score(search) > 0;

    /// <summary>
    /// How well the tool fits the search, 0 when a word isn't found: the title counts most, then the keywords
    /// (the first ones are what the tool is about), and the description only decides when nothing else does.
    /// </summary>
    public int Score(string search)
    {
        ArgumentNullException.ThrowIfNull(search);
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var phrase = string.Join(' ', words);
        var total = Title.Contains(phrase, StringComparison.OrdinalIgnoreCase) ? 40 : KeywordScore(phrase);
        foreach (var word in words)
        {
            var title = TitleScore(word);
            var keyword = KeywordScore(word);
            var score = title + keyword + (Description.Contains(word, StringComparison.OrdinalIgnoreCase) ? 5 : 0);
            if (score == 0)
            {
                return 0;
            }

            total += score;
        }

        return words.Length == 0 ? 0 : total;
    }

    private int TitleScore(string word)
    {
        var at = Title.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? 0 : at == 0 ? 100 : char.IsLetterOrDigit(Title[at - 1]) ? 50 : 80;
    }

    private int KeywordScore(string word)
    {
        var best = 0;
        for (var i = 0; i < Module.Keywords.Count; i++)
        {
            var keyword = Module.Keywords[i];
            var score = keyword.Equals(word, StringComparison.OrdinalIgnoreCase) ? 40 - Math.Min(i, 10)
                : keyword.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? 25 - Math.Min(i, 10)
                : keyword.Contains(word, StringComparison.OrdinalIgnoreCase) ? 10
                : 0;
            best = Math.Max(best, score);
        }

        return best;
    }
}

/// <summary>A line of the message history.</summary>
public sealed record StatusEntry(DateTime Time, string Message, bool IsError)
{
    public string TimeText => Time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Another tool that fits what was pasted or dropped: a chip under the tool's title.</summary>
public sealed class SuggestionViewModel(ToolItemViewModel tool, string what)
{
    public ToolItemViewModel Tool { get; } = tool;

    public string What { get; } = what;

    public string Title => Tool.Title;
}

/// <summary>A group of tools on the settings page, each with its switch.</summary>
public sealed class SettingsGroupViewModel(string title, string groupKey, IReadOnlyList<ToolToggleViewModel> tools)
{
    public string Title { get; } = title;

    public string GroupKey { get; } = groupKey;

    public IReadOnlyList<ToolToggleViewModel> Tools { get; } = tools;

    public void SetAll(bool enabled)
    {
        foreach (var tool in Tools)
        {
            tool.IsEnabled = enabled;
        }
    }
}

/// <summary>A tool on the settings page: turned off, it is hidden and never created.</summary>
public sealed partial class ToolToggleViewModel(ToolItemViewModel tool, bool isEnabled, Action<string, bool> changed) : ObservableObject
{
    public ToolItemViewModel Tool { get; } = tool;

    [ObservableProperty]
    private bool _isEnabled = isEnabled;

    partial void OnIsEnabledChanged(bool value) => changed(Tool.Id, value);
}
