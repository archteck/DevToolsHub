using Avalonia.Data.Converters;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>Support states to the Pill classes (good, warn, bad, info).</summary>
public static class Converters
{
    public static FuncValueConverter<string?, bool> IsGood { get; } = new(s => s == "good");

    public static FuncValueConverter<string?, bool> IsWarn { get; } = new(s => s == "warn");

    public static FuncValueConverter<string?, bool> IsBad { get; } = new(s => s == "bad");

    public static FuncValueConverter<string?, bool> IsInfo { get; } = new(s => s == "info");
}

/// <summary>Colours of the .editorconfig profile changes.</summary>
public static class EditorConfigConverters
{
    public static FuncValueConverter<DevToolsHub.Repos.Core.EditorConfigChangeKind, bool> IsAdded { get; } = new(k => k == DevToolsHub.Repos.Core.EditorConfigChangeKind.Added);

    public static FuncValueConverter<DevToolsHub.Repos.Core.EditorConfigChangeKind, bool> IsRemoved { get; } = new(k => k == DevToolsHub.Repos.Core.EditorConfigChangeKind.Removed);

    public static FuncValueConverter<DevToolsHub.Repos.Core.EditorConfigChangeKind, bool> IsChanged { get; } = new(k => k == DevToolsHub.Repos.Core.EditorConfigChangeKind.Changed);
}
