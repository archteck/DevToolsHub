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

    /// <summary>▸ when folded (with the number of tools hidden), ▾ when open.</summary>
    public string Glyph => !CanFold ? string.Empty : IsCollapsed ? $"▸ {count}" : "▾";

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

    public string Badge => Module.Badge;

    /// <summary>Used by the styles to colour the tile: "Generate", "DotnetProject"...</summary>
    public string GroupKey => Module.Group.ToString();

    public IToolModule Module { get; } = module;

    public string Id => Module.Id;

    public string Title => Module.Title;

    public string Description => Module.Description;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FavoriteGlyph))]
    private bool _isFavorite;

    public string GroupTitle => ModuleCatalog.GroupTitle(Module.Group);

    /// <summary>The header of the part of the list this tool is in (a group, or favourites).</summary>
    public string? Header { get; set; }

    public string FavoriteGlyph => IsFavorite ? "★" : "☆";

    public bool Matches(string search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        return search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(word =>
            Title.Contains(word, StringComparison.OrdinalIgnoreCase)
            || Description.Contains(word, StringComparison.OrdinalIgnoreCase)
            || Module.Keywords.Any(k => k.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }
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
