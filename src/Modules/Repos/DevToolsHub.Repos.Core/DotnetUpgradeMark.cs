using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>
/// The line that a .NET upgrade made by the app leaves at the end of its commit, for Pull requests to tell it apart. It is in
/// the commit, and not in the pull request, so that it is gone when somebody pushes something else. Anyone who can write to the
/// repository can write it too: it saves opening every file, and it isn't a proof of who made it.
/// </summary>
public static partial class DotnetUpgradeMark
{
    /// <summary>The last line of the message, after an empty one.</summary>
    /// <param name="target">Such as "net12.0".</param>
    public static string Line(string target) => "DevToolsHub-Upgrade: " + target;

    /// <summary>"net12.0", or null when the message doesn't end with the line.</summary>
    public static string? Target(string commitMessage)
    {
        ArgumentNullException.ThrowIfNull(commitMessage);
        return Mark().Match(commitMessage) is { Success: true } match ? match.Groups[1].Value : null;
    }

    /// <summary>A file that an upgrade changes. Code that somebody had to fix isn't one, and has to be read.</summary>
    public static bool IsUpgraded(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Project().IsMatch(path) || IsBuild(path);
    }

    /// <summary>A pipeline, a workflow or a Dockerfile: what runs with the secrets of the build.</summary>
    public static bool IsBuild(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Build().IsMatch(path);
    }

    [GeneratedRegex(@"(?:^|\n)DevToolsHub-Upgrade: (net\d{1,3}\.\d{1,3})\s*\z")]
    private static partial Regex Mark();

    [GeneratedRegex(@"(?:\.(?:csproj|fsproj|vbproj|props|targets|pubxml)|(?:^|/)(?:global|dotnet-tools|packages\.lock)\.json)\z", RegexOptions.IgnoreCase)]
    private static partial Regex Project();

    [GeneratedRegex(@"(?:\.ya?ml|(?:^|/)Dockerfile[^/]*|\.Dockerfile)\z", RegexOptions.IgnoreCase)]
    private static partial Regex Build();
}
