using DevToolsHub.Abstractions;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Packages.UI.ViewModels;

namespace DevToolsHub.Packages.UI;

public sealed class PackagesModule : IToolModule
{
    public string Id => SettingsStore.ModuleId;

    public string Title => "NuGet packages";

    public string Description => "Find outdated, vulnerable and deprecated packages in your repositories and update their versions";

    public ToolGroup Group => ToolGroup.PackagesAndSdks;

    public string Icon => "Packages";

    public IReadOnlyList<string> Keywords { get; } =
        ["nuget", "packages", "outdated", "vulnerable", "deprecated", "update", "version", "cpm", "feed", "azure artifacts"];

    public object CreateViewModel(IToolHost host) =>
        new PackagesViewModel(host, new NuGetClient(credentialProvider: new AzureArtifactsCredentialProvider()));
}
