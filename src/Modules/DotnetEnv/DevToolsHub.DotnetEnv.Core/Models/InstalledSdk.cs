namespace DevToolsHub.DotnetEnv.Core.Models;

/// <summary>An SDK from <c>dotnet --list-sdks</c>: "10.0.116 [/usr/lib/dotnet/sdk]".</summary>
public sealed record InstalledSdk(DotnetVersion Version, string BasePath)
{
    /// <summary>The SDK's own folder, e.g. /usr/lib/dotnet/sdk/10.0.116.</summary>
    public string Directory => Path.Combine(BasePath, Version.ToString());
}
