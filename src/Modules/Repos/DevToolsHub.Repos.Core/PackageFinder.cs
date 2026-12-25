using System.Collections.Concurrent;
using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.Repos.Core;

/// <summary>A branch on GitHub and its packages.</summary>
public sealed record BranchPackages(string Name, RemotePackages Packages);

public sealed record RepositoryPackages(string Name, IReadOnlyList<BranchPackages> Branches);

/// <summary>The packages of every repository; <paramref name="Problem"/> says why it isn't everything.</summary>
public sealed record PackagesPage(string Login, IReadOnlyList<string> Owners, IReadOnlyList<RepositoryPackages> Repositories, string? Warning, GitHubProblem? Problem);

public enum PackageState
{
    /// <summary>Older than the version that solves it.</summary>
    Before,

    /// <summary>The version that another package probably brings is older.</summary>
    ProbablyBefore,

    /// <summary>GitHub didn't give the branch, or some file of it.</summary>
    Unread,

    /// <summary>The files don't say which version it is, or whether another package brings it.</summary>
    Unknown,

    /// <summary>It is there, and nobody asked about a version.</summary>
    Uses,

    /// <summary>Another package probably brings it.</summary>
    ProbablyUses,

    Solved,

    ProbablySolved,
}

/// <summary>
/// The versions that solve a problem. There can be one for each line that is still looked after: with 8.0.5 and 9.0.3, 9.0.1
/// isn't solved.
/// </summary>
public sealed class SolvedVersions
{
    private readonly IReadOnlyList<NuGetVersion> _versions;

    private SolvedVersions(IReadOnlyList<NuGetVersion> versions) => _versions = versions;

    /// <summary>"8.0.5, 9.0.3"; null when some of it isn't a version, or there is none.</summary>
    public static SolvedVersions? Parse(string? text)
    {
        var parts = (text ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        var versions = parts.Select(p => NuGetVersion.TryParse(p.TrimStart('v', 'V'), out var version) ? version : null).OfType<NuGetVersion>().ToList();
        return versions.Count > 0 && versions.Count == parts.Length ? new(versions) : null;
    }

    public override string ToString() => string.Join(", ", _versions);

    public PackageState StateOf(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (NuGetVersion.TryParse(version, out var exact))
        {
            return IsSolved(exact) ? PackageState.Solved : PackageState.Before;
        }

        // 3.2.* and [3.2.0, ) take that or newer: it is enough to know that the oldest they take is solved.
        return Oldest(version) is { } oldest && IsSolved(oldest) && _versions.Count == 1 ? PackageState.Solved : PackageState.Unknown;
    }

    private bool IsSolved(NuGetVersion version)
    {
        var line = _versions.Where(v => v.Major == version.Major && v.Minor == version.Minor).ToList();
        line = line.Count > 0 ? line : [.. _versions.Where(v => v.Major == version.Major)];
        return version >= (line.Count > 0 ? line : _versions).Max();
    }

    private static NuGetVersion? Oldest(string version)
    {
        var text = version.StartsWith('[') ? version[1..].Split(',')[0] : version.EndsWith(".*", StringComparison.Ordinal) ? version[..^2] : null;
        return NuGetVersion.TryParse(text, out var oldest) ? oldest : null;
    }
}

/// <summary>
/// Reads the packages of every repository of the user and of their organizations, without cloning. It changes nothing. Commits
/// already read are kept in memory, so asking again only reads the branches that moved.
/// </summary>
public sealed class PackageFinder(IGitHubCli gh)
{
    // "dev/ana" and "test-cart" are somebody's work, and "prod/pt" and "qa-2" are environments.
    private static readonly HashSet<string> s_ambiguous = new(StringComparer.OrdinalIgnoreCase) { "dev", "develop", "development", "test", "tst", "main", "master" };

    private readonly MassUpgradeClient _client = new(gh);
    private readonly RemoteFiles _files = new(gh);
    private Dictionary<string, RemotePackages> _byCommit = new(StringComparer.Ordinal);

    /// <summary>The main branch and the ones of environments: the others come and go.</summary>
    public static bool IsWanted(string branch, string? main)
    {
        ArgumentNullException.ThrowIfNull(branch);
        var first = branch.Split('/', '-', '_', '.')[0];
        return branch == main || IsEnvironment(branch) || (IsEnvironment(first) && !s_ambiguous.Contains(first));

        static bool IsEnvironment(string name) =>
            PullRequestRules.Environments.Contains(name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9'), StringComparer.OrdinalIgnoreCase);
    }

    /// <param name="progress">How many repositories were listed, how many of them were read, or -1 while they are listed.</param>
    public async Task<PackagesPage> ReadAsync(IProgress<(int Listed, int Read)>? progress = null, CancellationToken cancellationToken = default)
    {
        var (login, owners, problem) = await _client.OwnersAsync(cancellationToken).ConfigureAwait(false);
        if (problem is not null)
        {
            return new(login, owners, [], null, problem);
        }

        var repositories = new List<RemoteRepository>();
        string? warning = null;
        foreach (var owner in owners)
        {
            var before = repositories.Count;
            var (found, ownerWarning, ownerProblem) = await _client.RepositoriesAsync(owner, new Step<int>(n => progress?.Report((before + n, -1))), cancellationToken).ConfigureAwait(false);
            repositories.AddRange(found);

            // An organization that asks for its own sign-in answers nothing: the others still show.
            warning ??= ownerWarning ?? (ownerProblem is null ? null : $"{owner}: {ownerProblem.Message}");
            if (ownerProblem is { StopsEverything: true })
            {
                problem = ownerProblem;
                break;
            }
        }

        var wanted = repositories.ConvertAll(r => (Repository: r, Branches: r.Branches.Where(b => IsWanted(b.Name, r.DefaultBranch)).ToList()));
        var missing = wanted.Select(w => (w.Repository.Name, Commits: (IReadOnlyList<string>)[.. w.Branches.Select(b => b.Commit).Where(c => !_byCommit.ContainsKey(c)).Distinct(StringComparer.Ordinal)]))
            .Where(w => w.Commits.Count > 0).ToList();
        if (problem is null && missing.Count > 0)
        {
            var already = repositories.Count - missing.Count;
            var cache = new ConcurrentDictionary<(string, bool), object?>();
            var (read, readProblem) = await _files.ReadAsync(missing, RemotePackages.IsWanted, RemotePackages.Unread, (files, isPartial) => RemotePackages.Read(files, isPartial, cache),
                new Step<int>(n => progress?.Report((repositories.Count, already + n))), cancellationToken).ConfigureAwait(false);
            problem = readProblem;
            foreach (var (commit, packages) in read)
            {
                _byCommit[commit] = packages;
            }
        }

        var result = wanted.ConvertAll(w => new RepositoryPackages(w.Repository.Name,
            [.. w.Branches.OrderByDescending(b => b.Name == w.Repository.DefaultBranch).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).Select(b => new BranchPackages(b.Name, _byCommit.GetValueOrDefault(b.Commit) ?? RemotePackages.Unread))]));

        // Only what is still in a branch stays in memory, and what wasn't read is asked again the next time.
        var used = wanted.SelectMany(w => w.Branches).Select(b => b.Commit).ToHashSet(StringComparer.Ordinal);
        _byCommit = _byCommit.Where(c => used.Contains(c.Key) && !c.Value.IsPartial).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        return new(login, owners, result, warning, problem);
    }

    /// <summary>Tells at once, in the order it happened.</summary>
    private sealed class Step<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
