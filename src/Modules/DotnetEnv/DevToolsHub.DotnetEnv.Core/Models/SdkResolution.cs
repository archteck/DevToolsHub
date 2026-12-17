namespace DevToolsHub.DotnetEnv.Core.Models;

/// <summary>Which installed SDK a folder ends up with, and why.</summary>
public sealed record SdkResolution(
    DotnetVersion? Selected,
    string Policy,
    bool AllowPrerelease,
    string Explanation,
    IReadOnlyList<string> Warnings)
{
    public bool Succeeded => Selected is not null;
}
