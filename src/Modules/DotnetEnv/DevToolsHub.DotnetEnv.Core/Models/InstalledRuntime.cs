namespace DevToolsHub.DotnetEnv.Core.Models;

/// <summary>
/// A shared runtime from <c>dotnet --list-runtimes</c>:
/// "Microsoft.NETCore.App 10.0.16 [/usr/lib/dotnet/shared/Microsoft.NETCore.App]".
/// </summary>
public sealed record InstalledRuntime(string Name, DotnetVersion Version, string BasePath)
{
    /// <summary>The runtime's own folder, e.g. /usr/lib/dotnet/shared/Microsoft.NETCore.App/10.0.16.</summary>
    public string Directory => Path.Combine(BasePath, Version.ToString());

    /// <summary>A shorter name for lists: ".NET", "ASP.NET Core", "Windows Desktop".</summary>
    public string DisplayName => Name switch
    {
        "Microsoft.NETCore.App" => ".NET Runtime",
        "Microsoft.AspNetCore.App" => "ASP.NET Core Runtime",
        "Microsoft.WindowsDesktop.App" => "Windows Desktop Runtime",
        _ => Name,
    };
}
