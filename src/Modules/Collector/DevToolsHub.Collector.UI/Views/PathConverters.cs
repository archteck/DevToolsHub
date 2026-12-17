using Avalonia.Data.Converters;

namespace DevToolsHub.Collector.UI.Views;

/// <summary>A path's file name, or its folder, for the solution list.</summary>
public static class PathConverters
{
    public static readonly IValueConverter FileName = new FuncValueConverter<string?, string>(p =>
        string.IsNullOrWhiteSpace(p) ? string.Empty : Path.GetFileName(p));

    public static readonly IValueConverter Folder = new FuncValueConverter<string?, string>(p =>
        string.IsNullOrWhiteSpace(p) ? string.Empty : Path.GetDirectoryName(p) ?? string.Empty);
}
