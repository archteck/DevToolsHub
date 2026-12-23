using DevToolsHub.Abstractions;
using DevToolsHub.HttpFile.UI.ViewModels;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.HttpFile.UI;

public sealed class OpenApiCompareModule : IToolModule
{
    public string Id => "openapi-compare";

    public string Title => "Compare APIs";

    public string Description => "Two versions of an OpenAPI description: what breaks the clients, such as the ones Kiota generates, and what is only new";

    public ToolGroup Group => ToolGroup.HttpAndApis;

    public string Icon => "CompareApis";

    public IReadOnlyList<string> Keywords { get; } =
        ["openapi", "swagger", "breaking changes", "compare", "diff", "contract", "version", "kiota", "nswag", "client", "compatibility"];

    public object CreateViewModel(IToolHost host) => new OpenApiCompareViewModel(host, new GitRunner());
}
