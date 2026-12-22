using DevToolsHub.Abstractions;
using DevToolsHub.Kiota.Core.Services;
using DevToolsHub.Kiota.UI.Services;
using DevToolsHub.Kiota.UI.ViewModels;

namespace DevToolsHub.Kiota.UI;

public sealed class KiotaModule : IToolModule
{
    public string Id => SettingsService.ModuleId;

    public string Title => "API client generator";

    public string Description => "Generate, update and refresh API clients from an OpenAPI description with Microsoft Kiota";

    public ToolGroup Group => ToolGroup.HttpAndApis;

    public string Icon => "ApiClient";

    public IReadOnlyList<string> Keywords { get; } =
        ["kiota", "openapi", "swagger", "client", "generate", "sdk", "rest", "api"];

    public object CreateViewModel(IToolHost host)
        => new KiotaViewModel(new KiotaService(new ProcessRunner()), new SettingsService(host.Settings), new HubUiService(host));
}
