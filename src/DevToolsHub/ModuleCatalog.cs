using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.UI;

namespace DevToolsHub;

/// <summary>
/// Every tool of the hub. Modules are listed here in code (no plugin loading): a new module adds its
/// list to <see cref="All"/>.
/// </summary>
internal static class ModuleCatalog
{
    public static IReadOnlyList<IToolModule> All { get; } = [.. ToolboxModules.All];

    public static string GroupTitle(ToolGroup group) => group switch
    {
        ToolGroup.DotnetProject => ".NET projects",
        ToolGroup.HttpAndApis => "HTTP and APIs",
        ToolGroup.EncodeAndConvert => "Encode and convert",
        ToolGroup.Generate => "Generate",
        ToolGroup.Text => "Text",
        _ => group.ToString(),
    };
}
