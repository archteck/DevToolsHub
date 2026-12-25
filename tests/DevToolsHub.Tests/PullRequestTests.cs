using System.Text.Json.Nodes;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>A GitHub of its own behind gh: pull requests that can be read, approved and merged, and everything that was asked.</summary>
internal sealed class FakeGitHub : IGitHubCli
{
    public const string Me = "marta";

    public Dictionary<string, JsonObject> PullRequests { get; } = [];

    public List<string> Asked { get; } = [];

    /// <summary>What was changed: "POST repos/shop/orders/pulls/1/reviews commit_id=... event=APPROVE".</summary>
    public List<string> Changes { get; } = [];

    public HashSet<string> Branches { get; } = [];

    /// <summary>The files of every pull request, when a test wants others.</summary>
    public List<string> Files { get; } = [];

    /// <summary>The names of the branches with a protection rule.</summary>
    public HashSet<string> Protected { get; } = [];

    /// <summary>A change that fails, and what gh writes then.</summary>
    public Func<string, GitResult?>? Refuse { get; set; }

    public Action<string>? After { get; set; }

    /// <summary>Between the last look at a branch and its deletion.</summary>
    public Action? BeforeDelete { get; set; }

    public GitResult? Answer { get; set; }

    public bool IsMissing { get; set; }

    /// <summary>What the check-up finds, by "shop/orders".</summary>
    public Dictionary<string, JsonObject> Repositories { get; } = [];

    public Dictionary<string, JsonArray> Refs { get; } = [];

    public JsonObject? Errors { get; set; }

    public JsonObject Add(string repository, int number, string title = "Search by author", string? dependabot = null, Action<JsonObject>? change = null)
    {
        var node = new JsonObject
        {
            ["number"] = number, ["title"] = title, ["url"] = $"https://github.com/{repository}/pull/{number}", ["state"] = "OPEN", ["isDraft"] = false,
            ["createdAt"] = "2026-12-20T10:00:00Z", ["additions"] = 1, ["deletions"] = 1, ["changedFiles"] = 2, ["viewerDidAuthor"] = false,
            ["headRefName"] = dependabot is null ? $"feature/{number}" : $"dependabot/nuget/{number}", ["headRefOid"] = $"c{number}", ["baseRefName"] = "main",
            ["isCrossRepository"] = false, ["mergeable"] = "MERGEABLE", ["mergeStateStatus"] = "CLEAN", ["isMergeQueueEnabled"] = false, ["reviewDecision"] = null,
            ["author"] = new JsonObject { ["__typename"] = dependabot is null ? "User" : "Bot", ["login"] = dependabot is null ? "rui" : "dependabot" },
            ["repository"] = new JsonObject
            {
                ["nameWithOwner"] = repository, ["viewerPermission"] = "WRITE", ["squashMergeAllowed"] = true, ["mergeCommitAllowed"] = true, ["rebaseMergeAllowed"] = false,
                ["deleteBranchOnMerge"] = false, ["defaultBranchRef"] = new JsonObject { ["name"] = "main" },
            },
            ["files"] = new JsonObject { ["totalCount"] = 1, ["nodes"] = new JsonArray(new JsonObject { ["path"] = "src/Shop/Cart.cs" }) },
            ["latestOpinionatedReviews"] = new JsonObject { ["nodes"] = new JsonArray() },
            ["commits"] = new JsonObject
            {
                ["totalCount"] = 1,
                ["nodes"] = new JsonArray(new JsonObject
                {
                    ["commit"] = new JsonObject
                    {
                        ["messageBody"] = dependabot ?? string.Empty,
                        ["author"] = new JsonObject { ["email"] = dependabot is null ? "rui@shop.test" : "49699333+dependabot[bot]@users.noreply.github.com" },
                        ["committer"] = new JsonObject { ["email"] = "noreply@github.com" },
                        ["signature"] = new JsonObject { ["isValid"] = true, ["wasSignedByGitHub"] = true },
                        ["statusCheckRollup"] = null,
                    },
                }),
            },
        };
        change?.Invoke(node);
        PullRequests[$"{repository}#{number}"] = node;
        Branches.Add($"{repository}:{node["headRefName"]}");
        return node;
    }

    public static string Metadata(string size, string name = "Serilog") =>
        $"Bumps {name}.\n\n---\nupdated-dependencies:\n- dependency-name: {name}\n  dependency-type: direct:production\n  update-type: version-update:semver-{size}\n...\n";

    /// <summary>A .NET upgrade as the app makes it.</summary>
    public JsonObject AddUpgrade(string repository, int number, Action<JsonObject>? change = null, params string[] files) => Add(repository, number, "Upgrade to .NET 12", change: p =>
    {
        (p["headRefName"], p["author"]!["login"]) = ("ABC-1/main", "ana");
        p["commits"]!["nodes"]![0]!["commit"]!["messageBody"] = "Projects and packages.\n\n" + DotnetUpgradeMark.Line("net12.0");
        files = files.Length > 0 ? files : ["src/Shop/Shop.csproj", "Directory.Packages.props", "global.json"];
        p["files"] = new JsonObject { ["totalCount"] = files.Length, ["nodes"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["path"] = f })]) };
        change?.Invoke(p);
    });

    public static JsonObject Checks(string state, string name = "Build", string url = "https://dev.azure.com/shop/1") => new()
    {
        ["state"] = state,
        ["contexts"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["__typename"] = "StatusContext", ["context"] = name, ["state"] = state, ["targetUrl"] = url }) },
    };

    public static void SetChecks(JsonObject pr, JsonObject? checks) => pr["commits"]!["nodes"]![0]!["commit"]!["statusCheckRollup"] = checks;

    public static JsonObject Page(JsonArray nodes) => new() { ["pageInfo"] = new JsonObject { ["hasNextPage"] = false, ["endCursor"] = null }, ["nodes"] = nodes };

    private static GitResult Ok(JsonNode node) => new(0, node.ToJsonString(), string.Empty);

    public static GitResult Http(int status, string message) => new(1, "{\"message\":\"x\"}", $"gh: {message} (HTTP {status})\n");

    public Task<GitResult?> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(IsMissing ? null : Answer ?? Run(arguments));
    }

    private GitResult Run(IReadOnlyList<string> arguments)
    {
        string? Field(string name) => arguments.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
        if (arguments[1] == "graphql")
        {
            var viewer = new JsonObject { ["login"] = Me, ["organizations"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["login"] = "shop" }) } };
            var data = new JsonObject { ["viewer"] = viewer };
            if (Field("seen") is { } seen)
            {
                var (repository, name) = (Field("repository")!["id:".Length..], Field("ref")!["refs/heads/".Length..]);
                BeforeDelete?.Invoke();
                var tip = (string?)PullRequests.Values.First(p => (string?)p["headRefName"] == name && (string?)p["repository"]!["nameWithOwner"] == repository)["headRefOid"];
                if (tip != seen)
                {
                    return new(1, """{"data":{"updateRefs":null},"errors":[{"message":"The ref is at another commit."}]}""", "gh: The ref is at another commit.");
                }

                var deletion = $"DELETE repos/{repository}/git/refs/heads/{name}";
                Changes.Add(deletion);
                if (Refuse?.Invoke(deletion) is { } no)
                {
                    return no;
                }

                Branches.Remove($"{repository}:{name}");
                After?.Invoke(deletion);
                return Ok(new JsonObject { ["data"] = new JsonObject { ["updateRefs"] = new JsonObject { ["clientMutationId"] = null } } });
            }

            if (Field("search") is { } search)
            {
                Asked.Add(search);
                var nodes = PullRequests.Values.Where(p => (string?)p["state"] == "OPEN" && (!search.Contains("app/dependabot", StringComparison.Ordinal) || ((string?)p["author"]!["login"] == "dependabot") != search.Contains("-author:app", StringComparison.Ordinal)))
                    .Select(p => (JsonNode?)p.DeepClone()).ToArray();
                data["search"] = new JsonObject { ["issueCount"] = nodes.Length, ["pageInfo"] = new JsonObject { ["hasNextPage"] = false, ["endCursor"] = null }, ["nodes"] = new JsonArray(nodes) };
            }
            else if (Field("number") is { } number)
            {
                data["repository"] = new JsonObject { ["pullRequest"] = PullRequests[$"{Field("owner")}/{Field("name")}#{number}"].DeepClone() };
            }
            else if (Field("branch") is { } used)
            {
                var ofRepository = PullRequests.Values.Where(p => (string?)p["repository"]!["nameWithOwner"] == $"{Field("owner")}/{Field("name")}").ToList();
                data["repository"] = new JsonObject
                {
                    ["id"] = $"id:{Field("owner")}/{Field("name")}",
                    ["into"] = new JsonObject { ["totalCount"] = ofRepository.Count(p => (string?)p["baseRefName"] == used) },
                    ["merged"] = new JsonObject { ["totalCount"] = ofRepository.Count(p => (string?)p["headRefName"] == used && (string?)p["state"] == "MERGED") },
                    ["ref"] = new JsonObject { ["branchProtectionRule"] = Protected.Contains(used) ? new JsonObject { ["id"] = "x" } : null, ["refUpdateRule"] = null, ["rules"] = new JsonObject { ["nodes"] = new JsonArray() } },
                };
            }
            else if (Field("login") is { } holder)
            {
                Asked.Add(holder);
                data["repositoryOwner"] = new JsonObject
                {
                    ["repositories"] = Page([.. Repositories.Where(r => r.Key.StartsWith(holder + "/", StringComparison.Ordinal)).Select(r => (JsonNode?)r.Value.DeepClone())]),
                };
            }
            else if (Field("query")!.Contains("refPrefix", StringComparison.Ordinal))
            {
                for (var i = 0; Field("o" + i) is { } owner; i++)
                {
                    var name = $"{owner}/{Field("n" + i)}";
                    Asked.Add("branches of " + name);
                    data["r" + i] = new JsonObject
                    {
                        ["nameWithOwner"] = name, ["defaultBranchRef"] = new JsonObject { ["name"] = "main" },
                        ["refs"] = Page(Refs.TryGetValue(name, out var refs) ? refs.DeepClone().AsArray() : []),
                    };
                }
            }
            else if (Field("o0") is not null)
            {
                for (var i = 0; Field("o" + i) is { } owner; i++)
                {
                    var checks = Field("n" + i) switch { "orders" => Checks("FAILURE"), "stock" => null, _ => Checks("SUCCESS") };
                    data["r" + i] = new JsonObject { ["ref"] = new JsonObject { ["target"] = new JsonObject { ["url"] = $"https://github.com/{owner}/commit", ["statusCheckRollup"] = checks } } };
                }
            }

            return Errors is null ? Ok(new JsonObject { ["data"] = data })
                : new(1, new JsonObject { ["data"] = data, ["errors"] = new JsonArray(Errors.DeepClone()) }.ToJsonString(), "gh: " + (string?)Errors["message"]);
        }

        if (arguments[1] != "-X")
        {
            Asked.Add(arguments[1]);
            var parts = arguments[1].Split('/');
            if (arguments[1].Contains("/files?", StringComparison.Ordinal))
            {
                return Files.Count > 0 ? Ok(new JsonArray([.. Files.Select(f => (JsonNode)new JsonObject { ["filename"] = f, ["status"] = "modified", ["additions"] = 1, ["deletions"] = 0, ["patch"] = "@@ -1 +1,2 @@\n a\n+b" })])) : Ok(new JsonArray(
                    new JsonObject { ["filename"] = "Cart.cs", ["status"] = "modified", ["additions"] = 1, ["deletions"] = 1, ["patch"] = "@@ -1,2 +1,2 @@\n a\n-b\n+c" },
                    new JsonObject { ["filename"] = "logo.png", ["status"] = "added", ["additions"] = 0, ["deletions"] = 0 }));
            }

            if (arguments[1].Contains("/git/ref/heads/", StringComparison.Ordinal))
            {
                var branch = Uri.UnescapeDataString(string.Join('/', parts[6..]));
                return Branches.Contains($"{parts[1]}/{parts[2]}:{branch}")
                    ? Ok(new JsonObject { ["object"] = new JsonObject { ["sha"] = (string?)PullRequests.Values.First(p => (string?)p["headRefName"] == branch && (string?)p["repository"]!["nameWithOwner"] == $"{parts[1]}/{parts[2]}")["headRefOid"] } })
                    : Http(404, "Not Found");
            }

            // pulls?state=open&per_page=5&base=main, or &head=shop:feature/1
            var filter = arguments[1].Split('&')[^1].Split('=');
            var branchOf = Uri.UnescapeDataString(filter[1]).Split(':')[^1];
            return Ok(new JsonArray([.. PullRequests.Values.Where(p => (string?)p["state"] == "OPEN" && (string?)p["repository"]!["nameWithOwner"] == $"{parts[1]}/{parts[2].Split('?')[0]}"
                && (string?)p[filter[0] == "base" ? "baseRefName" : "headRefName"] == branchOf).Select(p => (JsonNode)new JsonObject { ["number"] = (int)p["number"]! })]));
        }

        var change = string.Join(' ', arguments.Skip(2).Where(a => a != "-f"));
        Changes.Add(change);
        if (Refuse?.Invoke(change) is { } refused)
        {
            return refused;
        }

        var path = arguments[3].Split('/');
        if (arguments[3].EndsWith("/merge", StringComparison.Ordinal))
        {
            PullRequests[$"{path[1]}/{path[2]}#{path[4]}"]["state"] = "MERGED";
        }

        After?.Invoke(change);
        return Ok(new JsonObject());
    }
}

/// <summary>Pull requests: what is read, what is let through, and what is sent to GitHub.</summary>
public sealed class PullRequestTests
{
    private readonly FakeGitHub _github = new();
    private readonly List<TimeSpan> _waits = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task Wait(TimeSpan time, CancellationToken cancellationToken)
    {
        _waits.Add(time);
        return Task.CompletedTask;
    }

    private async Task<List<PullRequest>> ReadAsync(PullRequestList list = PullRequestList.WaitingForMe) =>
        [.. (await new PullRequestClient(_github).ListAsync(list, [], cancellationToken: Token)).Items];

    private async Task<PullRequest> ReadOneAsync() => Assert.Single(await ReadAsync());

    private Task<IReadOnlyList<PullRequestResult>> RunAsync(IEnumerable<PullRequest> items, bool merge = true, bool delete = true, MergeMethod method = MergeMethod.Squash) =>
        new PullRequestMerger(new PullRequestClient(_github), Wait).RunAsync(items, new MergePlan(true, merge, method, delete), cancellationToken: Token);

    // ------------------------------------------------------------ reading

    [Theory]
    [InlineData("https://github.com/shop/orders.git", "shop/orders")]
    [InlineData("git@github.com:shop/orders.git", "shop/orders")]
    [InlineData("ssh://git@github.com/shop/Orders.Api", "shop/Orders.Api")]
    [InlineData("https://marta@github.com/shop/orders/", "shop/orders")]
    [InlineData("https://dev.azure.com/shop/_git/orders", null)]
    [InlineData("https://github.com.evil.test/shop/orders", null)]
    [InlineData("", null)]
    public void The_repository_comes_from_the_origin(string remote, string? expected) => Assert.Equal(expected, PullRequestReader.RepositoryOf(remote));

    [Theory]
    [InlineData("Bump Serilog from 4.3.0 to 4.3.1", "patch", "Serilog 4.3.0 → 4.3.1", UpdateSize.Patch)]
    [InlineData("chore(deps): bump Serilog from 4.3.0 to 5.0.0 in /src", "major", "Serilog 4.3.0 → 5.0.0", UpdateSize.Major)]
    [InlineData("Bump Serilog from 4.3.0 to 4.4.0", null, "Serilog 4.3.0 → 4.4.0", UpdateSize.Minor)]
    [InlineData("Bump Serilog from 4.3.0 to 5.0.0", null, "Serilog 4.3.0 → 5.0.0", UpdateSize.Major)]
    [InlineData("Bump actions/checkout from 6 to 7", null, "actions/checkout 6 → 7", UpdateSize.Unknown)]
    [InlineData("Bump the all group with 3 updates", null, "", UpdateSize.Unknown)]
    public void An_update_has_a_name_and_a_size(string title, string? size, string expected, UpdateSize expectedSize)
    {
        var update = PullRequestReader.ReadUpdate(title, size is null ? string.Empty : FakeGitHub.Metadata(size));

        Assert.Equal((expected, expectedSize), (string.Join(", ", update.Packages), update.Size));
    }

    [Fact]
    public void A_group_says_every_package_with_its_versions_and_the_major_ones_first()
    {
        const string Message = """
            Bumps the all group with 4 updates: [Dapper](https://github.com/x/Dapper), [Serilog](https://github.com/x/serilog) and others.

            Updates `Dapper` from 2.1.66 to 2.1.72
            - [Release notes](https://github.com/x/Dapper/releases)

            Updated [Serilog](https://github.com/x/serilog) from 4.3.0 to 5.0.0.

            ---
            updated-dependencies:
            - dependency-name: Dapper
              dependency-version: 2.1.72
              dependency-type: direct:production
              update-type: version-update:semver-patch
              dependency-group: all
            - dependency-name: Serilog
              dependency-version: 5.0.0
              update-type: version-update:semver-major
            - dependency-name: "Swashbuckle.AspNetCore"
              dependency-version: 10.1.0
              update-type: version-update:semver-minor
            - dependency-name: Serilog
              dependency-version: 5.0.0
              update-type: version-update:semver-major
            ...
            """;

        var update = PullRequestReader.ReadUpdate("Bump the all group with 4 updates", Message);

        Assert.Equal(["Serilog 4.3.0 → 5.0.0", "Swashbuckle.AspNetCore 10.1.0", "Dapper 2.1.66 → 2.1.72"], update.Packages.Select(p => p.ToString()));
        Assert.Equal((UpdateSize.Major, 1), (update.Size, update.Majors));
        Assert.Equal(update.Packages, PullRequestReader.ReadUpdate("Bump the all group with 4 updates", Message.ReplaceLineEndings("\r\n")).Packages);
    }

    [Fact]
    public void A_group_is_as_big_as_its_biggest_update_and_unknown_when_one_does_not_say()
    {
        var both = FakeGitHub.Metadata("patch") + FakeGitHub.Metadata("major", "Dapper");
        var one = FakeGitHub.Metadata("patch") + "- dependency-name: Dapper\n";

        Assert.Equal(UpdateSize.Major, PullRequestReader.ReadUpdate("Bump the all group with 2 updates", both).Size);
        Assert.Equal(UpdateSize.Unknown, PullRequestReader.ReadUpdate("Bump the all group with 2 updates", one).Size);
    }

    [Fact]
    public async Task Only_a_single_signed_commit_of_Dependabot_counts_as_its_update()
    {
        const string Title = "Bump Serilog from 4.3.0 to 4.3.1";
        var metadata = FakeGitHub.Metadata("patch");
        _github.Add("shop/a", 1, Title, metadata);
        _github.Add("shop/b", 2, Title, metadata, p => p["commits"]!["totalCount"] = 2);
        _github.Add("shop/c", 3, Title, metadata, p => p["commits"]!["nodes"]![0]!["commit"]!["signature"] = null);
        _github.Add("shop/d", 4, Title, metadata, p => p["commits"]!["nodes"]![0]!["commit"]!["author"]!["email"] = "rui@shop.test");
        _github.Add("shop/e", 5, Title, metadata, p => p["author"]!["__typename"] = "User");

        Assert.Equal(["shop/a"], (await ReadAsync()).Where(p => p.Update is not null).Select(p => p.Repository));
    }

    /// <summary>A colleague sees what others opened without asking anyone for a review.</summary>
    [Fact]
    public async Task Everyone_s_need_no_reviewer_and_leave_Dependabot_and_the_rest_of_other_owners_out()
    {
        _github.Add("shop/orders", 1);
        _github.Add("shop/orders", 2, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"));

        var page = await new PullRequestClient(_github).ListAsync(PullRequestList.Everyone, ["club/site", "SHOP/orders"], cancellationToken: Token);

        Assert.Equal("is:pr is:open archived:false -author:app/dependabot user:marta user:shop repo:club/site sort:created-desc", Assert.Single(_github.Asked));
        Assert.Equal(["shop/orders#1"], page.Items.Select(p => p.Key));
    }

    [Fact]
    public async Task Dependabot_is_looked_for_in_your_repositories_and_in_your_organizations()
    {
        await new PullRequestClient(_github).ListAsync(PullRequestList.Dependabot, ["club/site"], cancellationToken: Token);

        Assert.Equal("is:pr is:open archived:false author:app/dependabot user:marta user:shop user:club sort:created-desc", Assert.Single(_github.Asked));
    }

    [Fact]
    public async Task The_check_that_failed_gives_its_name_and_the_page_where_it_ran()
    {
        FakeGitHub.SetChecks(_github.Add("shop/orders", 1), FakeGitHub.Checks("FAILURE"));
        var failed = await ReadOneAsync();
        Assert.Equal((PullRequestChecks.Failed, "Build", "https://dev.azure.com/shop/1"), (failed.Checks, failed.ChecksText, failed.ChecksUrl));

        FakeGitHub.SetChecks(_github.PullRequests["shop/orders#1"], FakeGitHub.Checks("SUCCESS", url: "file:///c:/x.exe"));
        Assert.Equal("https://github.com/shop/orders/pull/1/checks", (await ReadOneAsync()).ChecksUrl);
    }

    [Theory]
    [InlineData(4, "To get started with GitHub CLI, please run:  gh auth login", GitHubProblemKind.NotSignedIn)]
    [InlineData(1, "gh: Bad credentials (HTTP 401)", GitHubProblemKind.NotSignedIn)]
    [InlineData(1, "gh: You have exceeded a secondary rate limit. (HTTP 403)", GitHubProblemKind.RateLimited)]
    [InlineData(1, "error connecting to api.github.com", GitHubProblemKind.NoAnswer)]
    [InlineData(1, "gh: Not Found (HTTP 404)", GitHubProblemKind.Refused)]
    public void What_gh_says_is_told_apart(int exitCode, string error, GitHubProblemKind expected) =>
        Assert.Equal(expected, GitHubProblem.Of(new GitResult(exitCode, string.Empty, error)).Kind);

    [Fact]
    public void Gh_never_asks_anything_and_sends_no_usage_data()
    {
        var environment = GitHubCli.StartInfo(["api"]).Environment;

        Assert.Equal(("1", "0"), (environment["GH_PROMPT_DISABLED"], environment["GH_TELEMETRY"]));
        Assert.False(environment.ContainsKey("GH_DEBUG"));
    }

    [Theory]
    [InlineData("qld", true)]
    [InlineData("PRD", true)]
    [InlineData("pre-prod", true)]
    [InlineData("qa2", true)]
    [InlineData("prod-pt", true)]
    [InlineData("prod/pt", true)]
    [InlineData("qa/lisboa", true)]
    [InlineData("main/v2", true)]
    [InlineData("hotfix/login", false)]
    [InlineData("env/customer", true)]
    [InlineData("release-3", true)]
    [InlineData("v2.x", true)]
    [InlineData("ABC-123/qa", false)]
    [InlineData("dependabot/nuget/test/xunit-3.0", false)]
    [InlineData("feature/search", false)]
    public void Branches_of_environments_and_versions_stay_by_their_names(string name, bool stays) => Assert.Equal(stays, PullRequestRules.IsLongLived(name));

    [Fact]
    public void No_environment_that_an_upgrade_knows_can_be_deleted() =>
        Assert.All(PullRequestRules.Environments, e => Assert.NotNull(PullRequestRules.WhyNotDeleteBranch(new PullRequest { Repository = "shop/a", Number = 1, Title = "x", Url = "x", HeadCommit = "c", HeadBranch = e, BaseBranch = "other" })));

    [Fact]
    public async Task One_that_goes_into_another_branch_than_the_one_seen_is_left()
    {
        _github.Add("shop/a", 1);
        _github.Add("shop/a", 2, change: p => p["baseRefName"] = "feature/1");
        _github.After = c =>
        {
            if (c.Contains("pulls/1/merge", StringComparison.Ordinal))
            {
                _github.PullRequests["shop/a#2"]["baseRefName"] = "main";
            }
        };

        var results = await RunAsync(await ReadAsync());

        Assert.Equal([PullRequestOutcome.Merged, PullRequestOutcome.Skipped], results.Select(r => r.Outcome));
        Assert.Equal("it goes into main now, and you saw it going into feature/1", results[1].Text);
        Assert.DoesNotContain(_github.Changes, c => c.Contains("pulls/2/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_branch_of_a_merged_one_stays_when_pull_requests_went_into_it()
    {
        _github.Add("shop/orders", 7, change: p => p["headRefName"] = "customers");
        _github.Add("shop/orders", 3, change: p => (p["state"], p["baseRefName"]) = ("MERGED", "customers"));

        var result = Assert.Single(await RunAsync(await ReadAsync()));

        Assert.Equal((PullRequestOutcome.Merged, "merged, branch kept: pull requests went into it, so it looks like a branch that stays"), (result.Outcome, result.Text));
        Assert.DoesNotContain(_github.Changes, c => c.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_push_just_before_the_deletion_keeps_the_branch()
    {
        _github.Add("shop/orders", 7);
        _github.BeforeDelete = () => _github.PullRequests["shop/orders#7"]["headRefOid"] = "pushed";

        var result = Assert.Single(await RunAsync(await ReadAsync()));

        Assert.Equal((PullRequestOutcome.Merged, "merged, branch kept: new commits arrived just before it was deleted"), (result.Outcome, result.Text));
        Assert.Contains("shop/orders:feature/7", _github.Branches);
    }

    [Theory]
    [InlineData("rui@shop.test", true)]
    [InlineData("rui@shop.test", false)]
    [InlineData("noreply@github.com", false)]
    public async Task A_commit_of_Dependabot_that_somebody_redid_has_to_be_read(string committer, bool isByGitHub)
    {
        _github.Add("shop/orders", 1, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"), p =>
        {
            var commit = p["commits"]!["nodes"]![0]!["commit"]!;
            commit["committer"]!["email"] = committer;
            commit["signature"]!["wasSignedByGitHub"] = isByGitHub;
        });
        var pr = await ReadOneAsync();
        Assert.Null(pr.Update);
        Assert.False(PullRequestRules.IsEasy(pr));
    }

    [Theory]
    [InlineData("qa", true, "merge")]
    [InlineData("qa", false, "squash")]
    [InlineData("test-login", true, "squash")]
    public async Task Between_environments_it_is_a_merge_commit(string branch, bool isAllowed, string method)
    {
        _github.Add("shop/orders", 1, change: p => (p["headRefName"], p["repository"]!["mergeCommitAllowed"]) = (branch, isAllowed));
        var pr = await ReadOneAsync();
        var run = new PullRequestRunViewModel([new PullRequestRow(pr, "1 day", false, false, () => { })], new PullRequestMerger(new PullRequestClient(_github), Wait), TestHost.Memory().Notifier, MergeMethod.Squash, false, _ => { });
        Assert.Equal(method == "merge", run.MethodNote.StartsWith("qa into main always gets a merge commit", StringComparison.Ordinal));
        await RunAsync([pr]);
        Assert.Contains($"PUT repos/shop/orders/pulls/1/merge sha=c1 merge_method={method}", _github.Changes);
    }

    [Theory]
    [InlineData("qa", false, true)]
    [InlineData("qa", true, false)]
    [InlineData("feature/1", false, false)]
    public async Task An_environment_that_GitHub_would_delete_is_not_merged(string branch, bool isProtected, bool stops)
    {
        _github.Add("shop/orders", 1, change: p =>
        {
            (p["headRefName"], p["repository"]!["deleteBranchOnMerge"]) = (branch, true);
            p["headRef"] = new JsonObject { ["branchProtectionRule"] = isProtected ? new JsonObject { ["id"] = "x" } : null };
        });
        var result = Assert.Single(await RunAsync(await ReadAsync()));
        Assert.Equal(stops ? PullRequestOutcome.Skipped : PullRequestOutcome.Merged, result.Outcome);
        Assert.Equal(stops, result.Text.StartsWith("GitHub would delete qa after the merge", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ approving and merging

    [Fact]
    public async Task Approving_and_merging_name_the_commit_that_was_seen()
    {
        _github.Add("shop/orders", 7);

        var result = Assert.Single(await RunAsync(await ReadAsync()));

        Assert.Equal((PullRequestOutcome.Merged, "merged, branch deleted"), (result.Outcome, result.Text));
        Assert.Equal(
        [
            "POST repos/shop/orders/pulls/7/reviews commit_id=c7 event=APPROVE",
            "PUT repos/shop/orders/pulls/7/merge sha=c7 merge_method=squash",
            "DELETE repos/shop/orders/git/refs/heads/feature/7",
        ], _github.Changes);
    }

    [Fact]
    public async Task Only_approving_merges_nothing_and_merging_later_does_not_approve_again()
    {
        var node = _github.Add("shop/orders", 7);
        Assert.Equal(PullRequestOutcome.Approved, Assert.Single(await RunAsync(await ReadAsync(), merge: false)).Outcome);
        Assert.Single(_github.Changes);

        node["latestOpinionatedReviews"]!["nodes"] = JsonNode.Parse("""[{"state":"APPROVED","author":{"login":"Marta"},"commit":{"oid":"c7"}}]""");
        _github.Changes.Clear();
        await RunAsync(await ReadAsync(), delete: false);

        Assert.Equal(["PUT repos/shop/orders/pulls/7/merge sha=c7 merge_method=squash"], _github.Changes);
    }

    [Fact]
    public async Task No_checks_or_checks_that_fail_do_not_stop_a_merge_that_GitHub_allows()
    {
        _github.Add("shop/a", 1);
        FakeGitHub.SetChecks(_github.Add("shop/b", 2, change: p => p["mergeStateStatus"] = "UNSTABLE"), FakeGitHub.Checks("FAILURE"));

        Assert.All(await RunAsync(await ReadAsync()), r => Assert.Equal(PullRequestOutcome.Merged, r.Outcome));
    }

    [Fact]
    public async Task Nothing_is_sent_when_it_changed_after_it_was_seen()
    {
        var pushed = _github.Add("shop/a", 1);
        var broken = _github.Add("shop/b", 2);
        var touched = _github.Add("shop/c", 3, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"));
        var seen = await ReadAsync();
        pushed["headRefOid"] = "other";
        FakeGitHub.SetChecks(broken, FakeGitHub.Checks("FAILURE"));
        touched["commits"]!["totalCount"] = 2;

        Assert.Equal(["new commits arrived after you saw it", "a check failed after you saw it", "it isn't only Dependabot's any more"], (await RunAsync(seen)).Select(r => r.Text));
        Assert.Empty(_github.Changes);
    }

    /// <summary>GitHub's API lets an administrator merge what the rules block: the app doesn't.</summary>
    [Fact]
    public async Task What_the_rules_of_the_repository_block_is_not_merged()
    {
        _github.Add("shop/a", 1, change: p =>
        {
            p["mergeStateStatus"] = "BLOCKED";
            p["repository"]!["viewerPermission"] = "ADMIN";
        });

        var result = Assert.Single(await RunAsync(await ReadAsync()));

        Assert.Equal(PullRequestOutcome.Skipped, result.Outcome);
        Assert.StartsWith("approved, not merged: the rules of the repository block it", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_github.Changes, c => c.Contains("/merge", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_approval_that_unblocks_it_is_waited_for()
    {
        var node = _github.Add("shop/a", 1, change: p => p["mergeStateStatus"] = "BLOCKED");
        var seen = await ReadAsync();
        _github.After = c =>
        {
            if (c.Contains("APPROVE", StringComparison.Ordinal))
            {
                node["mergeStateStatus"] = "CLEAN";
            }
        };

        Assert.Equal(PullRequestOutcome.Merged, Assert.Single(await RunAsync(seen)).Outcome);
    }

    [Fact]
    public async Task One_that_needs_somebody_else_too_stays_approved_and_the_others_go_on()
    {
        _github.Add("shop/a", 1, change: p => (p["mergeStateStatus"], p["reviewDecision"]) = ("BLOCKED", "REVIEW_REQUIRED"));
        _github.Add("shop/b", 2);

        var results = await RunAsync(await ReadAsync());

        Assert.Equal([PullRequestOutcome.Waiting, PullRequestOutcome.Merged], results.Select(r => r.Outcome));
        Assert.Equal("approved by you, waiting for a review by someone else", results[0].Text);
        Assert.Contains(_github.Changes, c => c.Contains("shop/a/pulls/1/reviews", StringComparison.Ordinal));
        Assert.DoesNotContain(_github.Changes, c => c.Contains("shop/a/pulls/1/merge", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_merge_without_the_review_approves_nothing()
    {
        _github.Add("shop/a", 1, change: p => (p["mergeStateStatus"], p["reviewDecision"]) = ("BLOCKED", "REVIEW_REQUIRED"));
        _github.Add("shop/b", 2);

        var results = await new PullRequestMerger(new PullRequestClient(_github), Wait).RunAsync(await ReadAsync(), new MergePlan(false, true, MergeMethod.Squash, false), cancellationToken: Token);

        Assert.Equal([PullRequestOutcome.Skipped, PullRequestOutcome.Merged], results.Select(r => r.Outcome));
        Assert.DoesNotContain(_github.Changes, c => c.Contains("APPROVE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_that_fails_does_not_stop_the_others()
    {
        _github.Add("shop/a", 1);
        _github.Add("shop/a", 2);
        _github.Add("shop/b", 3);
        _github.Refuse = c => c.Contains("shop/a/pulls/1/merge", StringComparison.Ordinal) ? FakeGitHub.Http(405, "Pull Request is not mergeable") : null;

        var results = await RunAsync(await ReadAsync());

        // One of each repository first, so GitHub has time to work out the others of the same one.
        Assert.Equal(["shop/a#1", "shop/b#3", "shop/a#2"], results.Select(r => r.PullRequest.Key));
        Assert.Equal([PullRequestOutcome.Skipped, PullRequestOutcome.Merged, PullRequestOutcome.Merged], results.Select(r => r.Outcome));
        Assert.Equal("approved, not merged: Pull Request is not mergeable", results[0].Text);
    }

    [Fact]
    public async Task Without_a_login_or_a_network_the_others_are_not_tried()
    {
        _github.Add("shop/a", 1);
        _github.Add("shop/b", 2);
        var seen = await ReadAsync();
        _github.Answer = new GitResult(4, string.Empty, "gh auth login");

        var results = await RunAsync(seen);

        Assert.Equal([PullRequestOutcome.Skipped, PullRequestOutcome.NotDone], results.Select(r => r.Outcome));
    }

    [Fact]
    public async Task Asked_to_slow_down_it_waits_a_minute_and_goes_on()
    {
        _github.Add("shop/a", 1);
        var refused = 0;
        _github.Refuse = _ => refused++ == 0 ? FakeGitHub.Http(403, "You have exceeded a secondary rate limit") : null;

        Assert.Equal(PullRequestOutcome.Merged, Assert.Single(await RunAsync(await ReadAsync())).Outcome);
        Assert.Contains(_waits, w => w > TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_merge_without_an_answer_is_looked_up_and_never_sent_again()
    {
        var node = _github.Add("shop/a", 1);
        _github.Refuse = c =>
        {
            if (!c.Contains("/merge", StringComparison.Ordinal))
            {
                return null;
            }

            node["state"] = "MERGED";
            return new GitResult(-1, string.Empty, "GitHub didn't answer in 60 s.");
        };

        Assert.Equal(PullRequestOutcome.Merged, Assert.Single(await RunAsync(await ReadAsync())).Outcome);
        Assert.Single(_github.Changes, c => c.Contains("/merge", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Where_the_way_to_merge_is_off_the_repository_gets_one_it_allows()
    {
        _github.Add("shop/a", 1, change: p => p["repository"]!["squashMergeAllowed"] = false);

        await RunAsync(await ReadAsync(), method: MergeMethod.Squash);

        Assert.Contains(_github.Changes, c => c.EndsWith("merge_method=merge", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ branches

    [Theory]
    [InlineData("develop")]
    [InlineData("release/2.4")]
    [InlineData("release-2.4")]
    [InlineData("staging")]
    [InlineData("main")]
    public async Task A_branch_that_stays_is_never_deleted(string branch)
    {
        _github.Add("shop/a", 1, change: p => p["headRefName"] = branch);

        Assert.Contains("branch kept", Assert.Single(await RunAsync(await ReadAsync())).Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_github.Changes, c => c.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_branch_with_another_pull_request_into_it_or_with_newer_commits_stays()
    {
        _github.Add("shop/a", 1);
        _github.Add("shop/a", 2, change: p => p["baseRefName"] = "feature/1");
        var pushed = _github.Add("shop/b", 3);
        var seen = (await ReadAsync()).Where(p => p.Number != 2).ToList();
        _github.After = c =>
        {
            if (c.Contains("shop/b/pulls/3/merge", StringComparison.Ordinal))
            {
                pushed["headRefOid"] = "later";
            }
        };

        Assert.Equal(["merged, branch kept: another pull request goes into it", "merged, branch kept: it has commits that weren't merged"], (await RunAsync(seen)).Select(r => r.Text));
    }

    [Fact]
    public async Task The_branch_stays_when_asked_to_and_when_it_is_in_a_fork()
    {
        _github.Add("shop/a", 1);
        await RunAsync(await ReadAsync(), delete: false);
        _github.Add("shop/b", 2, change: p => p["isCrossRepository"] = true);
        await RunAsync(await ReadAsync());

        Assert.DoesNotContain(_github.Changes, c => c.StartsWith("DELETE", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ the tool

    private PullRequestsViewModel Tool(TimeProvider? time = null) => new(TestHost.Memory(), _github, new FakeGit(), time, Wait);

    private void AddUpdates()
    {
        _github.Add("shop/a", 1, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"));
        _github.Add("marta/b", 2, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"));
        FakeGitHub.SetChecks(_github.Add("shop/c", 3, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch")), FakeGitHub.Checks("FAILURE"));
        _github.Add("shop/a", 4, "Bump the all group with 2 updates", FakeGitHub.Metadata("major", "Dapper") + "- dependency-name: Polly\n  update-type: version-update:semver-minor\n");
        _github.Add("shop/b", 5, "Bump the all group with 2 updates", FakeGitHub.Metadata("minor", "Dapper") + "- dependency-name: Polly\n  update-type: version-update:semver-minor\n");
    }

    [Fact]
    public Task The_same_update_is_one_line_and_only_the_easy_ones_are_picked() => SingleThread.RunAsync(async () =>
    {
        AddUpdates();
        using var tool = Tool();
        await tool.StartAsync();

        // The same package in three repositories is one line; each group of packages is its repository's own.
        var group = Assert.IsType<PullRequestGroup>(tool.Items[0]);
        var rows = tool.Items.Skip(1).Cast<PullRequestRow>().ToList();
        Assert.Equal(("Serilog 4.3.0 → 4.3.1", null), (group.Title, group.IsPicked));
        Assert.Equal([("shop/b", "minor · 2 packages", true), ("shop/a", "1 major of 2", false)], rows.Select(r => (r.Title, r.ReadText, r.IsPicked)));
        Assert.Equal((3, null), (tool.Picked.Count, tool.IsAllPicked));

        group.IsPicked = true;
        Assert.Equal("Approve or merge 4...", tool.ReviewText);
        group.IsExpanded = true;
        Assert.Equal(6, tool.Items.Count);

        // One click takes the major ones too, and another one drops them all.
        tool.IsAllPicked = true;
        Assert.Equal((5, true), (tool.Picked.Count, tool.IsAllPicked));
        tool.IsAllPicked = false;
        Assert.False(tool.HasPicked);
        tool.PickSoundCommand.Execute(null);
        Assert.Equal(["marta/b", "shop/a", "shop/a", "shop/b"], tool.Picked.Select(r => r.PullRequest.Repository).Order());
    });

    [Fact]
    public Task What_a_filter_hides_is_not_merged() => SingleThread.RunAsync(async () =>
    {
        AddUpdates();
        using var tool = Tool();
        await tool.StartAsync();
        Assert.Equal(["Every owner (5)", "marta, yours (1)", "shop (4)"], tool.Owners.Select(o => o.Text));

        tool.SelectedOwner = tool.Owners[1];
        tool.ReviewPickedCommand.Execute(null);

        Assert.Equal(["marta/b #2"], tool.Run!.Rows.Select(r => r.Title));
        Assert.Empty(_github.Changes);
    });

    [Fact]
    public Task After_the_merge_the_builds_that_failed_come_first_and_what_is_not_known_says_so() => SingleThread.RunAsync(async () =>
    {
        foreach (var (repository, number) in new[] { ("shop/web", 1), ("shop/stock", 2), ("shop/orders", 3) })
        {
            _github.Add(repository, number, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"));
        }

        using var tool = Tool();
        await tool.StartAsync();
        tool.ReviewPickedCommand.Execute(null);
        Assert.Equal("Approve and merge 3", tool.Run!.GoText);
        (tool.Run.IsApproving, tool.Run.IsMerging) = (false, false);
        Assert.False(tool.Run.GoCommand.CanExecute(null));
        tool.Run.IsApproving = true;
        Assert.Equal("Approve 3", tool.Run.GoText);
        tool.Run.IsMerging = true;
        await tool.Run.GoCommand.ExecuteAsync(null);

        Assert.True(tool.Run.IsFinished);
        Assert.Equal(["✗ failed", "can't tell", "✓ passed"], tool.Builds.Select(b => b.StateText));
        Assert.Equal("https://dev.azure.com/shop/1", tool.Builds[0].Build.Url);

        await tool.CloseRunCommand.ExecuteAsync(null);
        Assert.Empty(tool.Items);
        Assert.True(tool.HasMerged);
    });

    [Fact]
    public Task Any_other_pull_request_is_picked_once_its_files_were_read_and_again_after_new_commits() => SingleThread.RunAsync(async () =>
    {
        var node = _github.Add("shop/orders", 1);
        using var tool = Tool();
        tool.SelectedList = "Waiting for my review";
        await tool.StartAsync();
        var row = Assert.IsType<PullRequestRow>(Assert.Single(tool.Items));
        Assert.False(row.CanPick);

        tool.Selected = row;
        Assert.Equal(["Cart.cs", "logo.png"], tool.Files.Select(f => f.File.File.Path));
        Assert.Equal(3, tool.Files[0].File.Patch.Lines.Count);
        Assert.False(row.CanPick);
        tool.SelectedFile = tool.Files[1];
        Assert.True(row.CanPick);

        await tool.LoadAsync();
        Assert.True(Assert.IsType<PullRequestRow>(tool.Items[0]).IsRead);
        node["headRefOid"] = "later";
        await tool.LoadAsync();
        Assert.Equal((false, "new commits"), (((PullRequestRow)tool.Items[0]).CanPick, ((PullRequestRow)tool.Items[0]).ReadText));
    });

    [Fact]
    public async Task Only_a_pull_request_that_is_nothing_but_the_upgrade_is_taken_for_one()
    {
        _github.AddUpgrade("shop/a", 1);
        _github.AddUpgrade("shop/b", 2, null, "azure-pipelines.yml", "src/Shop/Dockerfile", "Shop.csproj");
        _github.AddUpgrade("shop/c", 3, p => p["commits"]!["totalCount"] = 2);
        _github.AddUpgrade("shop/d", 4, p => p["isCrossRepository"] = true);
        _github.AddUpgrade("shop/e", 5, null, "Shop.csproj", "Cart.cs");
        _github.AddUpgrade("shop/f", 6, p => p["files"]!["totalCount"] = 101);
        _github.AddUpgrade("shop/g", 7, p => p["headRefName"] = "feature/7");
        _github.AddUpgrade("shop/h", 8, p => p["commits"]!["nodes"]![0]!["commit"]!["messageBody"] = DotnetUpgradeMark.Line("net12.0") + "\nand more");

        Assert.Equal([("shop/a", "net12.0", false), ("shop/b", "net12.0", true)], (await ReadAsync()).Where(p => p.UpgradesTo is not null).Select(p => (p.Repository, p.UpgradesTo!, p.ChangesBuild)));
    }

    [Fact]
    public Task The_upgrades_of_the_app_are_picked_at_once_and_the_question_says_who_opened_them() => SingleThread.RunAsync(async () =>
    {
        _github.AddUpgrade("shop/a", 1);
        _github.AddUpgrade("shop/b", 2, p => p["author"]!["login"] = "rui", "Dockerfile", "Shop.csproj");
        var pushed = _github.AddUpgrade("shop/c", 3);
        _github.Add("shop/orders", 4);
        using var tool = Tool();
        tool.SelectedList = "Everyone's, except Dependabot's";
        await tool.StartAsync();
        Assert.False(tool.HasPicked);

        tool.PickUpgradesCommand.Execute(null);
        tool.ReviewPickedCommand.Execute(null);
        Assert.Contains("3 .NET upgrades you didn't read, opened by ana (2), rui (1) · 1 of them changes a pipeline or a Dockerfile", tool.Run!.Warnings, StringComparison.Ordinal);

        // Deleting is only for who asks for it.
        Assert.False(tool.Run.DeleteBranch);
        tool.Run.DeleteBranch = true;
        pushed["headRefOid"] = "later";
        await tool.Run.GoCommand.ExecuteAsync(null);
        Assert.Equal(["merged, branch deleted", "merged, branch deleted", "new commits arrived after you saw it"], tool.Run.Rows.Select(r => r.ResultText));
    });

    [Fact]
    public Task Without_gh_or_its_login_the_tool_says_what_to_do() => SingleThread.RunAsync(async () =>
    {
        _github.IsMissing = true;
        using var tool = Tool();
        await tool.StartAsync();
        Assert.Equal((true, "Install the GitHub CLI"), (tool.NeedsSetup, tool.SetupTitle));

        (_github.IsMissing, _github.Answer) = (false, new GitResult(4, string.Empty, "gh auth login"));
        await tool.LoadAsync();
        Assert.Equal((true, "gh auth login"), (tool.NeedsSetup, tool.SetupCommand));

        _github.Answer = null;
        await tool.LoadAsync();
        Assert.False(tool.NeedsSetup);
    });
}
