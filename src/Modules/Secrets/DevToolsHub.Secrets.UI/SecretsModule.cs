using DevToolsHub.Abstractions;
using DevToolsHub.Secrets.Core.Services;
using DevToolsHub.Secrets.UI.ViewModels;

namespace DevToolsHub.Secrets.UI;

public sealed class SecretsModule : IToolModule
{
    public string Id => SettingsStore.ModuleId;

    public string Title => "User secrets";

    public string Description => "See and edit the user secrets of every project in your repositories";

    public ToolGroup Group => ToolGroup.Configuration;

    public string Icon => "UserSecrets";

    public IReadOnlyList<string> Keywords { get; } =
        ["secrets", "user-secrets", "usersecretsid", "secrets.json", "connection string", "api key", "config"];

    public object CreateViewModel(IToolHost host) => new SecretsViewModel(host, UserSecretsPaths.ForCurrentUser());
}
