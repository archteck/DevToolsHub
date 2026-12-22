using DevToolsHub.Abstractions;
using DevToolsHub.HttpFile.Core.Services;
using DevToolsHub.HttpFile.UI.Services;
using DevToolsHub.HttpFile.UI.ViewModels;

namespace DevToolsHub.HttpFile.UI;

public sealed class HttpFileModule : IToolModule
{
    public string Id => SettingsStore.ModuleId;

    public string Title => ".http files";

    public string Description => "Open, edit and send the requests in your .http files, with their environments and secrets";

    public ToolGroup Group => ToolGroup.HttpAndApis;

    public string Icon => "HttpFile";

    public IReadOnlyList<string> Keywords { get; } =
        ["http", "rest", "request", "api", "client", "curl", "environment", "send", "postman"];

    public object CreateViewModel(IToolHost host) => new HttpFileViewModel(host, new HttpSender());
}
