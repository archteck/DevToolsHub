using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

public enum PullRequestChecks
{
    /// <summary>The repository runs none.</summary>
    None,
    Passed,
    Running,
    Failed,
}

public enum MergeMethod
{
    Squash,
    Merge,
    Rebase,
}

/// <summary>How big the jump of a Dependabot update is.</summary>
public enum UpdateSize
{
    Unknown,
    Patch,
    Minor,
    Major,
}

/// <summary>A package in a Dependabot pull request; the versions are null when Dependabot didn't write them.</summary>
public sealed record UpdatedPackage(string Name, string? From, string? To, UpdateSize Size)
{
    public override string ToString() => To is null ? Name : From is null ? $"{Name} {To}" : $"{Name} {From} → {To}";
}

/// <summary>What a Dependabot pull request updates: one package, or a whole group of them.</summary>
/// <param name="Packages">The biggest jumps first.</param>
public sealed record PackageUpdate(IReadOnlyList<UpdatedPackage> Packages)
{
    /// <summary>The biggest jump; unknown when one of them can't be told, unless another is a major.</summary>
    public UpdateSize Size { get; } = Packages.Any(p => p.Size == UpdateSize.Major) ? UpdateSize.Major
        : Packages.Count == 0 || Packages.Any(p => p.Size == UpdateSize.Unknown) ? UpdateSize.Unknown : Packages.Max(p => p.Size);

    public int Majors { get; } = Packages.Count(p => p.Size == UpdateSize.Major);
}

/// <summary>An open pull request, as GitHub had it when it was read.</summary>
public sealed record PullRequest
{
    public required string Repository { get; init; }

    public required int Number { get; init; }

    public required string Title { get; init; }

    public required string Url { get; init; }

    public string Author { get; init; } = string.Empty;

    /// <summary>Set for a pull request with nothing in it but Dependabot's own signed commit.</summary>
    public PackageUpdate? Update { get; init; }

    public bool IsOpen { get; init; } = true;

    public bool IsDraft { get; init; }

    /// <summary>GitHub doesn't let anyone approve their own.</summary>
    public bool IsMine { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public int Commits { get; init; }

    public int ChangedFiles { get; init; }

    public int Added { get; init; }

    public int Removed { get; init; }

    public string HeadBranch { get; init; } = string.Empty;

    /// <summary>The commit that everything here is about. Approving and merging name it, so a later push isn't let through.</summary>
    public required string HeadCommit { get; init; }

    public string BaseBranch { get; init; } = string.Empty;

    public string? DefaultBranch { get; init; }

    public bool IsFromFork { get; init; }

    /// <summary>GitHub's MergeStateStatus: CLEAN, BLOCKED, BEHIND, DIRTY, UNKNOWN...</summary>
    public string MergeState { get; init; } = "UNKNOWN";

    /// <summary>"net12.0" when it is only a .NET upgrade that the app made: one commit with its line, in a branch of the repository itself, and nothing but the files of an upgrade.</summary>
    public string? UpgradesTo { get; init; }

    /// <summary>It changes a pipeline, a workflow or a Dockerfile. Only known for an upgrade.</summary>
    public bool ChangesBuild { get; init; }

    public bool HasConflicts { get; init; }

    public bool UsesMergeQueue { get; init; }

    /// <summary>GitHub's ReviewDecision, or null when the repository asks for no review.</summary>
    public string? ReviewDecision { get; init; }

    public IReadOnlyList<string> ApprovedBy { get; init; } = [];

    /// <summary>You approved this very commit.</summary>
    public bool IsApprovedByMe { get; init; }

    public PullRequestChecks Checks { get; init; }

    /// <summary>The checks that failed or, when none did, all of them, by name.</summary>
    public string ChecksText { get; init; } = string.Empty;

    /// <summary>Where the check that matters ran, in Azure Pipelines or GitHub Actions: the one that failed, if any.</summary>
    public string? ChecksUrl { get; init; }

    /// <summary>You can write to the repository.</summary>
    public bool CanWrite { get; init; }

    public IReadOnlyList<MergeMethod> Methods { get; init; } = [];

    /// <summary>GitHub deletes the branch by itself after the merge.</summary>
    public bool DeletesBranchItself { get; init; }

    /// <summary>A rule of the repository doesn't let the branch be deleted.</summary>
    public bool IsHeadProtected { get; init; }

    public string Key => $"{Repository}#{Number.ToString(CultureInfo.InvariantCulture)}";
}

public sealed record RepositoryBranch(string Repository, string Branch);

public enum BuildState
{
    /// <summary>Nobody told GitHub about a build. It may have failed somewhere that doesn't.</summary>
    NotReported,
    Running,
    Passed,
    Failed,
}

/// <summary>What GitHub Actions, Azure Pipelines and others reported about the last commit of a branch.</summary>
/// <param name="Text">The checks (only the ones that failed, if any did), or why there is nothing to say.</param>
/// <param name="Url">The build, where it ran, or else the commit.</param>
public sealed record BranchBuild(RepositoryBranch Branch, BuildState State, string Text, string? Url);

/// <summary>What can be done with a pull request, and why not.</summary>
public static partial class PullRequestRules
{
    /// <summary>Branches of environments, the ones of tests before production.</summary>
    public static IReadOnlyList<string> Environments { get; } =
        ["dev", "develop", "development", "qa", "qld", "test", "tst", "uat", "hml", "homolog", "stage", "staging", "stg", "preprod", "pre-prod", "prod", "prd", "production", "main", "master"];

    // Release and environment branches are merged many times: deleting one because a pull request came from it would be a disaster.
    // No list has every name, so PullRequestClient also asks GitHub what the branch was used for before it deletes one.
    private static readonly HashSet<string> s_longLived = new(
        [.. Environments, "trunk", "testing", "quality", "sit", "int", "integration", "acc", "acceptance", "homologation", "pre", "preview", "live", "demo", "sandbox", "nightly", "next", "hotfix", "release", "releases", "gh-pages"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>What goes before the name of a branch that stays: release/2.0, env/qa.</summary>
    private static readonly HashSet<string> s_longLivedFolders = new(StringComparer.OrdinalIgnoreCase) { "release", "releases", "support", "env", "envs", "environment", "environments" };

    /// <summary>Null when it can be approved.</summary>
    public static string? WhyNotApprove(PullRequest pr)
    {
        ArgumentNullException.ThrowIfNull(pr);
        return !pr.IsOpen ? "it isn't open any more"
            : pr.IsDraft ? "it is still a draft"
            : pr.IsMine ? "GitHub doesn't let you approve your own"
            : null;
    }

    /// <summary>
    /// Null when it can be merged, as far as can be known before it is approved. Many repositories have no checks, or some that
    /// always fail: that is for the user to decide, and GitHub blocks the merge itself when a check is required.
    /// </summary>
    public static string? WhyNotMerge(PullRequest pr)
    {
        ArgumentNullException.ThrowIfNull(pr);
        return !pr.IsOpen ? "it isn't open any more"
            : pr.IsDraft ? "it is still a draft"
            : !pr.CanWrite ? "you can't write to this repository"
            : pr.HasConflicts ? "it has conflicts"
            : pr.ReviewDecision == "CHANGES_REQUESTED" ? "a reviewer asked for changes"
            : pr.Methods.Count == 0 ? "the repository allows no kind of merge"
            : LosesEnvironment(pr) ? $"GitHub would delete {pr.HeadBranch} after the merge: protect it, or turn off the automatic deletion of branches in the settings of the repository"
            : pr.UsesMergeQueue ? "the repository has a merge queue: merge it on GitHub"
            : pr.MergeState == "BEHIND" ? $"it is behind {pr.BaseBranch}, and the repository wants it up to date"
            : null;
    }

    /// <summary>
    /// Null when GitHub says it is ready now. GitHub lets an administrator merge what the rules of the repository block, so
    /// this is what keeps them.
    /// </summary>
    public static string? WhyNotMergeNow(PullRequest pr) => WhyNotMerge(pr) ?? pr.MergeState switch
    {
        "CLEAN" or "HAS_HOOKS" or "UNSTABLE" => null,
        "UNKNOWN" => "GitHub is still working out if it can be merged",
        _ => "the rules of the repository block it: a review or a check is missing",
    };

    /// <summary>From one environment into another, as qa into main. By its whole name: test-login is somebody's work.</summary>
    public static bool IsPromotion(PullRequest pr)
    {
        ArgumentNullException.ThrowIfNull(pr);
        return !pr.IsFromFork && (pr.HeadBranch == pr.DefaultBranch || Environments.Contains(pr.HeadBranch, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The repository deletes the branches that are merged, whichever they are. GitHub keeps the main one and the protected ones.</summary>
    private static bool LosesEnvironment(PullRequest pr) => pr.DeletesBranchItself && !pr.IsHeadProtected && pr.HeadBranch != pr.DefaultBranch && IsPromotion(pr);

    /// <summary>
    /// The way to merge that was asked for or, where the repository doesn't allow it, the first one it does. Between environments
    /// it is a merge commit: after a squash or a rebase, git doesn't know that the changes are the same, and the next time is a conflict.
    /// </summary>
    public static MergeMethod MethodFor(PullRequest pr, MergeMethod wanted)
    {
        ArgumentNullException.ThrowIfNull(pr);
        return IsPromotion(pr) && pr.Methods.Contains(MergeMethod.Merge) ? MergeMethod.Merge
            : pr.Methods.Count == 0 || pr.Methods.Contains(wanted) ? wanted : pr.Methods[0];
    }

    /// <summary>One to pick without being asked: a small Dependabot update that nothing speaks against, and that isn't waiting for someone else.</summary>
    public static bool IsEasy(PullRequest pr)
    {
        ArgumentNullException.ThrowIfNull(pr);
        return pr.Update is { Size: UpdateSize.Patch or UpdateSize.Minor } && pr.Checks is (PullRequestChecks.None or PullRequestChecks.Passed)
            && !(pr.IsApprovedByMe && pr.ReviewDecision == "REVIEW_REQUIRED") && WhyNotMerge(pr) is null;
    }

    /// <summary>Null when the branch can go after the merge.</summary>
    public static string? WhyNotDeleteBranch(PullRequest pr)
    {
        ArgumentNullException.ThrowIfNull(pr);
        return pr.IsFromFork ? "the branch is in a fork"
            : pr.HeadBranch.Length == 0 || pr.HeadBranch == pr.DefaultBranch || pr.HeadBranch == pr.BaseBranch || IsLongLived(pr.HeadBranch) ? $"{pr.HeadBranch} looks like a branch that stays"
            : null;
    }

    /// <summary>By its name alone. When in doubt it stays: qa2, prod-pt, prod/pt and 2.x too.</summary>
    internal static bool IsLongLived(string branch)
    {
        if (branch.Split('/') is [var folder, _, ..])
        {
            return s_longLivedFolders.Contains(folder) || Environments.Contains(FirstWord(folder), StringComparer.OrdinalIgnoreCase);
        }

        return s_longLived.Contains(branch) || s_longLived.Contains(FirstWord(branch)) || VersionName().IsMatch(branch);

        static string FirstWord(string name) => name.Split('-', '_', '.')[0].TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
    }

    [GeneratedRegex(@"^v?\d+(?:\.(?:\d+|x))*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionName();
}

/// <summary>The questions to GitHub's GraphQL API and what it answers.</summary>
public static partial class PullRequestReader
{
    public const string SearchQuery = """
        query($search: String!, $after: String) {
          viewer { login }
          search(query: $search, type: ISSUE, first: 50, after: $after) {
            issueCount
            pageInfo { hasNextPage endCursor }
            nodes { ...PullRequestFields }
          }
        }

        """;

    public const string OneQuery = """
        query($owner: String!, $name: String!, $number: Int!) {
          viewer { login }
          repository(owner: $owner, name: $name) { pullRequest(number: $number) { ...PullRequestFields } }
        }

        """;

    /// <summary>What a branch was used for, and the rules that keep it: $owner, $name, $branch and $ref, which is the branch with refs/heads/.</summary>
    public const string BranchUseQuery = """
        query($owner: String!, $name: String!, $branch: String!, $ref: String!) {
          repository(owner: $owner, name: $name) {
            id
            into: pullRequests(baseRefName: $branch, first: 1) { totalCount }
            merged: pullRequests(headRefName: $branch, states: [MERGED], first: 1) { totalCount }
            ref(qualifiedName: $ref) {
              branchProtectionRule { id }
              refUpdateRule { allowsDeletions }
              rules(first: 30) { nodes { type } }
            }
          }
        }
        """;

    /// <summary>Deletes a branch only while it is at the commit that was seen: GitHub compares and deletes in one go.</summary>
    public const string DeleteBranchQuery = """
        mutation($repository: ID!, $ref: GitRefname!, $seen: GitObjectID!) {
          updateRefs(input: { repositoryId: $repository, refUpdates: [{ name: $ref, beforeOid: $seen, afterOid: "0000000000000000000000000000000000000000" }] }) { clientMutationId }
        }
        """;

    /// <summary>
    /// Why a branch has to stay, from the answer to <see cref="BranchUseQuery"/>, or null when it can go. A name says little: a
    /// branch that pull requests went into, or that was merged more than once, is one that people keep using.
    /// </summary>
    internal static string? WhyBranchStays(JsonElement repository)
    {
        if (Object(repository, "ref") is not { } branch || Count(repository, "into") is not { } into || Count(repository, "merged") is not { } merged)
        {
            return "GitHub didn't say what it is used for";
        }

        return IsKeptByRule(branch) ? "a rule of the repository protects it"
            : into > 0 ? "pull requests went into it, so it looks like a branch that stays"
            : merged > 1 ? "it was merged more than once, so it looks like a branch that stays"
            : null;
    }

    /// <summary>A rule of the repository doesn't let everyone delete the branch.</summary>
    internal static bool IsKeptByRule(JsonElement branch) =>
        Object(branch, "branchProtectionRule") is not null
        || (Object(branch, "refUpdateRule") is { } rule && !Flag(rule, "allowsDeletions"))
        || (Object(branch, "rules") is { } rules && Nodes(rules).Any(r => Text(r, "type") is "DELETION" or "LOCK_BRANCH"));

    internal static int? Count(JsonElement node, string connection) =>
        Object(node, connection) is { } c && c.TryGetProperty("totalCount", out var count) && count.TryGetInt32(out var n) ? n : null;

    public const string OwnersQuery = "query { viewer { login organizations(first: 100) { nodes { login } } } }";

    public const string Fields = """
        fragment PullRequestFields on PullRequest {
          number title url state isDraft createdAt additions deletions changedFiles viewerDidAuthor
          headRefName headRefOid baseRefName isCrossRepository mergeable mergeStateStatus isMergeQueueEnabled reviewDecision
          author { __typename login }
          repository {
            nameWithOwner viewerPermission squashMergeAllowed mergeCommitAllowed rebaseMergeAllowed deleteBranchOnMerge
            defaultBranchRef { name }
          }
          headRef { branchProtectionRule { id } refUpdateRule { allowsDeletions } rules(first: 30) { nodes { type } } }
          latestOpinionatedReviews(first: 50) { nodes { state author { login } commit { oid } } }
          files(first: 100) { totalCount nodes { path } }
          commits(last: 1) {
            totalCount
            nodes {
              commit {
                messageBody
                author { email }
                committer { email }
                signature { isValid wasSignedByGitHub }
                statusCheckRollup {
                  state
                  contexts(first: 30) {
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
        }
        """;

    /// <summary>The last commit of several branches, with their checks: $o0/$n0 and $b0, $o1/$n1 and $b1...</summary>
    public static string BuildsQuery(int count)
    {
        var numbers = Enumerable.Range(0, count).ToList();
        return $"query({string.Join(", ", numbers.Select(i => $"$o{i}: String!, $n{i}: String!, $b{i}: String!"))}) {{\n"
            + string.Concat(numbers.Select(i => $"  r{i}: repository(owner: $o{i}, name: $n{i}) {{ ref(qualifiedName: $b{i}) {{ target {{ ...Build }} }} }}\n"))
            + """
              }
              fragment Build on Commit {
                url
                statusCheckRollup {
                  state
                  contexts(first: 50) {
                    nodes {
                      __typename
                      ... on CheckRun { name conclusion detailsUrl }
                      ... on StatusContext { context state targetUrl }
                    }
                  }
                }
              }
              """;
    }

    /// <summary>The build of a branch; <paramref name="repository"/> is null when GitHub didn't show it.</summary>
    public static BranchBuild ReadBuild(RepositoryBranch branch, JsonElement? repository, string? warning = null)
    {
        if (repository is not { } r || Object(r, "ref") is not { } reference || Object(reference, "target") is not { } commit)
        {
            return new(branch, BuildState.NotReported, warning ?? "GitHub didn't show the branch", null);
        }

        return ReadBuild(branch, commit);
    }

    internal static BranchBuild ReadBuild(RepositoryBranch branch, JsonElement commit)
    {
        var page = Text(commit, "url");
        if (Object(commit, "statusCheckRollup") is not { } rollup)
        {
            return new(branch, BuildState.NotReported, "no build told GitHub how it went", page);
        }

        var state = Text(rollup, "state") switch
        {
            "SUCCESS" => BuildState.Passed,
            "FAILURE" or "ERROR" => BuildState.Failed,
            _ => BuildState.Running,
        };
        var (text, url) = Describe(rollup, state == BuildState.Failed);
        return new(branch, state, text, url ?? page);
    }

    private const string GitHubEmail = "noreply@github.com";
    private const string DependabotEmail = "49699333+dependabot[bot]@users.noreply.github.com";

    /// <summary>"owner/name", with nothing in it that could change an address or a search.</summary>
    public static bool IsRepositoryName(string? name) => name is not null && RepositoryName().IsMatch(name);

    public static bool IsLogin(string? login) => login is not null && Login().IsMatch(login);

    /// <summary>The repository on GitHub that a remote points to; null when it is somewhere else.</summary>
    public static string? RepositoryOf(string? remote)
    {
        var match = GitHubRemote().Match(remote?.Trim() ?? string.Empty);
        return match.Success && IsRepositoryName(match.Groups[1].Value) ? match.Groups[1].Value : null;
    }

    /// <summary>A pull request of an answer; null for one the login can't see.</summary>
    public static PullRequest? Read(JsonElement node, string viewer)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty("number", out var number)
            || node.GetProperty("repository") is not { ValueKind: JsonValueKind.Object } repository
            || Text(repository, "nameWithOwner") is not { } name || !IsRepositoryName(name)
            || Text(node, "headRefOid") is not { } head)
        {
            return null;
        }

        var title = Text(node, "title") ?? string.Empty;
        var author = Object(node, "author");
        var commits = node.GetProperty("commits");
        var last = Nodes(commits).Select(n => Object(n, "commit")).LastOrDefault();
        var reviews = Object(node, "latestOpinionatedReviews") is { } list
            ? Nodes(list).Where(r => Text(r, "state") == "APPROVED").Select(r => (Login: Login(r), Commit: Object(r, "commit") is { } c ? Text(c, "oid") : null)).ToList() : [];
        var (checks, checksText, checksUrl) = ReadChecks(last, Text(node, "url") ?? string.Empty);
        var upgradesTo = ReadUpgrade(node, last);
        List<MergeMethod> methods = [];
        Add("squashMergeAllowed", MergeMethod.Squash);
        Add("mergeCommitAllowed", MergeMethod.Merge);
        Add("rebaseMergeAllowed", MergeMethod.Rebase);
        return new PullRequest
        {
            Repository = name,
            Number = number.GetInt32(),
            Title = title,
            Url = Text(node, "url") ?? string.Empty,
            Author = Login(node) ?? "ghost",
            Update = author is { } a && Text(a, "__typename") == "Bot" && Text(a, "login") is "dependabot" or "dependabot[bot]"
                && commits.GetProperty("totalCount").GetInt32() == 1 && last is { } commit && IsByDependabot(commit)
                ? ReadUpdate(title, Text(commit, "messageBody") ?? string.Empty) : null,
            UpgradesTo = upgradesTo,
            ChangesBuild = upgradesTo is not null && Files(node).Any(DotnetUpgradeMark.IsBuild),
            IsOpen = Text(node, "state") == "OPEN",
            IsDraft = Flag(node, "isDraft"),
            IsMine = Flag(node, "viewerDidAuthor"),
            CreatedAt = node.GetProperty("createdAt").GetDateTimeOffset(),
            Commits = commits.GetProperty("totalCount").GetInt32(),
            ChangedFiles = node.GetProperty("changedFiles").GetInt32(),
            Added = node.GetProperty("additions").GetInt32(),
            Removed = node.GetProperty("deletions").GetInt32(),
            HeadBranch = Text(node, "headRefName") ?? string.Empty,
            HeadCommit = head,
            BaseBranch = Text(node, "baseRefName") ?? string.Empty,
            DefaultBranch = Object(repository, "defaultBranchRef") is { } main ? Text(main, "name") : null,
            IsFromFork = Flag(node, "isCrossRepository"),
            MergeState = Text(node, "mergeStateStatus") ?? "UNKNOWN",
            HasConflicts = Text(node, "mergeable") == "CONFLICTING" || Text(node, "mergeStateStatus") == "DIRTY",
            UsesMergeQueue = Flag(node, "isMergeQueueEnabled"),
            ReviewDecision = Text(node, "reviewDecision"),
            ApprovedBy = [.. reviews.Select(r => r.Login).OfType<string>()],
            IsApprovedByMe = reviews.Any(r => r.Commit == head && string.Equals(r.Login, viewer, StringComparison.OrdinalIgnoreCase)),
            Checks = checks,
            ChecksText = checksText,
            ChecksUrl = checksUrl,
            CanWrite = Text(repository, "viewerPermission") is "ADMIN" or "MAINTAIN" or "WRITE",
            Methods = methods,
            DeletesBranchItself = Flag(repository, "deleteBranchOnMerge"),
            IsHeadProtected = Object(node, "headRef") is { } headRef && IsKeptByRule(headRef),
        };

        void Add(string property, MergeMethod method)
        {
            if (Flag(repository, property))
            {
                methods.Add(method);
            }
        }
    }

    private static string? ReadUpgrade(JsonElement node, JsonElement? commit) =>
        commit is { } c && node.GetProperty("commits").GetProperty("totalCount").GetInt32() == 1 && !Flag(node, "isCrossRepository")
        && Text(node, "headRefName") is { } head && Text(node, "baseRefName") is { } into && head.EndsWith("/" + into, StringComparison.Ordinal)
        && Files(node) is { Count: > 0 } files && files.Count == Object(node, "files")!.Value.GetProperty("totalCount").GetInt32() && files.All(DotnetUpgradeMark.IsUpgraded)
            ? DotnetUpgradeMark.Target(Text(c, "messageBody") ?? string.Empty) : null;

    private static List<string> Files(JsonElement node) => Object(node, "files") is { } files ? [.. Nodes(files).Select(f => Text(f, "path")).OfType<string>()] : [];

    // Anyone who can write to the repository can push to Dependabot's branch, and the author's name of a commit can be
    // anything. A colleague who redoes the commit keeps that name and signs it as themselves: only a commit that GitHub made
    // and signed is Dependabot's.
    private static bool IsByDependabot(JsonElement commit) =>
        Object(commit, "author") is { } author && Text(author, "email") == DependabotEmail
        && Object(commit, "committer") is { } committer && Text(committer, "email") == GitHubEmail
        && Object(commit, "signature") is { } signature && Flag(signature, "isValid") && Flag(signature, "wasSignedByGitHub");

    private static (PullRequestChecks State, string Text, string? Url) ReadChecks(JsonElement? commit, string page)
    {
        if (commit is not { } c || Object(c, "statusCheckRollup") is not { } rollup)
        {
            return (PullRequestChecks.None, string.Empty, null);
        }

        var state = Text(rollup, "state") switch
        {
            "SUCCESS" => PullRequestChecks.Passed,
            "FAILURE" or "ERROR" => PullRequestChecks.Failed,
            _ => PullRequestChecks.Running,
        };
        var (text, url) = Describe(rollup, state == PullRequestChecks.Failed);
        return (state, text, url ?? page + "/checks");
    }

    /// <summary>The names of the checks (only the failed ones, when some failed) and the page of the first one, where it ran.</summary>
    private static (string Text, string? Url) Describe(JsonElement rollup, bool failed)
    {
        var checks = Object(rollup, "contexts") is { } contexts ? Nodes(contexts).ToList() : [];
        if (failed)
        {
            checks = [.. checks.Where(IsFailedCheck)];
        }

        return (string.Join(", ", checks.Select(c => Text(c, "name") ?? Text(c, "context")).OfType<string>().Distinct()),
            checks.Select(c => Text(c, "detailsUrl") ?? Text(c, "targetUrl")).FirstOrDefault(u => u?.StartsWith("https://", StringComparison.OrdinalIgnoreCase) == true));
    }

    internal static bool IsFailedCheck(JsonElement check) =>
        Text(check, "conclusion") is "FAILURE" or "TIMED_OUT" or "CANCELLED" or "STARTUP_FAILURE" or "ACTION_REQUIRED" || Text(check, "state") is "FAILURE" or "ERROR";

    /// <summary>What Dependabot says it updates: names and jumps in the part of the commit for programs, versions in the text.</summary>
    public static PackageUpdate ReadUpdate(string title, string commitMessage)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(commitMessage);
        var packages = new Dictionary<string, UpdatedPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Bump().Matches(title + "\n" + commitMessage))
        {
            var (name, from, to) = (match.Groups["name"].Value, match.Groups["from"].Value, match.Groups["to"].Value.TrimEnd('.', ','));
            Add(new(name, from, to, Compare(from, to)));
        }

        foreach (var entry in Dependencies().Matches(commitMessage).Select(m => m.Value))
        {
            var name = DependencyName().Match(entry).Groups[1].Value.Trim('"', '\'');
            var version = DependencyVersion().Match(entry) is { Success: true } v ? v.Groups[1].Value.Trim('"', '\'') : null;
            var known = packages.GetValueOrDefault(name) ?? new(name, null, version, UpdateSize.Unknown);
            Add(known with
            {
                Size = UpdateType().Match(entry).Groups[1].Value switch
                {
                    "major" => UpdateSize.Major,
                    "minor" => UpdateSize.Minor,
                    "patch" => UpdateSize.Patch,
                    _ => known.Size,
                },
            });
        }

        return new([.. packages.Values.OrderByDescending(p => p.Size).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)]);

        // The same package can be there twice, from different versions in different projects: the biggest jump counts.
        void Add(UpdatedPackage package)
        {
            if (!packages.TryGetValue(package.Name, out var other) || package.Size >= other.Size)
            {
                packages[package.Name] = package;
            }
        }
    }

    private static UpdateSize Compare(string from, string to)
    {
        var (a, b) = (Numbers().Match(from), Numbers().Match(to));
        return !a.Success || !b.Success || !b.Groups[2].Success ? UpdateSize.Unknown
            : a.Groups[1].Value != b.Groups[1].Value ? UpdateSize.Major
            : a.Groups[2].Value != b.Groups[2].Value ? UpdateSize.Minor
            : UpdateSize.Patch;
    }

    private static string? Login(JsonElement node) => Object(node, "author") is { } author ? Text(author, "login") : null;

    internal static string? Text(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static bool Flag(JsonElement node, string name) => node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    internal static JsonElement? Object(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    internal static IEnumerable<JsonElement> Nodes(JsonElement connection) =>
        connection.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array
            ? nodes.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object) : [];

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]*/(?!\.{1,2}$)[A-Za-z0-9._-]+$")]
    private static partial Regex RepositoryName();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$")]
    private static partial Regex Login();

    [GeneratedRegex(@"^(?:https?://(?:[^@/]+@)?|ssh://(?:[^@/]+@)?|(?:[^@/]+@))(?:www\.|ssh\.)?github\.com(?::\d+)?[/:]([^/]+/[^/]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubRemote();

    // "Bump X from 1.0 to 1.1", "Bumps [X](https://...) from 1.0 to 1.1.", "Updates `X` from 1.0 to 1.1", "Updated [X](https://...) from 1.0 to 1.1."
    [GeneratedRegex(@"\b(?:bump|update)[sd]?[ \t]+(?:requirements?[ \t]+for[ \t]+)?[\[`]?(?<name>[^\s\[\]`()]+)[\]`]?(?:\([^)\s]*\))?[ \t]+(?:requirement[ \t]+)?from[ \t]+(?<from>\S+)[ \t]+to[ \t]+(?<to>\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex Bump();

    /// <summary>One entry of updated-dependencies, with its lines.</summary>
    [GeneratedRegex(@"^[ \t]*-[ \t]*dependency-name:.*(?:\r?\n[ \t]+[a-z-]+:.*)*", RegexOptions.Multiline)]
    private static partial Regex Dependencies();

    [GeneratedRegex(@"dependency-name:[ \t]*(\S+)")]
    private static partial Regex DependencyName();

    [GeneratedRegex(@"dependency-version:[ \t]*(\S+)")]
    private static partial Regex DependencyVersion();

    [GeneratedRegex(@"update-type:[ \t]*version-update:semver-(major|minor|patch)")]
    private static partial Regex UpdateType();

    [GeneratedRegex(@"^v?(\d+)(?:\.(\d+))?")]
    private static partial Regex Numbers();
}
