using System.Globalization;
using System.Text.Json;

namespace DevToolsHub.Repos.Core;

/// <summary>Which pull requests to list.</summary>
public enum PullRequestList
{
    /// <summary>Dependabot's, in every repository of yours, of your organizations and of the owners in the workspace.</summary>
    Dependabot,

    /// <summary>The ones Dependabot didn't open, in every repository of yours and of your organizations and in the ones of the workspace, whoever has to review them.</summary>
    Everyone,
    WaitingForMe,
    ReviewedByMe,
    Mine,

    /// <summary>Every open one in the repositories of the workspace.</summary>
    Workspace,
}

/// <summary>The pull requests found; <see cref="Total"/> is how many GitHub has when they aren't all here.</summary>
public sealed record PullRequestPage(string Login, IReadOnlyList<PullRequest> Items, int Total, string? Warning, GitHubProblem? Problem);

/// <summary>A file of a pull request and its lines.</summary>
public sealed record PullRequestFile(GitChangedFile File, GitPatch Patch);

/// <summary>The files of a pull request, all of them at the same commit.</summary>
public sealed record PullRequestFiles(IReadOnlyList<PullRequestFile> Files, string? Error);

/// <summary>Reads pull requests with gh and does what the user confirmed. It keeps nothing.</summary>
public sealed class PullRequestClient(IGitHubCli gh)
{
    private readonly GitHubGraph _graph = new(gh);

    /// <summary>GitHub never gives more than this for a search.</summary>
    private const int MaxFound = 1000;
    private const int NamesInSearch = 8;
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    public async Task<PullRequestPage> ListAsync(PullRequestList list, IReadOnlyList<string> workspace, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        const string Open = "is:pr is:open archived:false";
        List<string> searches;
        switch (list)
        {
            case PullRequestList.Dependabot or PullRequestList.Everyone:
                var (_, own, problem) = await _graph.OwnersAsync(cancellationToken).ConfigureAwait(false);
                if (problem is not null)
                {
                    return new(string.Empty, [], 0, null, problem);
                }

                if (list == PullRequestList.Everyone)
                {
                    // Only the repository itself for an owner that isn't yours: a clone of somebody's library isn't a reason to list all that they have open.
                    var places = own.Where(PullRequestReader.IsLogin).Select(o => "user:" + o)
                        .Concat(workspace.Where(r => !own.Contains(r.Split('/')[0], StringComparer.OrdinalIgnoreCase)).Select(r => "repo:" + r));
                    searches = [.. places.Chunk(NamesInSearch).Select(p => $"{Open} -author:app/dependabot {string.Join(' ', p)}")];
                    break;
                }

                var owners = own.Concat(workspace.Select(r => r.Split('/')[0])).Where(PullRequestReader.IsLogin).Distinct(StringComparer.OrdinalIgnoreCase);
                searches = [.. owners.Chunk(NamesInSearch).Select(o => $"{Open} author:app/dependabot {string.Join(' ', o.Select(n => "user:" + n))}")];
                break;
            case PullRequestList.Workspace:
                searches = [.. workspace.Chunk(NamesInSearch).Select(r => $"{Open} {string.Join(' ', r.Select(n => "repo:" + n))}")];
                break;
            default:
                searches = [Open + list switch
                {
                    PullRequestList.WaitingForMe => " review-requested:@me",
                    PullRequestList.ReviewedByMe => " reviewed-by:@me -author:@me",
                    _ => " author:@me",
                }];
                break;
        }

        var found = new Dictionary<string, PullRequest>(StringComparer.OrdinalIgnoreCase);
        var login = string.Empty;
        var total = 0;
        string? warning = null;
        foreach (var search in searches)
        {
            string? after = null;
            var read = 0;
            do
            {
                var (data, answerWarning, problem) = await _graph.QueryAsync(PullRequestReader.SearchQuery + PullRequestReader.Fields,
                    ["-f", "search=" + search + " sort:created-desc", .. after is null ? Array.Empty<string>() : ["-f", "after=" + after]], cancellationToken).ConfigureAwait(false);
                warning ??= answerWarning;
                if (data is not { } answer || PullRequestReader.Object(answer, "search") is not { } results)
                {
                    return new(login, [.. found.Values], total, warning, problem ?? new(GitHubProblemKind.Refused, 0, warning ?? "GitHub gave no answer to the search."));
                }

                login = GitHubGraph.LoginOf(answer);
                if (after is null)
                {
                    total += results.GetProperty("issueCount").GetInt32();
                }

                var nodes = PullRequestReader.Nodes(results).ToList();
                read += nodes.Count;
                foreach (var pr in nodes.Select(n => PullRequestReader.Read(n, login)).OfType<PullRequest>())
                {
                    found[pr.Key] = pr;
                }

                progress?.Report(found.Count);
                var page = results.GetProperty("pageInfo");
                after = page.GetProperty("hasNextPage").GetBoolean() && read < MaxFound ? PullRequestReader.Text(page, "endCursor") : null;
            }
            while (after is not null);
        }

        return new(login, [.. found.Values], total, warning, null);
    }

    /// <summary>The pull request as it is now.</summary>
    public async Task<(PullRequest? PullRequest, GitHubProblem? Problem)> ReadAsync(PullRequest pr, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pr);
        var (owner, name) = Split(pr.Repository);
        var (data, warning, problem) = await _graph.QueryAsync(PullRequestReader.OneQuery + PullRequestReader.Fields,
            ["-f", "owner=" + owner, "-f", "name=" + name, "-F", "number=" + Number(pr)], cancellationToken).ConfigureAwait(false);
        var now = data is { } answer && PullRequestReader.Object(answer, "repository") is { } repository && PullRequestReader.Object(repository, "pullRequest") is { } node
            ? PullRequestReader.Read(node, GitHubGraph.LoginOf(answer)) : null;
        return (now, now is null ? problem ?? new(GitHubProblemKind.Refused, 0, warning ?? "GitHub didn't find it.") : null);
    }

    /// <summary>Every file the pull request changes, with its lines.</summary>
    public async Task<PullRequestFiles> FilesAsync(PullRequest pr, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pr);
        const int PageSize = 100;
        const int MaxPages = 30;
        var files = new List<PullRequestFile>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var result = await gh.RunAsync(["api", string.Create(CultureInfo.InvariantCulture, $"{Address(pr)}/files?per_page={PageSize}&page={page}")], s_timeout, cancellationToken).ConfigureAwait(false);
            if (result is not { Success: true } || GitHubGraph.Parse(result.Output) is not { ValueKind: JsonValueKind.Array } list)
            {
                return new([], GitHubProblem.Of(result).Message);
            }

            files.AddRange(list.EnumerateArray().Select(ReadFile));
            if (list.GetArrayLength() < PageSize)
            {
                break;
            }
        }

        // The list of files doesn't say its commit: if the pull request still is at the one on screen, the files are of that one.
        var (now, problem) = await ReadAsync(pr, cancellationToken).ConfigureAwait(false);
        return now is null ? new([], problem!.Message)
            : now.HeadCommit != pr.HeadCommit ? new([], "New commits arrived: refresh to see them.")
            : files.Count < now.ChangedFiles ? new(files, $"GitHub only gave {files.Count:N0} of the {now.ChangedFiles:N0} files: read this one on GitHub.")
            : new(files, null);
    }

    private static PullRequestFile ReadFile(JsonElement node)
    {
        var added = node.GetProperty("additions").GetInt32();
        var removed = node.GetProperty("deletions").GetInt32();
        var patch = PullRequestReader.Text(node, "patch");
        var file = new GitChangedFile(PullRequestReader.Text(node, "filename") ?? string.Empty, PullRequestReader.Text(node, "previous_filename"),
            PullRequestReader.Text(node, "status") switch
            {
                "added" or "copied" => GitFileChange.Added,
                "removed" => GitFileChange.Deleted,
                "renamed" => GitFileChange.Renamed,
                _ => GitFileChange.Modified,
            }, added, removed);
        return new(file, patch is not null ? GitHistoryParser.ParsePatch(patch, file)
            : new GitPatch([], added + removed > 0 ? "Too long for GitHub to send: read it there."
                : file.Change == GitFileChange.Renamed ? "Only the name changed."
                : "A binary or empty file: there are no lines to show."));
    }

    /// <summary>Approves the commit that was read, never a later one. Null when it worked.</summary>
    public Task<GitHubProblem?> ApproveAsync(PullRequest pr) =>
        SendAsync("POST", Address(pr) + "/reviews", "commit_id=" + pr.HeadCommit, "event=APPROVE");

    /// <summary>Merges only if the pull request still is at the commit that was read. Null when it worked.</summary>
    public Task<GitHubProblem?> MergeAsync(PullRequest pr, MergeMethod method) =>
        SendAsync("PUT", Address(pr) + "/merge", "sha=" + pr.HeadCommit, "merge_method=" + method switch
        {
            MergeMethod.Squash => "squash",
            MergeMethod.Merge => "merge",
            _ => "rebase",
        });

    /// <summary>
    /// Deletes the branch of a merged pull request on GitHub. <c>Kept</c> says why it is still there, or null when it is gone;
    /// <c>Problem</c> is set when that is because GitHub didn't do or answer something.
    /// </summary>
    public async Task<(string? Kept, GitHubProblem? Problem)> DeleteBranchAsync(PullRequest pr)
    {
        if (PullRequestRules.WhyNotDeleteBranch(pr) is { } reason)
        {
            return (reason, null);
        }

        var branch = string.Join('/', pr.HeadBranch.Split('/').Select(Uri.EscapeDataString));
        var current = await gh.RunAsync(["api", $"repos/{pr.Repository}/git/ref/heads/{branch}"], s_timeout).ConfigureAwait(false);
        if (current is not { Success: true })
        {
            var problem = GitHubProblem.Of(current);
            return problem.Status == 404 ? (null, null) : (problem.Message, problem);
        }

        if (GitHubGraph.Parse(current.Output) is not { ValueKind: JsonValueKind.Object } answer || PullRequestReader.Object(answer, "object") is not { } target
            || PullRequestReader.Text(target, "sha") != pr.HeadCommit)
        {
            return ("it has commits that weren't merged", null);
        }

        // Deleting it would close them.
        var owner = pr.Repository.Split('/')[0];
        foreach (var (filter, why) in new[] { ("base=" + Uri.EscapeDataString(pr.HeadBranch), "another pull request goes into it"), ("head=" + Uri.EscapeDataString($"{owner}:{pr.HeadBranch}"), "another pull request comes from it") })
        {
            var others = await gh.RunAsync(["api", $"repos/{pr.Repository}/pulls?state=open&per_page=5&{filter}"], s_timeout).ConfigureAwait(false);
            if (others is not { Success: true } || GitHubGraph.Parse(others.Output) is not { ValueKind: JsonValueKind.Array } open)
            {
                var problem = GitHubProblem.Of(others is { Success: true } ? new GitResult(1, string.Empty, "GitHub's answer couldn't be read.") : others);
                return (problem.Message, problem);
            }

            // GitHub's list can still have the one that was merged a moment ago.
            if (open.EnumerateArray().Any(o => !(o.TryGetProperty("number", out var number) && number.TryGetInt32(out var n) && n == pr.Number)))
            {
                return (why, null);
            }
        }

        // Whatever its name: when GitHub doesn't tell everything, it stays.
        var (data, warning, unknown) = await _graph.QueryAsync(PullRequestReader.BranchUseQuery,
            ["-f", "owner=" + owner, "-f", "name=" + pr.Repository.Split('/')[1], "-f", "branch=" + pr.HeadBranch, "-f", "ref=refs/heads/" + pr.HeadBranch], CancellationToken.None).ConfigureAwait(false);
        if (unknown is not null || warning is not null || data is not { } use || PullRequestReader.Object(use, "repository") is not { } repository)
        {
            return (unknown?.Message ?? warning ?? "GitHub didn't say what it is used for", unknown);
        }

        if (PullRequestReader.WhyBranchStays(repository) is { } stays)
        {
            return (stays, null);
        }

        if (PullRequestReader.Text(repository, "id") is not { } id)
        {
            return ("GitHub didn't say which repository it is in", null);
        }

        // Someone may push between the looking and the deleting: with the commit in the request, GitHub refuses then.
        var (_, refusal, failed) = await _graph.QueryAsync(PullRequestReader.DeleteBranchQuery,
            ["-f", "repository=" + id, "-f", "ref=refs/heads/" + pr.HeadBranch, "-f", "seen=" + pr.HeadCommit], CancellationToken.None).ConfigureAwait(false);
        if (failed is null && refusal is null)
        {
            return (null, null);
        }

        if (failed is not { Kind: GitHubProblemKind.RateLimited or GitHubProblemKind.NotInstalled or GitHubProblemKind.NotSignedIn })
        {
            // It says little about why, and without an answer it may be gone: look instead of guessing.
            var after = await gh.RunAsync(["api", $"repos/{pr.Repository}/git/ref/heads/{branch}"], s_timeout).ConfigureAwait(false);
            if (after is { Success: true })
            {
                if (GitHubGraph.Parse(after.Output) is { ValueKind: JsonValueKind.Object } there && PullRequestReader.Object(there, "object") is { } tip
                    && PullRequestReader.Text(tip, "sha") is { } sha && sha != pr.HeadCommit)
                {
                    return ("new commits arrived just before it was deleted", null);
                }

                // GitHub answers, so the next one may work.
                failed = new(GitHubProblemKind.Refused, failed?.Status ?? 0, failed?.Message ?? refusal!);
            }
            else if (GitHubProblem.Of(after).Status == 404)
            {
                return (null, null);
            }
        }

        return (failed?.Message ?? refusal, failed);
    }

    /// <summary>What was reported about the last commit of each branch: the builds that run after a merge.</summary>
    public async Task<(IReadOnlyList<BranchBuild> Builds, GitHubProblem? Problem)> BuildsAsync(IReadOnlyList<RepositoryBranch> branches, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(branches);
        var builds = new List<BranchBuild>();
        foreach (var chunk in branches.Where(b => PullRequestReader.IsRepositoryName(b.Repository)).Chunk(25))
        {
            var variables = chunk.SelectMany((b, i) =>
            {
                var (owner, name) = Split(b.Repository);
                return new[] { "-f", $"o{i}={owner}", "-f", $"n{i}={name}", "-f", $"b{i}=refs/heads/{b.Branch}" };
            }).ToList();
            var (data, warning, problem) = await _graph.QueryAsync(PullRequestReader.BuildsQuery(chunk.Length), variables, cancellationToken).ConfigureAwait(false);
            if (data is not { } answer)
            {
                return (builds, problem);
            }

            builds.AddRange(chunk.Select((b, i) => PullRequestReader.ReadBuild(b, PullRequestReader.Object(answer, $"r{i}"), warning)));
        }

        return (builds, null);
    }

    // Never cancelled: once sent, only GitHub's answer says whether it was done.
    private async Task<GitHubProblem?> SendAsync(string method, string address, params string[] fields)
    {
        var result = await gh.RunAsync(["api", "-X", method, address, .. fields.SelectMany(f => new[] { "-f", f })], s_timeout).ConfigureAwait(false);
        return result is { Success: true } ? null : GitHubProblem.Of(result);
    }

    private static string Address(PullRequest pr)
    {
        var (owner, name) = Split(pr.Repository);
        return $"repos/{owner}/{name}/pulls/{Number(pr)}";
    }

    private static (string Owner, string Name) Split(string repository) =>
        PullRequestReader.IsRepositoryName(repository) && repository.Split('/') is [var owner, var name] ? (owner, name)
            : throw new ArgumentException("Not a repository's name.", nameof(repository));

    private static string Number(PullRequest pr) => pr.Number.ToString(CultureInfo.InvariantCulture);
}
