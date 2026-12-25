using System.Text.Json;

namespace DevToolsHub.Repos.Core;

/// <summary>What was found; <paramref name="Problem"/> says why it isn't everything.</summary>
public sealed record CheckupPage(string Login, IReadOnlyList<string> Owners, IReadOnlyList<RepositoryState> Repositories, string? Warning, GitHubProblem? Problem);

/// <summary>Reads the state of every repository of the user and of their organizations. It changes nothing and keeps nothing.</summary>
public sealed class RepositoryCheckupClient(IGitHubCli gh)
{
    private const int RepositoriesAtOnce = 5;
    private const int MaxAlertPages = 10;

    private readonly GitHubGraph _graph = new(gh);

    public async Task<CheckupPage> ReadAsync(IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var (login, owners, problem) = await _graph.OwnersAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<RepositoryState>();
        string? warning = null;
        if (problem is not null)
        {
            return new(login, owners, found, warning, problem);
        }

        foreach (var owner in owners)
        {
            string? after = null;
            do
            {
                var (data, answerWarning, answerProblem) = await _graph.QueryAsync(CheckupReader.RepositoriesQuery, Variables(("login", owner), ("after", after)), cancellationToken).ConfigureAwait(false);
                warning ??= answerWarning;
                if (answerProblem is { StopsEverything: true })
                {
                    return new(login, owners, found, warning, answerProblem);
                }

                // An organization that asks for its own sign-in answers nothing: the others still show.
                if (data is not { } answer || PullRequestReader.Object(answer, "repositoryOwner") is not { } holder || PullRequestReader.Object(holder, "repositories") is not { } repositories)
                {
                    warning ??= answerProblem?.Message ?? $"nothing of {owner} came";
                    break;
                }

                foreach (var node in PullRequestReader.Nodes(repositories))
                {
                    if (CheckupReader.Read(node) is { } repository)
                    {
                        (repository, var more) = await WithEveryAlertAsync(repository, node, cancellationToken).ConfigureAwait(false);
                        warning ??= more;
                        found.Add(repository);
                    }
                }

                progress?.Report(found.Count);
                after = Next(repositories);
            }
            while (after is not null);
        }

        return new(login, owners, found, warning, null);
    }

    private async Task<(RepositoryState Repository, string? Warning)> WithEveryAlertAsync(RepositoryState repository, JsonElement node, CancellationToken cancellationToken)
    {
        if (PullRequestReader.Object(node, "vulnerabilityAlerts") is not { } first || Next(first) is not { } after)
        {
            return (repository, null);
        }

        var alerts = repository.Alerts.ToList();
        var parts = repository.Name.Split('/');
        string? next = after;
        for (var page = 0; next is not null && page < MaxAlertPages; page++)
        {
            var (data, _, _) = await _graph.QueryAsync(CheckupReader.AlertsQuery, Variables(("owner", parts[0]), ("name", parts[1]), ("after", next)), cancellationToken).ConfigureAwait(false);
            if (data is not { } answer || PullRequestReader.Object(answer, "repository") is not { } holder || PullRequestReader.Object(holder, "vulnerabilityAlerts") is not { } connection)
            {
                break;
            }

            alerts.AddRange(CheckupReader.ReadAlerts(repository.Name, connection));
            next = Next(connection);
        }

        return (repository with { Alerts = alerts }, next is null ? null : $"only the first {alerts.Count:N0} alerts of {repository.Name} are here");
    }

    /// <summary>
    /// The branches on GitHub whose pull request was merged. Asked a few repositories at a time, as GitHub looks up the pull
    /// requests of every branch.
    /// </summary>
    public async Task<(IReadOnlyList<MergedBranch> Branches, string? Warning, GitHubProblem? Problem)> BranchesAsync(
        IReadOnlyList<string> repositories, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repositories);
        var found = new List<MergedBranch>();
        string? warning = null;
        var waiting = new Queue<(string Repository, string? After)>(repositories.Where(PullRequestReader.IsRepositoryName).Select(r => (r, (string?)null)));
        while (waiting.Count > 0)
        {
            var chunk = Enumerable.Range(0, Math.Min(RepositoriesAtOnce, waiting.Count)).Select(_ => waiting.Dequeue()).ToList();
            var variables = chunk.SelectMany((c, i) => Variables(($"o{i}", c.Repository.Split('/')[0]), ($"n{i}", c.Repository.Split('/')[1]), ($"a{i}", c.After))).ToList();
            var (data, answerWarning, problem) = await _graph.QueryAsync(CheckupReader.BranchesQuery(chunk.Count), variables, cancellationToken).ConfigureAwait(false);
            warning ??= answerWarning;
            if (data is not { } answer)
            {
                return (found, warning, problem);
            }

            for (var i = 0; i < chunk.Count; i++)
            {
                if (PullRequestReader.Object(answer, $"r{i}") is { } repository)
                {
                    found.AddRange(CheckupReader.ReadBranches(repository));
                    if (PullRequestReader.Object(repository, "refs") is { } refs && Next(refs) is { } after)
                    {
                        waiting.Enqueue((chunk[i].Repository, after));
                    }
                }
            }

            progress?.Report(Math.Max(0, repositories.Count - waiting.Count));
        }

        return (found, warning, null);
    }

    private static string? Next(JsonElement connection) =>
        PullRequestReader.Object(connection, "pageInfo") is { } page && PullRequestReader.Flag(page, "hasNextPage") ? PullRequestReader.Text(page, "endCursor") : null;

    /// <summary>For gh, always as text; one without a value isn't sent.</summary>
    private static List<string> Variables(params (string Name, string? Value)[] values) => [.. values.Where(v => v.Value is not null).SelectMany(v => new[] { "-f", $"{v.Name}={v.Value}" })];
}
