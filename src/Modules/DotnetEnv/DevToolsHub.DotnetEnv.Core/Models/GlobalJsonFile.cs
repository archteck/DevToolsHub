namespace DevToolsHub.DotnetEnv.Core.Models;

/// <summary>What a global.json asks for. Values the file doesn't set are null.</summary>
public sealed record GlobalJsonFile(
    string FilePath,
    string? VersionText,
    DotnetVersion? Version,
    string? RollForward,
    bool? AllowPrerelease,
    IReadOnlyList<string> Paths,
    string? ErrorMessage,
    string? TestRunner,
    string? ParseError = null)
{
    public bool HasSdkSection => VersionText is not null || RollForward is not null || AllowPrerelease is not null
                                 || Paths.Count > 0 || ErrorMessage is not null;

    public string Directory => System.IO.Path.GetDirectoryName(FilePath) ?? string.Empty;
}
