using DevToolsHub.Abstractions;
using System.Globalization;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <summary>One commit of the history.</summary>
public sealed record GitCommit(
    string Hash,
    string ShortHash,
    IReadOnlyList<string> Parents,
    string Author,
    DateTimeOffset When,
    IReadOnlyList<string> Refs,
    string Subject)
{
    public bool IsMerge => Parents.Count > 1;
}

/// <summary>What the search text of the history is looked for in.</summary>
public enum GitSearchKind
{
    Message,
    Author,
    File,
}

/// <summary>A page of commits, newest first.</summary>
public sealed record GitLog(IReadOnlyList<GitCommit> Commits, bool HasMore, string? Error)
{
    public static GitLog Failed(string error) => new([], false, error);
}

public enum GitFileChange
{
    Modified,
    Added,
    Deleted,
    Renamed,
    TypeChanged,
}

/// <summary>A file a commit changed. The line counts are null for binary files.</summary>
public sealed record GitChangedFile(string Path, string? OldPath, GitFileChange Change, int? Added, int? Removed)
{
    /// <summary>The permissions changed too (644 to 755).</summary>
    public bool ModeChanged { get; init; }
}

/// <summary>The whole message of a commit and the files it changed.</summary>
public sealed record GitCommitDetails(string Message, IReadOnlyList<GitChangedFile> Files, bool Truncated, string? Error)
{
    public static GitCommitDetails Failed(string error) => new(string.Empty, [], false, error);
}

/// <summary>What a commit did to one file: the changed lines, or a note when there are none to show.</summary>
public sealed record GitPatch(IReadOnlyList<DiffLine> Lines, string? Note);

/// <summary>
/// The commits of a repository and what each one changed. It only reads: log, rev-parse and diff-tree.
/// Diff programs set up in the git configuration aren't run.
/// </summary>
public sealed class GitHistory(IGitRunner git)
{
    public const int PageSize = 200;

    /// <summary>Every local and remote branch, for <see cref="LogAsync"/>.</summary>
    public const string AllBranches = "--all-branches";

    private const string NoGit = "git isn't installed, or isn't on PATH.";
    private const int MaxListBytes = 8 * 1024 * 1024;
    private const int MaxPatchBytes = 1024 * 1024;
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    /// <summary>A page of the commits of <paramref name="revision"/> that match the search.</summary>
    /// <param name="repository">The repository's folder.</param>
    /// <param name="revision">HEAD, the full name of a branch (refs/...), or <see cref="AllBranches"/>.</param>
    /// <param name="kind">Where to look for the text.</param>
    /// <param name="search">Empty for every commit. A commit's hash finds that commit.</param>
    /// <param name="skip">How many commits are already shown.</param>
    /// <param name="cancellationToken">Stops git.</param>
    public async Task<GitLog> LogAsync(string repository, string revision, GitSearchKind kind, string search, int skip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(search);
        if (revision is not ("HEAD" or AllBranches) && !revision.StartsWith("refs/", StringComparison.Ordinal))
        {
            throw new ArgumentException("Not the full name of a branch.", nameof(revision));
        }

        search = search.Trim();
        List<string> arguments =
        [
            "log", "--no-show-signature", "-z", "--format=" + GitHistoryParser.LogFormat,
            "--max-count=" + (PageSize + 1).ToString(CultureInfo.InvariantCulture),
            "--skip=" + skip.ToString(CultureInfo.InvariantCulture),
        ];
        string[] paths = [];
        if (kind == GitSearchKind.Message && LooksLikeHash(search)
            && await git.RunAsync(repository, ["rev-parse", "--verify", "--quiet", search + "^{commit}"], s_timeout, cancellationToken).ConfigureAwait(false) is { Success: true } found)
        {
            arguments.AddRange(["--no-walk", found.Output.Trim()]);
        }
        else
        {
            if (search.Length > 0)
            {
                switch (kind)
                {
                    case GitSearchKind.Message:
                        arguments.AddRange(["--regexp-ignore-case", "--fixed-strings", "--grep=" + search]);
                        break;
                    case GitSearchKind.Author:
                        arguments.AddRange(["--regexp-ignore-case", "--fixed-strings", "--author=" + search]);
                        break;
                    default:
                        paths = [$":(top,icase)*{search.Replace('\\', '/')}*"];
                        break;
                }
            }

            arguments.AddRange(revision == AllBranches ? ["--branches", "--remotes"] : [revision]);
        }

        var result = await git.RunAsync(repository, [.. arguments, "--", .. paths], s_timeout, cancellationToken).ConfigureAwait(false);
        if (result is null)
        {
            return GitLog.Failed(NoGit);
        }

        if (!result.Success)
        {
            // A new repository: HEAD points to a branch that has no commit.
            return revision == "HEAD" && result.FirstLine.Contains("bad revision", StringComparison.Ordinal)
                ? new GitLog([], false, null)
                : GitLog.Failed(result.FirstLine);
        }

        var commits = GitHistoryParser.ParseLog(result.Output);
        return commits.Count > PageSize ? new GitLog([.. commits.Take(PageSize)], true, null) : new GitLog(commits, false, null);
    }

    /// <summary>The message and the files of a commit; a merge is compared with the branch it was merged into.</summary>
    public async Task<GitCommitDetails> DetailsAsync(string repository, GitCommit commit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var message = await git.RunAsync(repository, ["log", "--no-show-signature", "--no-walk", "--format=%B", commit.Hash, "--"], s_timeout, cancellationToken).ConfigureAwait(false);
        if (message is not { Success: true })
        {
            return GitCommitDetails.Failed(message?.FirstLine ?? NoGit);
        }

        var files = await git.RunLimitedAsync(repository, ["diff-tree", "-r", "-z", "-M", "--no-commit-id", "--raw", "--numstat", .. Sides(commit)],
            s_timeout, MaxListBytes, cancellationToken).ConfigureAwait(false);
        return files is { Success: true }
            ? new GitCommitDetails(message.Output.Trim(), GitHistoryParser.ParseFiles(files.Output), files.Truncated, null)
            : GitCommitDetails.Failed(files?.FirstLine ?? NoGit);
    }

    /// <summary>The lines a commit changed in one of its files.</summary>
    public async Task<GitPatch> PatchAsync(string repository, GitCommit commit, GitChangedFile file, bool ignoreWhitespace = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(file);
        string[] options = ignoreWhitespace ? ["--ignore-all-space"] : [];
        string[] paths = file.OldPath is { } old ? [old, file.Path] : [file.Path];
        var result = await git.RunLimitedAsync(repository,
            ["--literal-pathspecs", "diff-tree", "-r", "-p", "-M", "--no-commit-id", "--no-ext-diff", "--no-textconv", "--no-color", .. options, .. Sides(commit), "--", .. paths],
            s_timeout, MaxPatchBytes, cancellationToken).ConfigureAwait(false);
        return result is { Success: true }
            ? await Task.Run(() => GitHistoryParser.ParsePatch(result.Output, file, result.Truncated, ignoreWhitespace), cancellationToken).ConfigureAwait(false)
            : new GitPatch([], result?.FirstLine ?? NoGit);
    }

    private static string[] Sides(GitCommit commit) =>
        commit.Parents.Count == 0 ? ["--root", commit.Hash] : [commit.Parents[0], commit.Hash];

    private static bool LooksLikeHash(string text) => text.Length is >= 7 and <= 64 && text.All(char.IsAsciiHexDigit);
}

/// <summary>Reads what <c>git log</c> and <c>git diff-tree</c> print.</summary>
public static class GitHistoryParser
{
    /// <summary>The fields <see cref="ParseLog"/> reads, separated by the unit separator; the subject is last.</summary>
    public const string LogFormat = "%H%x1f%h%x1f%P%x1f%an%x1f%ct%x1f%D%x1f%s";

    private const int MaxLines = 5000;
    private const int MaxLineLength = 2000;

    /// <summary>The commits of <c>git log -z</c>.</summary>
    public static IReadOnlyList<GitCommit> ParseLog(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var commits = new List<GitCommit>();
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\u001f', 7);
            if (fields.Length == 7 && long.TryParse(fields[4], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds))
            {
                commits.Add(new GitCommit(
                    fields[0],
                    fields[1],
                    fields[2].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                    fields[3],
                    DateTimeOffset.FromUnixTimeSeconds(seconds),
                    ParseRefs(fields[5]),
                    fields[6]));
            }
        }

        return commits;
    }

    // "HEAD -> main, tag: v1.0, origin/main, origin/HEAD"
    private static string[] ParseRefs(string text) =>
    [
        .. text.Split(", ", StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.StartsWith("HEAD -> ", StringComparison.Ordinal) ? r["HEAD -> ".Length..]
                : r.StartsWith("tag: ", StringComparison.Ordinal) ? r["tag: ".Length..] : r)
            .Where(r => r != "HEAD" && !r.EndsWith("/HEAD", StringComparison.Ordinal)),
    ];

    /// <summary>
    /// The files of <c>git diff-tree -z --raw --numstat</c>: first ":modes hashes status" and one or two paths for
    /// each file, then "added removed path" for each file (an empty path and then two of them for a rename).
    /// </summary>
    public static IReadOnlyList<GitChangedFile> ParseFiles(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var files = new List<GitChangedFile>();
        var byPath = new Dictionary<string, int>(StringComparer.Ordinal);
        var parts = output.Split('\0');
        var i = 0;
        while (i < parts.Length)
        {
            var part = parts[i++];
            if (part.StartsWith(':'))
            {
                var fields = part[1..].Split(' ');
                if (fields.Length < 5 || i >= parts.Length)
                {
                    break;
                }

                var status = fields[4].Length > 0 ? fields[4][0] : 'M';
                string? old = null;
                var path = parts[i++];
                if (status is 'R' or 'C')
                {
                    if (i >= parts.Length)
                    {
                        break;
                    }

                    (old, path) = (path, parts[i++]);
                }

                byPath[path] = files.Count;
                files.Add(new GitChangedFile(path, old, status switch
                {
                    'A' => GitFileChange.Added,
                    'D' => GitFileChange.Deleted,
                    'R' or 'C' => GitFileChange.Renamed,
                    'T' => GitFileChange.TypeChanged,
                    _ => GitFileChange.Modified,
                }, null, null)
                {
                    ModeChanged = status is 'M' or 'R' && fields[0] != fields[1],
                });
            }
            else if (part.Split('\t', 3) is [var added, var removed, var name])
            {
                if (name.Length == 0)
                {
                    if (i + 1 >= parts.Length)
                    {
                        break;
                    }

                    name = parts[i + 1];
                    i += 2;
                }

                if (byPath.TryGetValue(name, out var index))
                {
                    files[index] = files[index] with { Added = Number(added), Removed = Number(removed) };
                }
            }
        }

        return files;
    }

    /// <summary>The changed lines of one file, with a ⋯ line (and git's hint of where it is) where lines were left out.</summary>
    /// <param name="output">What <c>git diff-tree -p</c> printed.</param>
    /// <param name="file">The file it is about.</param>
    /// <param name="truncated">The output was cut because it is too long.</param>
    /// <param name="ignoreWhitespace">Changes of only spaces were left out.</param>
    public static GitPatch ParsePatch(string output, GitChangedFile file, bool truncated = false, bool ignoreWhitespace = false)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(file);
        var lines = new List<DiffLine>();
        int oldLeft = 0, newLeft = 0, oldNumber = 0, newNumber = 0, endingsRemoved = 0, endingsAdded = 0;
        var binary = false;
        var tooLong = truncated;
        if (truncated)
        {
            // The last line is probably only a part of one.
            output = output[..Math.Max(output.LastIndexOf('\n'), 0)];
        }

        foreach (var raw in output.Split('\n'))
        {
            if (lines.Count >= MaxLines)
            {
                tooLong = true;
                break;
            }

            if (oldLeft > 0 || newLeft > 0)
            {
                var text = raw.Length > 0 ? raw[1..] : string.Empty;
                var carriageReturn = text.EndsWith('\r');
                text = Shorten(carriageReturn ? text[..^1] : text);
                switch (raw.Length > 0 ? raw[0] : ' ')
                {
                    case '-':
                        lines.Add(new DiffLine(DiffKind.Removed, oldNumber++, null, text));
                        oldLeft--;
                        endingsRemoved += carriageReturn ? 1 : 0;
                        break;
                    case '+':
                        lines.Add(new DiffLine(DiffKind.Added, null, newNumber++, text));
                        newLeft--;
                        endingsAdded += carriageReturn ? 1 : 0;
                        break;
                    case '\\':
                        lines.Add(NoNewLine());
                        break;
                    default:
                        lines.Add(new DiffLine(DiffKind.Same, oldNumber++, newNumber++, text));
                        oldLeft--;
                        newLeft--;
                        break;
                }
            }
            else if (raw.StartsWith("@@ -", StringComparison.Ordinal) && Hunk(raw) is { } hunk)
            {
                (oldNumber, oldLeft, newNumber, newLeft) = (hunk.OldStart, hunk.OldCount, hunk.NewStart, hunk.NewCount);
                if (lines.Count > 0 || oldNumber > 1 || newNumber > 1)
                {
                    lines.Add(new DiffLine(DiffKind.Same, null, null, Shorten(("⋯ " + hunk.Heading).TrimEnd())));
                }
            }
            else if (raw.StartsWith('\\'))
            {
                lines.Add(NoNewLine());
            }
            else if (raw.StartsWith("Binary files ", StringComparison.Ordinal))
            {
                binary = true;
            }
        }

        if (lines.Count == 0)
        {
            return new GitPatch([], binary ? "A binary file: there are no lines to show."
                : tooLong ? "Too long to show."
                : ignoreWhitespace && file is not { Added: 0, Removed: 0 } ? "Only spaces changed."
                : file switch
                {
                    { ModeChanged: true } => "Only the file's permissions changed.",
                    { Change: GitFileChange.Renamed } => "Only the name changed.",
                    { Change: GitFileChange.Added or GitFileChange.Deleted } => "An empty file.",
                    _ => "No lines changed.",
                });
        }

        if (endingsRemoved != endingsAdded
            && lines.Where(l => l.Kind == DiffKind.Removed).Select(l => l.Text).SequenceEqual(lines.Where(l => l.Kind == DiffKind.Added).Select(l => l.Text)))
        {
            return new GitPatch(lines, "Only the line endings changed (CRLF or LF).");
        }

        TextDiff.MarkWords(lines);
        return new GitPatch(lines, tooLong ? $"Too long to show whole: these are the first {lines.Count:N0} lines." : null);
    }

    private static DiffLine NoNewLine() => new(DiffKind.Same, null, null, "(no new line at the end of the file)");

    private static string Shorten(string text) => text.Length > MaxLineLength ? text[..MaxLineLength] + "…" : text;

    private static int? Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    // "@@ -12,7 +12,9 @@ public void Save()": a count left out is 1.
    private static (int OldStart, int OldCount, int NewStart, int NewCount, string Heading)? Hunk(string line)
    {
        var end = line.IndexOf(" @@", 4, StringComparison.Ordinal);
        if (end < 0 || line[4..end].Split(" +") is not [var before, var after]
            || Range(before) is not { } o || Range(after) is not { } n)
        {
            return null;
        }

        return (o.Start, o.Count, n.Start, n.Count, line[(end + 3)..].Trim());
    }

    private static (int Start, int Count)? Range(string text)
    {
        var parts = text.Split(',');
        return Number(parts[0]) is { } start && (parts.Length < 2 ? 1 : Number(parts[1])) is { } count ? (start, count) : null;
    }
}
