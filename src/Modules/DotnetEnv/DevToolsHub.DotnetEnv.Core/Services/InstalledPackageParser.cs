using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>Reads what <c>dotnet tool list -g</c> and <c>dotnet new uninstall</c> (no arguments: a list) print, in English.</summary>
public static class InstalledPackageParser
{
    /// <summary>The table of <c>dotnet tool list -g</c>: package id, version, and commands separated by commas.</summary>
    public static IReadOnlyList<InstalledPackage> ParseTools(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output.Split('\n')
            .SkipWhile(line => !line.StartsWith("---", StringComparison.Ordinal))
            .Skip(1)
            .Select(line => line.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(cells => cells.Length >= 2 && IsPackageId(cells[0]))
            .Select(cells => NuGetVersion.TryParse(cells[1], out var version)
                ? new InstalledPackage(InstalledPackageKind.Tool, cells[0], version,
                    cells.Length > 2 ? cells[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [])
                : null)
            .OfType<InstalledPackage>()
            .ToList();
    }

    /// <summary>
    /// The list of <c>dotnet new uninstall</c>: the package at three spaces, its details below it, further in.
    /// Folders of templates have no version, so there is nothing to update and they are left out.
    /// </summary>
    public static IReadOnlyList<InstalledPackage> ParseTemplates(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var result = new List<InstalledPackage>();
        string? id = null;
        NuGetVersion? version = null;
        var fromFeed = false;
        var inTemplates = false;
        var names = new List<string>();

        void Flush()
        {
            if (id is not null && version is not null)
            {
                result.Add(new InstalledPackage(InstalledPackageKind.Template, id, version, [.. names.Distinct(StringComparer.Ordinal)], fromFeed));
            }

            (id, version, fromFeed, inTemplates) = (null, null, false, false);
            names.Clear();
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd();
            var text = line.TrimStart();
            var indent = line.Length - text.Length;
            if (text.Length == 0)
            {
                continue;
            }

            if (indent == 3)
            {
                Flush();
                id = IsPackageId(text) ? text : null;
            }
            else if (indent == 6)
            {
                inTemplates = text == "Templates:";
                if (text.StartsWith("Version:", StringComparison.Ordinal))
                {
                    _ = NuGetVersion.TryParse(text["Version:".Length..], out version);
                }
            }
            else if (inTemplates)
            {
                if (ShortName(text) is { } name)
                {
                    names.Add(name);
                }
            }
            else if (text.StartsWith("NuGetSource:", StringComparison.Ordinal))
            {
                fromFeed = true;
            }
        }

        Flush();
        return result;
    }

    /// <summary>"Avalonia .NET App (avalonia.app) C#" → "avalonia.app".</summary>
    private static string? ShortName(string line)
    {
        var close = line.LastIndexOf(')');
        var open = close < 0 ? -1 : line.LastIndexOf('(', close);
        return open < 0 ? null : line[(open + 1)..close].Split(',')[0].Trim();
    }

    /// <summary>Only what NuGet allows in an id, so nothing read here can be taken for an option or a path.</summary>
    private static bool IsPackageId(string text) =>
        text.Length is > 0 and <= 100 && (char.IsLetterOrDigit(text[0]) || text[0] == '_')
        && text.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_');
}
