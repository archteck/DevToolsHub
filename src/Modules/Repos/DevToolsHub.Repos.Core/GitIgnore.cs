using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DevToolsHub.Repos.Core;

/// <summary>A short set of .gitignore lines for one kind of thing (an editor, an OS, secrets...).</summary>
public sealed record GitIgnoreBlock(string Id, string Title, string Description, IReadOnlyList<string> Lines)
{
    /// <summary>The block's patterns (its comment lines left out).</summary>
    public IEnumerable<string> Patterns => Lines.Where(l => l.Length > 0 && !l.StartsWith('#'));
}

/// <summary>
/// Reads, merges and writes .gitignore files. The full Visual Studio / .NET file comes from the SDK's own
/// <c>dotnet new gitignore</c>; the small blocks here add what it leaves out or stand in when there is no SDK.
/// </summary>
public static class GitIgnore
{
    public const string FileName = ".gitignore";

    /// <summary>The comment that marks the lines kept from a .gitignore replaced by a template.</summary>
    public const string KeptHeader = "# Kept from the previous .gitignore";

    public static IReadOnlyList<GitIgnoreBlock> Blocks { get; } =
    [
        new("dotnet", ".NET and Visual Studio (short)", "Build output, Visual Studio and user files, test results, NuGet packages. For the full list use dotnet new gitignore.",
        [
            "# .NET build output and Visual Studio",
            "[Bb]in/",
            "[Oo]bj/",
            "[Ll]og/",
            "[Ll]ogs/",
            ".vs/",
            "*.user",
            "*.suo",
            "*.userosscache",
            "*.sln.docstates",
            "*.rsuser",
            "[Tt]est[Rr]esult*/",
            "*.trx",
            "coverage*.json",
            "coverage*.xml",
            "*.coverage",
            "*.nupkg",
            "*.snupkg",
            "**/[Pp]ackages/*",
            "!**/[Pp]ackages/build/",
            "project.lock.json",
            "artifacts/",
        ]),
        new("publish", "Publish output and IIS", "Folders written by dotnet publish and Web Deploy, and the per-user publish settings.",
        [
            "# Publish output",
            "[Pp]ublish/",
            "PublishScripts/",
            "*.pubxml.user",
            "*.publishproj",
            "*.azurePubxml",
            "*.publishsettings",
        ]),
        new("secrets", "Secrets and local settings", "Files that hold passwords or one developer's settings: .env, local appsettings, certificates with keys.",
        [
            "# Secrets and local settings",
            ".env",
            ".env.*",
            "!.env.example",
            "appsettings.*.local.json",
            "appsettings.Local.json",
            "*.pfx",
            "*.p12",
            "*.key",
            "secrets.json",
        ]),
        new("rider", "JetBrains Rider", "Rider and ReSharper caches and per-user files.",
        [
            "# JetBrains Rider",
            ".idea/",
            "*.sln.iml",
            "_ReSharper*/",
            "*.DotSettings.user",
        ]),
        new("vscode", "Visual Studio Code", "Per-user VS Code files; settings, tasks and launch files a team shares stay.",
        [
            "# Visual Studio Code",
            ".vscode/*",
            "!.vscode/settings.json",
            "!.vscode/tasks.json",
            "!.vscode/launch.json",
            "!.vscode/extensions.json",
            "*.code-workspace",
        ]),
        new("node", "Node and front end", "Packages and build output of a front end (Angular, React, Vite) next to the API.",
        [
            "# Node and front end",
            "node_modules/",
            "npm-debug.log*",
            "yarn-error.log*",
            ".angular/",
            "dist/",
        ]),
        new("windows", "Windows", "Files Explorer leaves in folders.",
        [
            "# Windows",
            "Thumbs.db",
            "ehthumbs.db",
            "Desktop.ini",
            "$RECYCLE.BIN/",
        ]),
        new("macos", "macOS", "Files Finder leaves in folders.",
        [
            "# macOS",
            ".DS_Store",
            ".AppleDouble",
            "._*",
        ]),
        new("linux", "Linux", "Editor backups and leftovers of file managers.",
        [
            "# Linux",
            "*~",
            ".fuse_hidden*",
            ".directory",
            ".Trash-*",
        ]),
    ];

    /// <summary>The pattern of a line, the way git compares it: trailing spaces and comments left out.</summary>
    public static string? PatternOf(string line)
    {
        var t = line.TrimEnd('\r').TrimEnd();
        return t.Length == 0 || t.StartsWith('#') ? null : t.TrimStart();
    }

    /// <summary>The patterns a .gitignore already has.</summary>
    public static HashSet<string> Patterns(string text) =>
        text.Split('\n').Select(PatternOf).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>How many of the block's patterns the text already has.</summary>
    public static int PresentCount(string text, GitIgnoreBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var have = Patterns(text);
        return block.Patterns.Count(have.Contains);
    }

    /// <summary>The text with the block's missing lines added at the end (nothing when it has them all).</summary>
    public static string AddBlock(string text, GitIgnoreBlock block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var have = Patterns(text);
        var missing = block.Patterns.Where(p => !have.Contains(p)).ToList();
        if (missing.Count == 0)
        {
            return text;
        }

        var newLine = NewLineOf(text);
        var sb = new StringBuilder(text.TrimEnd('\r', '\n', ' ', '\t'));
        if (sb.Length > 0)
        {
            sb.Append(newLine).Append(newLine);
        }

        sb.Append(block.Lines[0].StartsWith('#') ? block.Lines[0] : "# " + block.Title).Append(newLine);
        foreach (var line in missing)
        {
            sb.Append(line).Append(newLine);
        }

        return sb.ToString();
    }

    /// <summary>
    /// A template that replaces a .gitignore, with the lines of the old file that the template lacks kept at the end
    /// (their comments too, when they sit right above them), so nothing the team added is lost.
    /// </summary>
    public static string MergeTemplate(string template, string? previous)
    {
        ArgumentNullException.ThrowIfNull(template);
        var newLine = previous is null ? NewLineOf(template) : NewLineOf(previous);
        var templateLines = template.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
        var result = string.Join(newLine, templateLines) + newLine;
        if (string.IsNullOrWhiteSpace(previous))
        {
            return result;
        }

        var have = Patterns(template);
        var kept = new List<string>();
        var comments = new List<string>();
        var keptBefore = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in previous.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith('#'))
            {
                if (line != KeptHeader)
                {
                    comments.Add(line);
                }

                continue;
            }

            if (line.Length == 0)
            {
                comments.Clear();
                continue;
            }

            var pattern = PatternOf(line)!;
            if (have.Contains(pattern) || !keptBefore.Add(pattern))
            {
                comments.Clear();
                continue;
            }

            kept.AddRange(comments);
            comments.Clear();
            kept.Add(line);
        }

        if (kept.Count == 0)
        {
            return result;
        }

        return result + newLine + KeptHeader + newLine + string.Join(newLine, kept) + newLine;
    }

    /// <summary>"\r\n" when most lines of the text end that way, "\n" otherwise.</summary>
    public static string NewLineOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var crlf = 0;
        var lf = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (i > 0 && text[i - 1] == '\r')
                {
                    crlf++;
                }
                else
                {
                    lf++;
                }
            }
        }

        return crlf > lf ? "\r\n" : "\n";
    }

    /// <summary>Reads a .gitignore (empty when it doesn't exist).</summary>
    public static string Read(string repository)
    {
        var path = Path.Combine(repository, FileName);
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    /// <summary>Writes the .gitignore as UTF-8 without a BOM (git reads a BOM as part of the first pattern).</summary>
    public static void Write(string repository, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var path = Path.Combine(repository, FileName);
        var newLine = NewLineOf(text);
        if (text.Length > 0 && !text.EndsWith('\n'))
        {
            text += newLine;
        }

        File.WriteAllText(path, text.TrimStart('\uFEFF'), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>The files git keeps although the .gitignore now ignores them (they stay until git rm --cached).</summary>
    public static async Task<IReadOnlyList<string>?> TrackedButIgnoredAsync(IGitRunner git, string repository, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(git);
        var result = await git.RunAsync(repository, ["ls-files", "-c", "-i", "--exclude-standard", "-z"], TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        if (result is null || !result.Success)
        {
            return null;
        }

        return [.. result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>Stops tracking files (they stay on disk): <c>git rm --cached</c>. The change is staged, not committed.</summary>
    public static async Task<GitResult?> UntrackAsync(IGitRunner git, string repository, IReadOnlyList<string> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(git);
        ArgumentNullException.ThrowIfNull(files);
        return await git.RunAsync(repository, ["rm", "-r", "--cached", "--quiet", "--", .. files], TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Runs the dotnet CLI; tests give a fake.</summary>
public interface IDotnetCli
{
    /// <summary>Null when dotnet isn't installed.</summary>
    Task<DotnetResult?> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>The dotnet on PATH, without its banner or telemetry.</summary>
public sealed class DotnetCli : IDotnetCli
{
    public async Task<DotnetResult?> RunAsync(string workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                cancellationToken.ThrowIfCancellationRequested();
                return new DotnetResult(-1, string.Empty, $"dotnet {string.Join(' ', arguments)} didn't finish in {timeout.TotalSeconds:0} s.");
            }

            return new DotnetResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (Win32Exception)
        {
            return null;
        }
    }
}

/// <summary>The SDK's own Visual Studio / .NET .gitignore, made with <c>dotnet new gitignore --force</c>.</summary>
public static class DotnetGitIgnoreTemplate
{
    /// <summary>True when a .NET SDK (not only a runtime) is installed.</summary>
    public static async Task<bool> IsAvailableAsync(IDotnetCli dotnet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dotnet);
        var result = await dotnet.RunAsync(Path.GetTempPath(), ["--list-sdks"], TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
        return result is { Success: true } && result.Output.Trim().Length > 0;
    }

    /// <summary>
    /// The template's text. It is made in an empty folder of its own (with --force, the way it would replace an
    /// existing file) so the repository's file is only changed when the user saves.
    /// </summary>
    public static Task<(string? Text, string? Error)> CreateAsync(IDotnetCli dotnet, CancellationToken cancellationToken = default) =>
        DotnetNewTemplate.CreateAsync(dotnet, "gitignore", GitIgnore.FileName, cancellationToken);
}

/// <summary>Runs <c>dotnet new &lt;template&gt;</c> for a one-file template and returns the file's text.</summary>
public static class DotnetNewTemplate
{
    /// <summary>
    /// The template's text. It is made in an empty folder of its own (with --force, the way it would replace an
    /// existing file) so the repository's file is only changed when the user saves.
    /// </summary>
    public static async Task<(string? Text, string? Error)> CreateAsync(IDotnetCli dotnet, string template, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dotnet);
        var folder = Directory.CreateTempSubdirectory("devtoolshub-" + template).FullName;
        try
        {
            var result = await dotnet.RunAsync(folder, ["new", template, "--force", "--output", folder], TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            if (result is null)
            {
                return (null, "dotnet wasn't found: install the .NET SDK.");
            }

            var path = Path.Combine(folder, fileName);
            if (!result.Success || !File.Exists(path))
            {
                return (null, $"dotnet new {template} failed: " + result.Message);
            }

            return (await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), null);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A temp folder left behind is harmless.
            }
        }
    }
}
