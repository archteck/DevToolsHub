using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Abstractions;

namespace DevToolsHub.ViewModels;

/// <summary>A tool in the side bar.</summary>
public sealed partial class ToolItemViewModel(IToolModule module) : ObservableObject
{
    public IToolModule Module { get; } = module;

    public string Id => Module.Id;

    public string Title => Module.Title;

    public string Description => Module.Description;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FavoriteGlyph))]
    private bool _isFavorite;

    /// <summary>Header shown above this item when it starts a group in the filtered list; null otherwise.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasHeader))]
    private string? _header;

    public bool HasHeader => Header is not null;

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
