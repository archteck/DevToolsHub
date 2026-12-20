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
