using System.Globalization;

namespace DevToolsHub.Repos.Core;

/// <summary>A local branch, or one that is only on a remote.</summary>
public sealed record GitBranch(
    string Name,
    string FullRef,
    string? Remote,
    bool IsCurrent,
    string? Upstream,
    bool UpstreamGone,
    int Ahead,
    int Behind,
    DateTimeOffset? LastCommit,
    string Author,
    string Hash,
    string Subject,
    string? OtherWorktree)
{
    public bool IsRemote => Remote is not null;

    /// <summary>The name without the remote: what a local branch made from it is called.</summary>
    public string LocalName => Remote is null ? Name : Name[(Remote.Length + 1)..];

    /// <summary>The repository's main branch (main, master, or what origin/HEAD says), local or remote.</summary>
    public bool IsDefault { get; init; }

    /// <summary>Everything in it is already in the default branch.</summary>
    public bool IsMerged { get; init; }
}

/// <summary>The branches of a repository, and the branch the others are compared with.</summary>
public sealed record BranchList(IReadOnlyList<GitBranch> Branches, string? DefaultBranch, string? Error)
{
    public static BranchList Failed(string error) => new([], null, error);

    public IEnumerable<GitBranch> Local => Branches.Where(b => !b.IsRemote);

    /// <summary>
    /// What to show: the local branches, then the remote ones without a local branch of the same name that follows
    /// them. The current branch comes first, then the default one, then the most recent.
    /// </summary>
    public IReadOnlyList<GitBranch> WithoutDuplicates()
    {
        var followed = Local.Select(b => (b.Upstream, b.Name)).ToHashSet();
        return [.. Branches.Where(b => !b.IsRemote || !followed.Contains((b.Name, b.LocalName)))
            .OrderBy(b => b.IsRemote)
            .ThenByDescending(b => b.IsCurrent)
            .ThenByDescending(b => b.IsDefault)
            .ThenByDescending(b => b.LastCommit)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)];
    }
}

/// <summary>Reads what <c>git for-each-ref</c> prints.</summary>
public static class GitBranchParser
{
    private const string Heads = "refs/heads/";
    private const string Remotes = "refs/remotes/";

    /// <summary>The fields <see cref="Parse"/> reads, separated by the unit separator; the subject is last.</summary>
    public const string Format =
        "%(refname)%1f%(HEAD)%1f%(upstream)%1f%(upstream:track,nobracket)%1f%(committerdate:unix)%1f%(authorname)%1f%(objectname:short)%1f%(symref)%1f%(worktreepath)%1f%(contents:subject)";

    /// <summary>The branches, in git's order. Remote pointers such as origin/HEAD are left out.</summary>
    /// <param name="output">What git printed for <see cref="Format"/>.</param>
    /// <param name="remotes">The names of the remotes: one can have a slash in it.</param>
    public static IReadOnlyList<GitBranch> Parse(string output, IReadOnlyCollection<string> remotes)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(remotes);
        var branches = new List<GitBranch>();
        foreach (var line in output.Split('\n'))
        {
            var fields = line.TrimEnd('\r').Split('\u001f', 10);
            if (fields.Length < 10 || fields[7].Length > 0)
            {
                continue;
            }

            var reference = fields[0];
            string? remote = null;
            if (reference.StartsWith(Remotes, StringComparison.Ordinal))
            {
                remote = RemoteOf(reference[Remotes.Length..], remotes);
                if (remote is null)
                {
                    continue;
                }
            }
            else if (!reference.StartsWith(Heads, StringComparison.Ordinal))
            {
                continue;
            }

            var isCurrent = fields[1] == "*";
            var (ahead, behind, gone) = Track(fields[3]);
            branches.Add(new GitBranch(
                ShortName(reference),
                reference,
                remote,
                isCurrent,
                fields[2].Length > 0 ? ShortName(fields[2]) : null,
                gone,
                ahead,
                behind,
                long.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null,
                fields[5],
                fields[6],
                fields[9],
                !isCurrent && fields[8].Length > 0 ? fields[8] : null));
        }

        return branches;
    }

    /// <summary>refs/heads/main → main, refs/remotes/origin/main → origin/main.</summary>
    public static string ShortName(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return reference.StartsWith(Heads, StringComparison.Ordinal) ? reference[Heads.Length..]
            : reference.StartsWith(Remotes, StringComparison.Ordinal) ? reference[Remotes.Length..]
            : reference;
    }

    /// <summary>The default branch: where origin/HEAD points, or else main or master, on origin before here.</summary>
    public static string? DefaultRef(string originHead, IEnumerable<GitBranch> branches)
    {
        ArgumentNullException.ThrowIfNull(originHead);
        var known = branches.Select(b => b.FullRef).ToHashSet(StringComparer.Ordinal);
        return new[] { originHead.Trim(), Remotes + "origin/main", Remotes + "origin/master", Heads + "main", Heads + "master" }
            .FirstOrDefault(known.Contains);
    }

    private static string? RemoteOf(string name, IReadOnlyCollection<string> remotes) =>
        remotes.Where(r => name.Length > r.Length + 1 && name[r.Length] == '/' && name.StartsWith(r, StringComparison.Ordinal))
            .MaxBy(r => r.Length);

    // "ahead 1, behind 2", "gone", or nothing.
    private static (int Ahead, int Behind, bool Gone) Track(string text)
    {
        int ahead = 0, behind = 0;
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "gone")
            {
                return (0, 0, true);
            }

            if (part.Split(' ') is [var what, var count] && int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                (ahead, behind) = what == "ahead" ? (n, behind) : (ahead, n);
            }
        }

        return (ahead, behind, false);
    }
}

public sealed record BranchOutcome(bool Done, string Message);
