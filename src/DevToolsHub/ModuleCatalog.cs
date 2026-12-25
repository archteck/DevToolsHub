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
        new PackagesModule(),
        new DotnetEnvModule(),
        new DotnetUpdatesModule(),
        new SecretsModule(),
        new CollectorModule(),
        new KiotaModule(),
        new OpenApiCompareModule(),
        .. RepoToolModules.All,
        .. ToolboxModules.All,
    ];

    public static string GroupTitle(ToolGroup group) => group switch
    {
        ToolGroup.Repositories => "Repositories",
        ToolGroup.GitHub => "GitHub",
        ToolGroup.PackagesAndSdks => "Packages and SDKs",
        ToolGroup.Configuration => "Configuration",
        ToolGroup.BuildAndDiagnose => "Build and diagnose",
        ToolGroup.Upgrade => "Upgrade",
        ToolGroup.HttpAndApis => "HTTP and APIs",
        ToolGroup.DataAndSql => "Data and SQL",
        ToolGroup.EncodeAndConvert => "Encode and convert",
        ToolGroup.Generate => "Generate",
        ToolGroup.Text => "Text",
        _ => group.ToString(),
    };

    /// <summary>
    /// The groups folded in the side bar, by today's titles: up to 1.35 there were two bigger ones, and folding one
    /// hid the tools that are now in these.
    /// </summary>
    public static List<string> CurrentGroups(IEnumerable<string> titles) =>
        [.. titles.SelectMany(t => t switch
        {
            ".NET projects" => ["Packages and SDKs", "Configuration", "Build and diagnose", "Upgrade"],
            "IIS, web.config and SQL" => ["Data and SQL"],
            _ => (string[])[t],
        }).Distinct(StringComparer.Ordinal)];
}
