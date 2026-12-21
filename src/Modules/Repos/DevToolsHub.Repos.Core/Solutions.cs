using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>What a classic .sln holds, read without loading it: enough to show before it is converted.</summary>
public sealed record SolutionSummary(
    string Path,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> Folders,
    IReadOnlyList<string> Configurations,
    IReadOnlyList<string> Platforms,
    string? VisualStudioVersion)
{
    /// <summary>The .slnx that converting writes: same folder, same name.</summary>
    public string SlnxPath => System.IO.Path.ChangeExtension(Path, ".slnx");

    public bool HasSlnx => File.Exists(SlnxPath);
}

/// <summary>Reads .sln files, and turns them into .slnx with the .NET SDK's own <c>dotnet sln migrate</c>.</summary>
public static partial class SolutionFiles
{
    /// <summary>A solution folder's project type: its "path" is only its name.</summary>
    public const string SolutionFolderType = "2150E333-8FDC-42A3-9474-1A3956D46DE8";

    [GeneratedRegex("""^Project\("\{(?<type>[^}]+)\}"\)\s*=\s*"(?<name>[^"]*)"\s*,\s*"(?<path>[^"]*)"\s*,""", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectLine();

    [GeneratedRegex(@"^\s*(?<config>[^|=]+)\|(?<platform>[^=]+?)\s*=", RegexOptions.CultureInvariant)]
    private static partial Regex ConfigurationLine();

    /// <summary>The .sln files under the folder, nearest first.</summary>
    public static IReadOnlyList<string> Find(string root, CancellationToken cancellationToken = default) =>
        [.. FolderWalker.Files(root, name => name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken)];

    public static SolutionSummary Read(string path) => Parse(path, File.ReadAllText(path));

    public static SolutionSummary Parse(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var projects = new List<string>();
        var folders = new List<string>();
        var configurations = new List<string>();
        var platforms = new List<string>();
        string? version = null;
        var inConfigurations = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("VisualStudioVersion", StringComparison.Ordinal) && line.Split('=') is [_, var value])
            {
                version = value.Trim();
            }
            else if (ProjectLine().Match(line) is { Success: true } project)
            {
                if (project.Groups["type"].Value.Equals(SolutionFolderType, StringComparison.OrdinalIgnoreCase))
                {
                    folders.Add(project.Groups["name"].Value);
                }
                else
                {
                    projects.Add(project.Groups["path"].Value.Replace('\\', '/'));
                }
            }
            else if (line.StartsWith("GlobalSection(SolutionConfigurationPlatforms)", StringComparison.Ordinal))
            {
                inConfigurations = true;
            }
            else if (line.StartsWith("EndGlobalSection", StringComparison.Ordinal))
            {
                inConfigurations = false;
            }
            else if (inConfigurations && ConfigurationLine().Match(line) is { Success: true } configuration)
            {
                Add(configurations, configuration.Groups["config"].Value.Trim());
                Add(platforms, configuration.Groups["platform"].Value.Trim());
            }
        }

        return new SolutionSummary(path, projects, folders, configurations, platforms, version);

        static void Add(List<string> list, string value)
        {
            if (!list.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(value);
            }
        }
    }
}

/// <summary>The result of a dotnet command.</summary>
public sealed record DotnetResult(int ExitCode, string Output, string Error)
{
    public bool Success => ExitCode == 0;

    public string Message => (Error.Trim().Length > 0 ? Error : Output).Trim();
}

/// <summary>Turns a .sln into a .slnx; tests give a fake.</summary>
public interface ISolutionMigrator
{
    /// <summary>Null when dotnet isn't installed.</summary>
    Task<DotnetResult?> MigrateAsync(string slnPath, CancellationToken cancellationToken = default);
}

/// <summary>
/// <c>dotnet sln &lt;file&gt; migrate</c> (SDK 9.0.200 and later): the SDK's own converter, the same code Visual
/// Studio uses, so configurations, folders and solution items come out as Visual Studio would write them.
/// </summary>
public sealed class DotnetSolutionMigrator : ISolutionMigrator
{
    public async Task<DotnetResult?> MigrateAsync(string slnPath, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(slnPath) ?? Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add("sln");
        start.ArgumentList.Add(slnPath);
        start.ArgumentList.Add("migrate");
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                cancellationToken.ThrowIfCancellationRequested();
                return new DotnetResult(-1, string.Empty, "dotnet sln migrate didn't finish in a minute.");
            }

            return new DotnetResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (Win32Exception)
        {
            return null;
        }
    }
}

/// <summary>Converts one solution and says what happened, in words for the status line.</summary>
public static class SolutionConverter
{
    public static async Task<(bool Success, string Message)> ConvertAsync(ISolutionMigrator migrator, string slnPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(migrator);
        var result = await migrator.MigrateAsync(slnPath, cancellationToken).ConfigureAwait(false);
        var slnx = Path.ChangeExtension(slnPath, ".slnx");
        if (result is null)
        {
            return (false, "dotnet wasn't found: install the .NET SDK 9.0.200 or later.");
        }

        if (!result.Success || !File.Exists(slnx))
        {
            var message = result.Message;
            if (message.Contains("migrate", StringComparison.OrdinalIgnoreCase) && message.Contains("unrecognized", StringComparison.OrdinalIgnoreCase))
            {
                message = "This SDK has no 'dotnet sln migrate': it needs the .NET SDK 9.0.200 or later.";
            }

            return (false, string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(slnPath)} wasn't converted: {message}"));
        }

        return (true, $"{Path.GetFileName(slnx)} written next to {Path.GetFileName(slnPath)}.");
    }
}
