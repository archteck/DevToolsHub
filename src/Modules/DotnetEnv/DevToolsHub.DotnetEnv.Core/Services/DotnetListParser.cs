using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>Parses the output of <c>dotnet --list-sdks</c> and <c>dotnet --list-runtimes</c>.</summary>
public static class DotnetListParser
{
    /// <summary>Lines like "10.0.116 [/usr/lib/dotnet/sdk]". Unknown lines are skipped.</summary>
    public static IReadOnlyList<InstalledSdk> ParseSdks(string output)
    {
        var result = new List<InstalledSdk>();
        foreach (var line in Lines(output))
        {
            if (TrySplit(line, out var head, out var path) && DotnetVersion.TryParse(head, out var version))
            {
                result.Add(new InstalledSdk(version, path));
            }
        }

        return [.. result.OrderBy(s => s.Version)];
    }

    /// <summary>Lines like "Microsoft.NETCore.App 10.0.16 [/usr/lib/dotnet/shared/Microsoft.NETCore.App]".</summary>
    public static IReadOnlyList<InstalledRuntime> ParseRuntimes(string output)
    {
        var result = new List<InstalledRuntime>();
        foreach (var line in Lines(output))
        {
            if (!TrySplit(line, out var head, out var path))
            {
                continue;
            }

            var space = head.LastIndexOf(' ');
            if (space <= 0)
            {
                continue;
            }

            var name = head[..space].Trim();
            if (DotnetVersion.TryParse(head[(space + 1)..], out var version))
            {
                result.Add(new InstalledRuntime(name, version, path));
            }
        }

        return [.. result.OrderBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Version)];
    }

    private static string[] Lines(string output) =>
        (output ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // "<head> [<path>]": the path can hold spaces and brackets, so take the first " [" and the last "]".
    private static bool TrySplit(string line, out string head, out string path)
    {
        head = string.Empty;
        path = string.Empty;
        var open = line.IndexOf(" [", StringComparison.Ordinal);
        if (open <= 0 || !line.EndsWith(']'))
        {
            return false;
        }

        head = line[..open].Trim();
        path = line[(open + 2)..^1];
        return path.Length > 0;
    }
}
