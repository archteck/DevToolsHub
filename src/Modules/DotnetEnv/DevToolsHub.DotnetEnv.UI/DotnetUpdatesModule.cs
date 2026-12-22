using DevToolsHub.Abstractions;
using DevToolsHub.DotnetEnv.Core.Services;
using DevToolsHub.DotnetEnv.UI.ViewModels;
using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.DotnetEnv.UI;

public sealed class DotnetUpdatesModule : IToolModule
{
    public string Id => PackageUpdatesSettings.ModuleId;

    public string Title => ".NET tools and templates";

    public string Description => "Update the global dotnet tools and the dotnet new templates of this machine";

    public ToolGroup Group => ToolGroup.PackagesAndSdks;

    public string Icon => "DotnetTools";

    public IReadOnlyList<string> Keywords { get; } =
        ["dotnet", "tool", "global", "template", "dotnet new", "update", "upgrade", "machine", "outdated", "dotnet-ef"];

    public object CreateViewModel(IToolHost host) =>
        new DotnetUpdatesViewModel(host, new PackageUpdater(new DotnetCli(), new NuGetClient(credentialProvider: new AzureArtifactsCredentialProvider())));
}
