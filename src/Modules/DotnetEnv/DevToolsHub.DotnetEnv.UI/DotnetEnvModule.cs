using DevToolsHub.Abstractions;
using DevToolsHub.DotnetEnv.Core.Services;
using DevToolsHub.DotnetEnv.UI.ViewModels;

namespace DevToolsHub.DotnetEnv.UI;

public sealed class DotnetEnvModule : IToolModule
{
    public string Id => SettingsStore.ModuleId;

    public string Title => ".NET SDKs and runtimes";

    public string Description => "See the installed SDKs and runtimes, which one each global.json picks, and remove the old ones";

    public ToolGroup Group => ToolGroup.PackagesAndSdks;

    public string Icon => "Sdks";

    public IReadOnlyList<string> Keywords { get; } =
        ["dotnet", "sdk", "runtime", "global.json", "version", "uninstall", "rollforward", "environment"];

    public object CreateViewModel(IToolHost host) =>
        new DotnetEnvViewModel(host, new DotnetCli(), RemovalPlanner.ForCurrentMachine(), FileSystemProbe.DeleteTarget);
}
