using System.Text.Json;

namespace DevToolsHub.Repos.Core;

/// <summary>Questions to GitHub's GraphQL API through gh, and what the tools of the GitHub group ask alike.</summary>
internal sealed class GitHubGraph(IGitHubCli gh)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    // gh fails when GitHub answers with errors, even when most of the answer is there: a repository behind a single sign-on, for one.
    public async Task<(JsonElement? Data, string? Warning, GitHubProblem? Problem)> QueryAsync(string query, IReadOnlyList<string> variables, CancellationToken cancellationToken)
    {
        var result = await gh.RunAsync(["api", "graphql", "-f", "query=" + query, .. variables], s_timeout, cancellationToken).ConfigureAwait(false);
        if (result is not null && Parse(result.Output) is { ValueKind: JsonValueKind.Object } answer && PullRequestReader.Object(answer, "data") is { } data)
        {
            var errors = answer.TryGetProperty("errors", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : [];
            if (errors.Count > 0 && errors.TrueForAll(IsAboutAlerts))
            {
                return (data, null, null);
            }

            var warning = errors.Where(e => !IsAboutAlerts(e)).Select(e => PullRequestReader.Text(e, "message")).FirstOrDefault();
            if (result.Success || warning is null)
            {
                return (data, warning, null);
            }

            // It did answer: only a part was refused, and the next question may well be fine.
            var problem = GitHubProblem.Of(result);
            return (data, warning, problem is { Kind: GitHubProblemKind.NoAnswer } ? new(GitHubProblemKind.Refused, problem.Status, warning) : problem with { Message = warning });
        }

        return (null, null, GitHubProblem.Of(result is { Success: true } ? new GitResult(1, string.Empty, "GitHub's answer couldn't be read.") : result));
    }

    /// <summary>The alerts of a repository that the login may not see: it is said next to the repository, as "can't tell".</summary>
    private static bool IsAboutAlerts(JsonElement error) =>
        error.ValueKind == JsonValueKind.Object && error.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.Array
        && path.EnumerateArray().Any(p => p.ValueKind == JsonValueKind.String && p.GetString() == "vulnerabilityAlerts");

    /// <summary>The login and, after it, its organizations.</summary>
    public async Task<(string Login, IReadOnlyList<string> Owners, GitHubProblem? Problem)> OwnersAsync(CancellationToken cancellationToken)
    {
        var (data, _, problem) = await QueryAsync(PullRequestReader.OwnersQuery, [], cancellationToken).ConfigureAwait(false);
        if (data is not { } answer || LoginOf(answer) is not { Length: > 0 } login)
        {
            return (string.Empty, [], problem ?? new(GitHubProblemKind.Refused, 0, "GitHub didn't say who is signed in."));
        }

        var organizations = PullRequestReader.Object(answer.GetProperty("viewer"), "organizations") is { } o
            ? PullRequestReader.Nodes(o).Select(n => PullRequestReader.Text(n, "login")).OfType<string>() : [];
        return (login, [.. new[] { login }.Concat(organizations).Where(PullRequestReader.IsLogin).Distinct(StringComparer.OrdinalIgnoreCase)], null);
    }

    public static string LoginOf(JsonElement data) => PullRequestReader.Object(data, "viewer") is { } viewer ? PullRequestReader.Text(viewer, "login") ?? string.Empty : string.Empty;

    public static JsonElement? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
