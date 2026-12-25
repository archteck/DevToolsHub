using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DevToolsHub.Repos.Core;

public sealed record RemoteBranch(string Name, string Commit);

/// <summary>A repository on GitHub and its branches.</summary>
public sealed record RemoteRepository(string Name, string? DefaultBranch, bool CanWrite, IReadOnlyList<RemoteBranch> Branches);

/// <summary>A pull request the upgrade opened.</summary>
public sealed record OpenedPullRequest(int Number, string Url);

/// <summary>Finds which branches of which repositories are on an older .NET, without cloning them, and opens the pull requests.</summary>
public sealed class MassUpgradeClient(IGitHubCli gh)
{
    private const int FilesAtOnce = 40;
    private const int RequestsAtOnce = 6;
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    /// <summary>The repositories of $login with their branches. Archived ones and forks stay out.</summary>
    public const string RepositoriesQuery = """
        query($login: String!, $after: String) {
          viewer { login }
          repositoryOwner(login: $login) {
            repositories(first: 25, after: $after, ownerAffiliations: [OWNER], isArchived: false, isFork: false, orderBy: { field: NAME, direction: ASC }) {
              pageInfo { hasNextPage endCursor }
              nodes {
                nameWithOwner viewerPermission
                defaultBranchRef { name }
                refs(refPrefix: "refs/heads/", first: 100) { pageInfo { hasNextPage endCursor } nodes { name target { oid } } }
              }
            }
          }
        }
        """;

    /// <summary>The next branches of a repository with many: $owner, $name and $after.</summary>
    public const string RefsQuery = """
        query($owner: String!, $name: String!, $after: String) {
          repository(owner: $owner, name: $name) {
            refs(refPrefix: "refs/heads/", first: 100, after: $after) { pageInfo { hasNextPage endCursor } nodes { name target { oid } } }
          }
        }
        """;

    /// <summary>The texts of files by their id, as b0, b1... The ids are checked to be only hexadecimal.</summary>
    public static string FilesQuery(IReadOnlyList<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var query = new StringBuilder("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) {");
        for (var i = 0; i < ids.Count; i++)
        {
            query.Append(CultureInfo.InvariantCulture, $" b{i}: object(oid: \"{ids[i]}\") {{ ... on Blob {{ text isTruncated }} }}");
        }

        return query.Append(" } }").ToString();
    }

    private readonly GitHubGraph _graph = new(gh);

    /// <summary>The user and their organizations.</summary>
    public Task<(string Login, IReadOnlyList<string> Owners, GitHubProblem? Problem)> OwnersAsync(CancellationToken cancellationToken = default) => _graph.OwnersAsync(cancellationToken);

    public async Task<(IReadOnlyList<RemoteRepository> Repositories, string? Warning, GitHubProblem? Problem)> RepositoriesAsync(string owner, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var found = new List<RemoteRepository>();
        string? warning = null;
        string? after = null;
        do
        {
            var (data, answerWarning, problem) = await _graph.QueryAsync(RepositoriesQuery, ["-f", "login=" + owner, .. After(after)], cancellationToken).ConfigureAwait(false);
            warning ??= answerWarning;
            if (data is not { } answer || PullRequestReader.Object(answer, "repositoryOwner") is not { } holder || PullRequestReader.Object(holder, "repositories") is not { } repositories)
            {
                return (found, warning, problem ?? new(GitHubProblemKind.Refused, 0, answerWarning ?? $"GitHub gave nothing of {owner}."));
            }

            foreach (var node in PullRequestReader.Nodes(repositories))
            {
                if (PullRequestReader.Text(node, "nameWithOwner") is not { } name || !PullRequestReader.IsRepositoryName(name) || PullRequestReader.Object(node, "refs") is not { } refs)
                {
                    continue;
                }

                var branches = Branches(refs);
                for (var next = Next(refs); next is not null;)
                {
                    var (more, moreWarning, _) = await _graph.QueryAsync(RefsQuery, ["-f", "owner=" + name.Split('/')[0], "-f", "name=" + name.Split('/')[1], .. After(next)], cancellationToken).ConfigureAwait(false);
                    if (more is not { } page || PullRequestReader.Object(page, "repository") is not { } repository || PullRequestReader.Object(repository, "refs") is not { } rest)
                    {
                        warning ??= moreWarning ?? $"not every branch of {name} came";
                        break;
                    }

                    branches.AddRange(Branches(rest));
                    next = Next(rest);
                }

                found.Add(new(name, PullRequestReader.Object(node, "defaultBranchRef") is { } main ? PullRequestReader.Text(main, "name") : null,
                    PullRequestReader.Text(node, "viewerPermission") is "ADMIN" or "MAINTAIN" or "WRITE", branches));
            }

            progress?.Report(found.Count);
            after = Next(repositories);
        }
        while (after is not null);

        return (found, warning, null);
    }

    private static IEnumerable<string> After(string? cursor) => cursor is null ? [] : ["-f", "after=" + cursor];

    private static List<RemoteBranch> Branches(JsonElement refs) =>
        [.. PullRequestReader.Nodes(refs).Select(n => (Name: PullRequestReader.Text(n, "name"), Commit: PullRequestReader.Object(n, "target") is { } t ? PullRequestReader.Text(t, "oid") : null))
            .Where(b => b.Name is not null && IsId(b.Commit)).Select(b => new RemoteBranch(b.Name!, b.Commit!))];

    private static string? Next(JsonElement connection) =>
        PullRequestReader.Object(connection, "pageInfo") is { } page && PullRequestReader.Flag(page, "hasNextPage") ? PullRequestReader.Text(page, "endCursor") : null;

    private static bool IsId(string? id) => id is { Length: >= 40 } && id.All(char.IsAsciiHexDigit);

    /// <summary>
    /// The .NET of each commit, by repository. Environment branches share most of their files, so each text is asked once.
    /// A commit GitHub gave nothing about comes back as unread, never as up to date.
    /// </summary>
    public async Task<(IReadOnlyDictionary<string, RemoteFrameworks> ByCommit, GitHubProblem? Problem)> FrameworksAsync(
        IReadOnlyList<(string Repository, IReadOnlyList<string> Commits)> wanted, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var found = new Dictionary<string, RemoteFrameworks>(StringComparer.Ordinal);
        GitHubProblem? stopped = null;
        var done = 0;
        using var slots = new SemaphoreSlim(RequestsAtOnce);
        await Task.WhenAll(wanted.Select(async w =>
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref stopped) is not null)
                {
                    return;
                }

                var (read, problem) = await OneAsync(w.Repository, [.. w.Commits.Distinct(StringComparer.Ordinal).Where(IsId)], cancellationToken).ConfigureAwait(false);
                if (problem is { StopsEverything: true })
                {
                    Volatile.Write(ref stopped, problem);
                }

                lock (found)
                {
                    foreach (var (commit, frameworks) in read)
                    {
                        found[commit] = frameworks;
                    }

                    progress?.Report(++done);
                }
            }
            finally
            {
                slots.Release();
            }
        })).ConfigureAwait(false);
        return (found, stopped);
    }

    private async Task<(Dictionary<string, RemoteFrameworks> Read, GitHubProblem? Problem)> OneAsync(string repository, List<string> commits, CancellationToken cancellationToken)
    {
        var read = commits.ToDictionary(c => c, _ => RemoteFrameworks.Unread, StringComparer.Ordinal);
        var trees = new Dictionary<string, (List<(string Path, string Id)> Files, bool IsPartial)>(StringComparer.Ordinal);
        foreach (var commit in commits)
        {
            var result = await gh.RunAsync(["api", $"repos/{repository}/git/trees/{commit}?recursive=1"], s_timeout, cancellationToken).ConfigureAwait(false);
            if (result is not { Success: true } || GitHubGraph.Parse(result.Output) is not { ValueKind: JsonValueKind.Object } tree || !tree.TryGetProperty("tree", out var entries))
            {
                var problem = GitHubProblem.Of(result);
                if (problem.StopsEverything)
                {
                    return (read, problem);
                }

                continue;
            }

            var files = entries.EnumerateArray().Where(e => PullRequestReader.Text(e, "type") == "blob")
                .Select(e => (Path: PullRequestReader.Text(e, "path") ?? string.Empty, Id: PullRequestReader.Text(e, "sha") ?? string.Empty))
                .Where(f => IsId(f.Id) && RemoteFrameworks.IsWanted(f.Path)).ToList();
            trees[commit] = (files, PullRequestReader.Flag(tree, "truncated"));
        }

        var texts = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var chunk in trees.Values.SelectMany(t => t.Files).Select(f => f.Id).Distinct(StringComparer.Ordinal).Chunk(FilesAtOnce))
        {
            var (data, _, problem) = await _graph.QueryAsync(FilesQuery(chunk), ["-f", "owner=" + repository.Split('/')[0], "-f", "name=" + repository.Split('/')[1]], cancellationToken).ConfigureAwait(false);
            if (data is not { } answer || PullRequestReader.Object(answer, "repository") is not { } holder)
            {
                if (problem is { StopsEverything: true })
                {
                    return (read, problem);
                }

                continue;
            }

            for (var i = 0; i < chunk.Length; i++)
            {
                texts[chunk[i]] = PullRequestReader.Object(holder, $"b{i}") is { } file && !PullRequestReader.Flag(file, "isTruncated") ? PullRequestReader.Text(file, "text") : null;
            }
        }

        foreach (var (commit, (files, isPartial)) in trees)
        {
            read[commit] = RemoteFrameworks.Read(files.ToDictionary(f => f.Path, f => texts.GetValueOrDefault(f.Id), StringComparer.Ordinal), isPartial);
        }

        return (read, null);
    }

    /// <summary>The open pull request from a branch into another, or null when there is none.</summary>
    public async Task<(OpenedPullRequest? PullRequest, GitHubProblem? Problem)> FindPullRequestAsync(string repository, string head, string into, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var address = $"repos/{repository}/pulls?state=open&head={Uri.EscapeDataString(repository.Split('/')[0] + ":" + head)}&base={Uri.EscapeDataString(into)}";
        var result = await gh.RunAsync(["api", address], s_timeout, cancellationToken).ConfigureAwait(false);
        return result is { Success: true } && GitHubGraph.Parse(result.Output) is { ValueKind: JsonValueKind.Array } list
            ? (list.EnumerateArray().Select(Opened).FirstOrDefault(p => p is not null), null) : (null, GitHubProblem.Of(result));
    }

    /// <summary>Opens a pull request. Never cancelled: once sent, only GitHub's answer says whether it was done.</summary>
    public async Task<(OpenedPullRequest? PullRequest, GitHubProblem? Problem)> OpenPullRequestAsync(string repository, string head, string into, string title, string body)
    {
        var result = await gh.RunAsync(["api", "-X", "POST", $"repos/{repository}/pulls", "-f", "title=" + title, "-f", "head=" + head, "-f", "base=" + into, "-f", "body=" + body], s_timeout).ConfigureAwait(false);
        return result is { Success: true } && GitHubGraph.Parse(result.Output) is { ValueKind: JsonValueKind.Object } answer && Opened(answer) is { } opened ? (opened, null)
            : (null, result is { Success: true } ? new(GitHubProblemKind.NoAnswer, 0, "GitHub's answer couldn't be read.") : GitHubProblem.Of(result));
    }

    private static OpenedPullRequest? Opened(JsonElement node) =>
        node.TryGetProperty("number", out var number) && number.TryGetInt32(out var n) && PullRequestReader.Text(node, "html_url") is { } url ? new(n, url) : null;
}
