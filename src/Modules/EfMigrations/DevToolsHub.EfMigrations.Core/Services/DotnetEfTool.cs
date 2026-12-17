using ArchTeck.AppKit.Tools;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>Where dotnet-ef stands for a project.</summary>
public enum ToolState
{
    /// <summary><c>dotnet ef</c> runs.</summary>
    Ready,

    /// <summary>Neither a global tool nor in the repository's tool manifest.</summary>
    NotInstalled,

    /// <summary>The repository's tool manifest lists dotnet-ef, but <c>dotnet tool restore</c> hasn't run.</summary>
    NotRestored,

    /// <summary>Installed as a global tool, but <c>dotnet ef</c> fails (wrong .NET runtime, broken install, ...).</summary>
    InstalledButFails,
}

/// <summary>What the dotnet-ef check found.</summary>
/// <param name="Version">The version <c>dotnet ef --version</c> reported, when it ran.</param>
/// <param name="InstalledVersion">The version <c>dotnet tool list --global</c> lists, when it doesn't run.</param>
/// <param name="Problem">Why it doesn't run, in a sentence, when it can tell.</param>
/// <param name="Output">What the failed check printed, for the log.</param>
public sealed record ToolStatus(
    ToolState State,
    string? Version,
    string? InstalledVersion,
    string? Problem,
    IReadOnlyList<OutputLine> Output);

/// <summary>Finds out whether <c>dotnet ef</c> runs, and if not, why.</summary>
public static class DotnetEfTool
{
    /// <summary>
    /// Runs <c>dotnet ef --version</c>; when it fails, asks <c>dotnet tool list --global</c> whether dotnet-ef is
    /// installed anyway, so the app doesn't offer to install a tool that is already there.
    /// </summary>
    public static async Task<ToolStatus> CheckAsync(IEfRunner runner, string directory, string? manifest, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var check = EfCommandBuilder.ToolVersion(directory);
        var result = await runner.RunAsync(check, ct: ct).ConfigureAwait(false);
        var version = result.Succeeded ? EfOutput.ParseToolVersion(result.Lines) : null;
        if (version is not null)
        {
            return new ToolStatus(ToolState.Ready, version, null, null, []);
        }

        var output = new List<OutputLine> { new(OutputLevel.Command, "> " + check.DisplayText) };
        output.AddRange(result.Lines);
        output.Add(new OutputLine(OutputLevel.Info, $"dotnet used by the app: {DotnetTools.ResolveDotnet()}"));
        var problem = Explain(result.Lines);
        if (manifest is not null)
        {
            return new ToolStatus(ToolState.NotRestored, null, null, problem, output);
        }

        var list = EfCommandBuilder.ListGlobalTools(directory);
        var listed = await runner.RunAsync(list, ct: ct).ConfigureAwait(false);
        var installed = listed.Succeeded ? EfOutput.ParseGlobalToolVersion(listed.Lines, EfCommandBuilder.ToolPackage) : null;
        if (installed is null)
        {
            return new ToolStatus(ToolState.NotInstalled, null, null, problem, output);
        }

        output.Add(new OutputLine(OutputLevel.Command, "> " + list.DisplayText));
        output.AddRange(listed.Lines);
        return new ToolStatus(ToolState.InstalledButFails, null, installed, problem, output);
    }

    /// <summary>One sentence on why <c>dotnet ef</c> didn't run, from what it printed; null when unclear.</summary>
    public static string? Explain(IEnumerable<OutputLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = string.Join('\n', lines.Select(l => l.Text));
        if (Has("You must install or update .NET") || Has("Microsoft.NETCore.App") || Has("framework was not found"))
        {
            return "it needs a .NET runtime that the dotnet the app uses doesn't have";
        }

        if (Has("dotnet-ef does not exist") || Has("could not be found on the PATH"))
        {
            return "dotnet can't find the dotnet-ef command";
        }

        if (Has("A compatible .NET SDK was not found"))
        {
            return "the repository's global.json asks for a .NET SDK that isn't installed";
        }

        return EfOutput.FirstError(lines);

        bool Has(string s) => text.Contains(s, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when <c>dotnet tool install</c> refused because the tool is already there: not a failure.</summary>
    public static bool IsAlreadyInstalled(IEnumerable<OutputLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Any(l => l.Text.Contains("is already installed", StringComparison.OrdinalIgnoreCase));
    }
}
