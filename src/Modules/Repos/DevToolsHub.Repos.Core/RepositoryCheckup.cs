using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

public enum AlertSeverity
{
    Unknown,
    Low,
    Moderate,
    High,
    Critical,
}

/// <summary>Whether GitHub says which known vulnerabilities a repository has.</summary>
public enum AlertAccess
{
    Read,

    /// <summary>Dependabot alerts are turned off in the repository.</summary>
    Off,

    /// <summary>The login may not see them, which isn't the same as having none.</summary>
    Hidden,
}

/// <summary>An open Dependabot alert: a package with a known vulnerability, in a file of a repository.</summary>
/// <param name="Requirement">The version the file has, as "= 1.2.3" or "~> 1.2".</param>
/// <param name="FixedIn">The first version without it, or null while there is none.</param>
/// <param name="FixNumber">The open pull request that Dependabot linked to it.</param>
public sealed record SecurityAlert(
    string Repository, int Number, string Ecosystem, string Package, AlertSeverity Severity, string Summary, string? AdvisoryUrl, string? Requirement, string? FixedIn,
    string File, bool IsDevelopmentOnly, DateTimeOffset CreatedAt, int? FixNumber)
{
    public string Url => $"https://github.com/{Repository}/security/dependabot/{Number.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>One of the checks of a commit.</summary>
public sealed record CommitCheck(string Name, BuildState State, string? Url);

/// <summary>The last commit of the main branch, and how it built.</summary>
public sealed record MainBranch(BranchBuild Build, IReadOnlyList<CommitCheck> Checks, string Commit, string Title, string Author, DateTimeOffset CommittedAt, string? Url)
{
    public string Name => Build.Branch.Branch;
}

/// <summary>A repository, as GitHub had it when it was read.</summary>
/// <param name="Main">Null for a repository without commits.</param>
public sealed record RepositoryState(string Name, string Url, DateTimeOffset? PushedAt, bool CanWrite, IReadOnlyList<string> Languages, bool HasDependabotFile, MainBranch? Main,
    AlertAccess AlertAccess, IReadOnlyList<SecurityAlert> Alerts);

/// <summary>A branch on GitHub whose pull request was merged.</summary>
/// <param name="PullRequest">The merged pull request; its <see cref="PullRequest.HeadCommit"/> is the last commit that went in.</param>
/// <param name="HasNewCommits">There are commits after the ones that were merged.</param>
public sealed record MergedBranch(PullRequest PullRequest, DateTimeOffset MergedAt, bool HasNewCommits)
{
    public string Key => $"{PullRequest.Repository}:{PullRequest.HeadBranch}";

    /// <summary>
    /// The branch it went into when that isn't the main one: qa, with the way to main maybe still ahead. Null for one made only
    /// for the branch it went into, as Dependabot and an upgrade do (ABC-123/qa into qa).
    /// </summary>
    public string? OnlyInto => PullRequest.BaseBranch == PullRequest.DefaultBranch || PullRequest.HeadBranch.EndsWith("/" + PullRequest.BaseBranch, StringComparison.Ordinal)
        || PullRequest.HeadBranch.StartsWith("dependabot/", StringComparison.Ordinal) ? null : PullRequest.BaseBranch;
}

/// <summary>The questions of the repository check-up to GitHub's GraphQL API, and what it answers.</summary>
public static partial class CheckupReader
{
    /// <summary>The repositories of an owner that aren't archived or a fork: $login and $after.</summary>
    public const string RepositoriesQuery = """
        query($login: String!, $after: String) {
          viewer { login }
          repositoryOwner(login: $login) {
            repositories(first: 25, after: $after, ownerAffiliations: [OWNER], isArchived: false, isFork: false, orderBy: { field: NAME, direction: ASC }) {
              pageInfo { hasNextPage endCursor }
              nodes {
                nameWithOwner url pushedAt viewerPermission hasVulnerabilityAlertsEnabled
                languages(first: 3, orderBy: { field: SIZE, direction: DESC }) { nodes { name } }
                yml: object(expression: "HEAD:.github/dependabot.yml") { __typename }
                yaml: object(expression: "HEAD:.github/dependabot.yaml") { __typename }
                defaultBranchRef {
                  name
                  target {
                    ... on Commit {
                      oid url messageHeadline committedDate
                      author { name user { login } }
                      statusCheckRollup {
                        state
                        contexts(first: 50) {
                          nodes {
                            __typename
                            ... on CheckRun { name status conclusion detailsUrl }
                            ... on StatusContext { context state targetUrl }
                          }
                        }
                      }
                    }
                  }
                }
                vulnerabilityAlerts(first: 50, states: [OPEN]) { ...Alerts }
              }
            }
          }
        }

        """ + AlertFields;

    /// <summary>The next alerts of a repository with many: $owner, $name and $after.</summary>
    public const string AlertsQuery = """
        query($owner: String!, $name: String!, $after: String) {
          repository(owner: $owner, name: $name) { vulnerabilityAlerts(first: 100, after: $after, states: [OPEN]) { ...Alerts } }
        }

        """ + AlertFields;

    private const string AlertFields = """
        fragment Alerts on RepositoryVulnerabilityAlertConnection {
          pageInfo { hasNextPage endCursor }
          nodes {
            number createdAt vulnerableManifestPath vulnerableRequirements dependencyScope
            securityAdvisory { summary permalink }
            securityVulnerability { severity firstPatchedVersion { identifier } package { name ecosystem } }
            dependabotUpdate { pullRequest { number state } }
          }
        }
        """;

    /// <summary>The branches of several repositories, with their last merged pull request: $o0/$n0, $o1/$n1...</summary>
    public static string BranchesQuery(int count)
    {
        var numbers = Enumerable.Range(0, count).ToList();
        return $"query({string.Join(", ", numbers.Select(i => $"$o{i}: String!, $n{i}: String!, $a{i}: String"))}) {{\n"
            + string.Concat(numbers.Select(i => $"  r{i}: repository(owner: $o{i}, name: $n{i}) {{ ...Branches refs(refPrefix: \"refs/heads/\", first: 50, after: $a{i}) {{ ...Refs }} }}\n"))
            + """
              }
              fragment Branches on Repository { nameWithOwner defaultBranchRef { name } }
              fragment Refs on RefConnection {
                pageInfo { hasNextPage endCursor }
                nodes {
                  name
                  target { oid }
                  branchProtectionRule { id }
                  refUpdateRule { allowsDeletions }
                  rules(first: 30) { nodes { type } }
                  open: associatedPullRequests(first: 1, states: [OPEN]) { totalCount }
                  merged: associatedPullRequests(first: 1, states: [MERGED], orderBy: { field: CREATED_AT, direction: DESC }) {
                    totalCount
                    nodes { number title url mergedAt createdAt headRefName headRefOid baseRefName isCrossRepository author { login }
                      timelineItems(last: 1, itemTypes: [HEAD_REF_DELETED_EVENT, HEAD_REF_RESTORED_EVENT]) { nodes { __typename } }
                    }
                  }
                }
              }
              """;
    }

    /// <summary>A repository of an answer; null for one the login can't see.</summary>
    public static RepositoryState? Read(JsonElement node)
    {
        if (PullRequestReader.Text(node, "nameWithOwner") is not { } name || !PullRequestReader.IsRepositoryName(name))
        {
            return null;
        }

        var canWrite = PullRequestReader.Text(node, "viewerPermission") is "ADMIN" or "MAINTAIN" or "WRITE";
        var alerts = PullRequestReader.Object(node, "vulnerabilityAlerts") is { } connection ? ReadAlerts(name, connection) : null;

        // GitHub shows the alerts to those who can write. An empty list for anyone else says nothing.
        var access = alerts is { Count: > 0 } ? AlertAccess.Read
            : !canWrite ? AlertAccess.Hidden
            : !PullRequestReader.Flag(node, "hasVulnerabilityAlertsEnabled") ? AlertAccess.Off
            : alerts is null ? AlertAccess.Hidden
            : AlertAccess.Read;
        return new(name, $"https://github.com/{name}", Date(node, "pushedAt"), canWrite,
            PullRequestReader.Object(node, "languages") is { } languages ? [.. PullRequestReader.Nodes(languages).Select(l => PullRequestReader.Text(l, "name")).OfType<string>()] : [],
            PullRequestReader.Object(node, "yml") is not null || PullRequestReader.Object(node, "yaml") is not null, ReadMain(name, node), access, alerts ?? []);
    }

    private static MainBranch? ReadMain(string repository, JsonElement node)
    {
        if (PullRequestReader.Object(node, "defaultBranchRef") is not { } main || PullRequestReader.Text(main, "name") is not { } name
            || PullRequestReader.Object(main, "target") is not { } commit || PullRequestReader.Text(commit, "oid") is not { } oid)
        {
            return null;
        }

        var author = PullRequestReader.Object(commit, "author");
        var login = author is { } a && PullRequestReader.Object(a, "user") is { } user ? PullRequestReader.Text(user, "login") : null;
        var checks = PullRequestReader.Object(commit, "statusCheckRollup") is { } rollup && PullRequestReader.Object(rollup, "contexts") is { } contexts
            ? PullRequestReader.Nodes(contexts).Select(ReadCheck).OrderByDescending(c => c.State).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList() : [];
        return new(PullRequestReader.ReadBuild(new RepositoryBranch(repository, name), commit), checks, oid, PullRequestReader.Text(commit, "messageHeadline") ?? string.Empty,
            login ?? (author is { } b ? PullRequestReader.Text(b, "name") : null) ?? "unknown", Date(commit, "committedDate") ?? default, PullRequestReader.Text(commit, "url"));
    }

    private static CommitCheck ReadCheck(JsonElement node) => new(PullRequestReader.Text(node, "name") ?? PullRequestReader.Text(node, "context") ?? "check",
        PullRequestReader.IsFailedCheck(node) ? BuildState.Failed
            : PullRequestReader.Text(node, "conclusion") is not null || PullRequestReader.Text(node, "state") == "SUCCESS" ? BuildState.Passed
            : BuildState.Running,
        PullRequestReader.Text(node, "detailsUrl") ?? PullRequestReader.Text(node, "targetUrl"));

    internal static List<SecurityAlert> ReadAlerts(string repository, JsonElement connection) => [.. PullRequestReader.Nodes(connection).Select(n => ReadAlert(repository, n)).OfType<SecurityAlert>()];

    private static SecurityAlert? ReadAlert(string repository, JsonElement node)
    {
        if (PullRequestReader.Object(node, "securityVulnerability") is not { } vulnerability || PullRequestReader.Object(vulnerability, "package") is not { } package
            || !node.TryGetProperty("number", out var number))
        {
            return null;
        }

        var advisory = PullRequestReader.Object(node, "securityAdvisory");
        var fix = PullRequestReader.Object(node, "dependabotUpdate") is { } update && PullRequestReader.Object(update, "pullRequest") is { } pr && PullRequestReader.Text(pr, "state") == "OPEN" ? pr : (JsonElement?)null;
        return new(repository, number.GetInt32(), PullRequestReader.Text(package, "ecosystem") ?? string.Empty, PullRequestReader.Text(package, "name") ?? string.Empty,
            PullRequestReader.Text(vulnerability, "severity") switch
            {
                "CRITICAL" => AlertSeverity.Critical,
                "HIGH" => AlertSeverity.High,
                "MODERATE" => AlertSeverity.Moderate,
                "LOW" => AlertSeverity.Low,
                _ => AlertSeverity.Unknown,
            },
            advisory is { } a ? PullRequestReader.Text(a, "summary") ?? string.Empty : string.Empty, advisory is { } b ? PullRequestReader.Text(b, "permalink") : null,
            PullRequestReader.Text(node, "vulnerableRequirements"),
            PullRequestReader.Object(vulnerability, "firstPatchedVersion") is { } patched ? PullRequestReader.Text(patched, "identifier") : null,
            PullRequestReader.Text(node, "vulnerableManifestPath") ?? string.Empty, PullRequestReader.Text(node, "dependencyScope") == "DEVELOPMENT",
            Date(node, "createdAt") ?? default, fix?.GetProperty("number").GetInt32());
    }

    /// <summary>The branches of a repository that did their work: merged, not protected, and not used by an open pull request.</summary>
    internal static IEnumerable<MergedBranch> ReadBranches(JsonElement repository)
    {
        if (PullRequestReader.Text(repository, "nameWithOwner") is not { } name || !PullRequestReader.IsRepositoryName(name) || PullRequestReader.Object(repository, "refs") is not { } refs)
        {
            yield break;
        }

        var main = PullRequestReader.Object(repository, "defaultBranchRef") is { } d ? PullRequestReader.Text(d, "name") : null;
        foreach (var node in PullRequestReader.Nodes(refs))
        {
            if (PullRequestReader.Text(node, "name") is not { } branch || PullRequestReader.Object(node, "target") is not { } target || PullRequestReader.Text(target, "oid") is not { } tip
                || IsKept(node) || PullRequestReader.Object(node, "merged") is not { } merged || PullRequestReader.Nodes(merged).FirstOrDefault() is not { ValueKind: JsonValueKind.Object } pr
                || PullRequestReader.Text(pr, "headRefOid") is not { } head || Date(pr, "mergedAt") is not { } mergedAt || PullRequestReader.Text(pr, "headRefName") != branch
                || IsAnotherBranch(pr))
            {
                continue;
            }

            var pullRequest = new PullRequest
            {
                Repository = name,
                Number = pr.GetProperty("number").GetInt32(),
                Title = PullRequestReader.Text(pr, "title") ?? string.Empty,
                Url = PullRequestReader.Text(pr, "url") ?? string.Empty,
                Author = PullRequestReader.Object(pr, "author") is { } author ? PullRequestReader.Text(author, "login") ?? "ghost" : "ghost",
                IsOpen = false,
                CreatedAt = Date(pr, "createdAt") ?? default,
                HeadBranch = branch,
                HeadCommit = head,
                BaseBranch = PullRequestReader.Text(pr, "baseRefName") ?? string.Empty,
                DefaultBranch = main,
                IsFromFork = PullRequestReader.Flag(pr, "isCrossRepository"),
            };
            if (PullRequestRules.WhyNotDeleteBranch(pullRequest) is null)
            {
                yield return new(pullRequest, mergedAt, tip != head);
            }
        }
    }

    /// <summary>A rule of the repository keeps it, an open pull request comes from it, or it was merged more than once, as the ones of environments are.</summary>
    private static bool IsKept(JsonElement branch) =>
        PullRequestReader.IsKeptByRule(branch) || PullRequestReader.Count(branch, "open") is not 0 || PullRequestReader.Count(branch, "merged") is not 1;

    /// <summary>
    /// GitHub finds the pull requests of a branch by its name. When the one that was merged was deleted, and not restored, the
    /// branch that is there now is another one that got the same name.
    /// </summary>
    private static bool IsAnotherBranch(JsonElement pullRequest) =>
        PullRequestReader.Object(pullRequest, "timelineItems") is { } events && PullRequestReader.Nodes(events).LastOrDefault() is { ValueKind: JsonValueKind.Object } last
        && PullRequestReader.Text(last, "__typename") == "HeadRefDeletedEvent";

    private static DateTimeOffset? Date(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var date) ? date : null;
}

/// <summary>A pull request that takes a repository to a version without the vulnerability.</summary>
public sealed record AlertFix(int Number, string Url, PullRequestChecks? Checks);

/// <summary>A vulnerable package in one repository.</summary>
/// <param name="FixedIn">The version that solves all of its alerts, or null when one of them has none yet.</param>
public sealed record VulnerableRepository(string Repository, IReadOnlyList<SecurityAlert> Alerts, string? FixedIn, AlertFix? Fix);

/// <summary>A vulnerable package and every repository that has it, as one update solves all its alerts.</summary>
/// <param name="Alerts">The worst first.</param>
public sealed record PackageAlerts(string Ecosystem, string Name, IReadOnlyList<SecurityAlert> Alerts, IReadOnlyList<VulnerableRepository> Repositories)
{
    public AlertSeverity Severity => Alerts[0].Severity;

    public DateTimeOffset Oldest => Alerts.Min(a => a.CreatedAt);
}

public static partial class SecurityAlerts
{
    /// <summary>
    /// The alerts by package, the worst first. The update may be in one of Dependabot's ordinary pull requests, which GitHub
    /// doesn't link to the alert: one that reaches the fixed version counts.
    /// </summary>
    public static IReadOnlyList<PackageAlerts> Group(IEnumerable<SecurityAlert> alerts, IReadOnlyList<PullRequest> updates)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        ArgumentNullException.ThrowIfNull(updates);
        var open = updates.ToLookup(p => p.Repository, StringComparer.OrdinalIgnoreCase);
        return
        [
            .. alerts.GroupBy(a => (a.Ecosystem, Name: a.Package.ToUpperInvariant())).Select(g =>
            {
                var worst = g.OrderByDescending(a => a.Severity).ThenBy(a => a.CreatedAt).ToList();
                return new PackageAlerts(worst[0].Ecosystem, worst[0].Package, worst,
                [
                    .. g.GroupBy(a => a.Repository, StringComparer.OrdinalIgnoreCase).OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase).Select(r =>
                    {
                        var list = r.OrderByDescending(a => a.Severity).ToList();
                        var version = list.Exists(a => a.FixedIn is null) ? null : list.Select(a => a.FixedIn!).Aggregate((a, b) => Compare(a, b) >= 0 ? a : b);
                        return new VulnerableRepository(r.Key, list, version, FixOf(list, version, [.. open[r.Key]]));
                    }),
                ]);
            }).OrderByDescending(p => p.Severity).ThenByDescending(p => p.Repositories.Count).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static AlertFix? FixOf(List<SecurityAlert> alerts, string? version, List<PullRequest> open)
    {
        if (version is not null && open.Find(p => p.Update?.Packages.Any(u => string.Equals(u.Name, alerts[0].Package, StringComparison.OrdinalIgnoreCase) && u.To is { } to && Compare(to, version) >= 0) == true) is { } update)
        {
            return new(update.Number, update.Url, update.Checks);
        }

        // One of several alerts with a pull request doesn't solve the others.
        return alerts.Select(a => a.FixNumber).Distinct().ToList() is [{ } number]
            ? new(number, $"https://github.com/{alerts[0].Repository}/pull/{number.ToString(CultureInfo.InvariantCulture)}", open.Find(p => p.Number == number)?.Checks) : null;
    }

    /// <summary>Which version is newer, by its numbers; the same numbers with a "-beta" come before the ones without.</summary>
    internal static int Compare(string a, string b)
    {
        var (x, y) = (Numbers(a), Numbers(b));
        for (var i = 0; i < Math.Max(x.Count, y.Count); i++)
        {
            var order = x.ElementAtOrDefault(i).CompareTo(y.ElementAtOrDefault(i));
            if (order != 0)
            {
                return order;
            }
        }

        return IsPrerelease(b).CompareTo(IsPrerelease(a));

        static List<long> Numbers(string version) => [.. Core().Match(version).Value.TrimStart('v', 'V').Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(n => long.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0)];

        static bool IsPrerelease(string version) => version.Split('+')[0].Contains('-', StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^[vV]?\d+(?:\.\d+)*")]
    private static partial Regex Core();
}
