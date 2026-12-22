using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Models;

public enum InstalledPackageKind
{
    /// <summary>A global tool: <c>dotnet tool list -g</c>.</summary>
    Tool,

    /// <summary>A template package for <c>dotnet new</c>.</summary>
    Template,
}

/// <summary>A .NET global tool or a <c>dotnet new</c> template package installed for this user.</summary>
/// <param name="Provides">The commands of a tool, or the short names of the templates.</param>
/// <param name="FromFeed">False for templates installed from a file: no feed has newer ones.</param>
public sealed record InstalledPackage(
    InstalledPackageKind Kind,
    string Id,
    NuGetVersion Version,
    IReadOnlyList<string> Provides,
    bool FromFeed = true);
