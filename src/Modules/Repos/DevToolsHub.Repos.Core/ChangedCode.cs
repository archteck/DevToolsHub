using System.Globalization;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>A code file with changes, and the numbers its new or changed lines have now.</summary>
public sealed record ChangedFile(string Path, string Name, IReadOnlySet<int> Lines);

/// <summary>The code that a branch changes, uncommitted changes and new files included.</summary>
/// <param name="Root">The folder of the repository.</param>
/// <param name="Base">What it is compared with, such as "origin/main"; empty when there is no main branch and only what isn't committed counts.</param>
public sealed record ChangedCode(string Root, string Base, IReadOnlyList<ChangedFile> Files, string? Error)
{
    public static ChangedCode Failed(string error) => new(string.Empty, string.Empty, [], error);
}

/// <summary>Finds the lines that a branch changes. It only reads: rev-parse, merge-base, diff and ls-files.</summary>
public sealed partial class ChangedCodeReader(IGitRunner git)
{
    private const int LargestNewFile = 2 * 1024 * 1024;
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly string[] s_code = ["*.cs", "*.razor", "*.cshtml", "*.vb", "*.fs"];

    /// <summary>Compares the working folder with the commit where the branch left the main one.</summary>
    public async Task<ChangedCode> ReadAsync(string folder, CancellationToken cancellationToken = default)
    {
        var top = await git.RunAsync(folder, ["rev-parse", "--show-toplevel"], s_timeout, cancellationToken).ConfigureAwait(false);
        if (top is not { Success: true })
        {
            return ChangedCode.Failed(top is null ? "git isn't installed, or isn't on PATH." : "The solution isn't in a git repository.");
        }

        var root = Path.GetFullPath(top.Output.Trim());
        var branches = await new GitRepositories(git).BranchesAsync(root, cancellationToken).ConfigureAwait(false);
        var from = "HEAD";
        if (branches.Branches.FirstOrDefault(b => b.Name == branches.DefaultBranch) is { } main)
        {
            var common = await git.RunAsync(root, ["merge-base", "HEAD", main.FullRef], s_timeout, cancellationToken).ConfigureAwait(false);
            if (common is { Success: true })
            {
                from = common.Output.Trim();
            }
        }

        var diff = await git.RunAsync(root,
            ["-c", "core.quotePath=false", "diff", "--no-ext-diff", "--no-textconv", "--no-color", "-M", "-U0", "--diff-filter=d", "--src-prefix=a/", "--dst-prefix=b/", from, "--", .. s_code],
            s_timeout, cancellationToken).ConfigureAwait(false);
        if (diff is not { Success: true })
        {
            return ChangedCode.Failed(diff?.FirstLine ?? "git couldn't compare the code.");
        }

        var files = ParseDiff(diff.Output).ToDictionary(f => f.Name, f => f.Lines, StringComparer.Ordinal);
        var added = await git.RunAsync(root, ["ls-files", "--others", "--exclude-standard", "-z", "--", .. s_code], s_timeout, cancellationToken).ConfigureAwait(false);
        foreach (var name in added is { Success: true } ? added.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : [])
        {
            var info = new FileInfo(Path.Combine(root, name));
            if (info is { Exists: true, Length: <= LargestNewFile })
            {
                var count = (await File.ReadAllLinesAsync(info.FullName, cancellationToken).ConfigureAwait(false)).Length;
                files[name] = Enumerable.Range(1, count).ToHashSet();
            }
        }

        return new ChangedCode(root, from == "HEAD" ? string.Empty : branches.DefaultBranch!,
            [.. files.Where(f => f.Value.Count > 0).OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(f => new ChangedFile(Path.GetFullPath(Path.Combine(root, f.Key)), f.Key, f.Value))], null);
    }

    /// <summary>The files of a <c>git diff -U0</c>, with the numbers of the lines they have now and didn't before.</summary>
    public static IReadOnlyList<(string Name, IReadOnlySet<int> Lines)> ParseDiff(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var files = new List<(string Name, IReadOnlySet<int> Lines)>();
        HashSet<int>? lines = null;
        var removed = 0;
        var added = 0;
        foreach (var line in output.Split('\n'))
        {
            // Inside a hunk a line of the code can look like a header.
            if (removed > 0 && line.StartsWith('-'))
            {
                removed--;
            }
            else if (added > 0 && line.StartsWith('+'))
            {
                added--;
            }
            else if (line.StartsWith("+++ b/", StringComparison.Ordinal))
            {
                lines = [];
                files.Add((line[6..].TrimEnd('\r', '\t'), lines));
            }
            else if (lines is not null && Hunk().Match(line) is { Success: true } hunk)
            {
                removed = Count(hunk.Groups["removed"]);
                added = Count(hunk.Groups["added"]);
                lines.UnionWith(Enumerable.Range(Number(hunk.Groups["start"]), added));
            }
        }

        return files;

        static int Count(Group group) => group.Success ? Number(group) : 1;

        static int Number(Group group) => int.Parse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^@@ -\d+(?:,(?<removed>\d+))? \+(?<start>\d+)(?:,(?<added>\d+))? @@")]
    private static partial Regex Hunk();
}
