using DevToolsHub.Abstractions;
using DevToolsHub.EfMigrations.UI;
using DevToolsHub.HttpFile.UI;
using DevToolsHub.DotnetEnv.UI;
using DevToolsHub.Secrets.UI;
using DevToolsHub.Packages.UI;
using DevToolsHub.Collector.UI;
using DevToolsHub.Kiota.UI;
using DevToolsHub.Toolbox.UI;
using DevToolsHub.Repos.UI;

namespace DevToolsHub;

/// <summary>
/// Every tool of the hub. Modules are listed here in code (no plugin loading): a new module adds its
/// list to <see cref="All"/>.
/// </summary>
internal static class ModuleCatalog
{
    public static IReadOnlyList<IToolModule> All { get; } =
    [
        new EfMigrationsModule(),
        new HttpFileModule(),
        new DotnetEnvModule(),
        new DotnetUpdatesModule(),
        new SecretsModule(),
        new PackagesModule(),
        new CollectorModule(),
        new KiotaModule(),
        new OpenApiCompareModule(),
        .. RepoToolModules.All,
        .. ToolboxModules.All,
    ];

    public static string GroupTitle(ToolGroup group) => group switch
    {
        ToolGroup.DotnetProject => ".NET projects",
        ToolGroup.Repositories => "Repositories",
        ToolGroup.HttpAndApis => "HTTP and APIs",
        ToolGroup.WebServerAndSql => "IIS, web.config and SQL",
        ToolGroup.EncodeAndConvert => "Encode and convert",
        ToolGroup.Generate => "Generate",
        ToolGroup.Text => "Text",
        _ => group.ToString(),
    };
}
