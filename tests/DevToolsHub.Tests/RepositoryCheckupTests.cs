using System.Text.Json;
using System.Text.Json.Nodes;
using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>Repository check-up: what counts as known, what is offered, and which branches may go.</summary>
public sealed class RepositoryCheckupTests
{
    private readonly FakeGitHub _github = new();
    private readonly List<TimeSpan> _waits = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task Wait(TimeSpan time, CancellationToken cancellationToken)
    {
        _waits.Add(time);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------ what GitHub answers

    private JsonObject AddRepository(string name, string? checks = "SUCCESS", bool hasFile = true, string permission = "ADMIN", bool areAlertsOn = true, params JsonNode[] alerts)
    {
        var node = new JsonObject
        {
            ["nameWithOwner"] = name, ["url"] = "https://github.com/" + name, ["pushedAt"] = "2026-12-20T10:00:00Z", ["viewerPermission"] = permission,
            ["hasVulnerabilityAlertsEnabled"] = areAlertsOn, ["languages"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["name"] = "C#" }) },
            ["yml"] = hasFile ? new JsonObject { ["__typename"] = "Blob" } : null, ["yaml"] = null,
            ["defaultBranchRef"] = new JsonObject
            {
                ["name"] = "main",
                ["target"] = new JsonObject
                {
                    ["oid"] = "m1", ["url"] = $"https://github.com/{name}/commit/m1", ["messageHeadline"] = "Count the cart", ["committedDate"] = "2026-12-20T10:00:00Z",
                    ["author"] = new JsonObject { ["name"] = "Rui", ["user"] = null }, ["statusCheckRollup"] = checks is null ? null : FakeGitHub.Checks(checks),
                },
            },
            ["vulnerabilityAlerts"] = FakeGitHub.Page([.. alerts]),
        };
        _github.Repositories[name] = node;
        return node;
    }

    private static JsonObject Alert(int number, string package, string severity, string? fixedIn, int? pullRequest = null) => new()
    {
        ["number"] = number, ["createdAt"] = "2026-12-01T10:00:00Z", ["vulnerableManifestPath"] = "src/Shop.csproj", ["vulnerableRequirements"] = "= 1.0.0", ["dependencyScope"] = "RUNTIME",
        ["securityAdvisory"] = new JsonObject { ["summary"] = $"{package} can be stopped", ["permalink"] = "https://github.com/advisories/GHSA-1" },
        ["securityVulnerability"] = new JsonObject
        {
            ["severity"] = severity, ["firstPatchedVersion"] = fixedIn is null ? null : new JsonObject { ["identifier"] = fixedIn },
            ["package"] = new JsonObject { ["name"] = package, ["ecosystem"] = "NUGET" },
        },
        ["dependabotUpdate"] = pullRequest is null ? null : new JsonObject { ["pullRequest"] = new JsonObject { ["number"] = pullRequest, ["state"] = "OPEN" } },
    };

    /// <summary>A branch whose pull request was merged, and the pull request itself for when it is looked at again.</summary>
    private JsonObject AddMerged(string repository, int number, string? branch = null, string? tip = null, Action<JsonObject>? change = null)
    {
        branch ??= $"feature/{number}";
        _github.Add(repository, number, change: p => (p["state"], p["headRefName"], p["headRefOid"]) = ("MERGED", branch, tip ?? $"c{number}"));
        var node = new JsonObject
        {
            ["name"] = branch, ["target"] = new JsonObject { ["oid"] = tip ?? $"c{number}" }, ["branchProtectionRule"] = null, ["refUpdateRule"] = null,
            ["rules"] = new JsonObject { ["nodes"] = new JsonArray() }, ["open"] = new JsonObject { ["totalCount"] = 0 },
            ["merged"] = new JsonObject
            {
                ["totalCount"] = 1,
                ["nodes"] = new JsonArray(new JsonObject
                {
                    ["number"] = number, ["title"] = "Search by author", ["url"] = $"https://github.com/{repository}/pull/{number}", ["mergedAt"] = "2026-12-10T10:00:00Z",
                    ["createdAt"] = "2026-12-09T10:00:00Z", ["headRefName"] = branch, ["headRefOid"] = $"c{number}", ["baseRefName"] = "main", ["isCrossRepository"] = false,
                    ["author"] = new JsonObject { ["login"] = "rui" },
                }),
            },
        };
        change?.Invoke(node);
        if (!_github.Refs.TryGetValue(repository, out var refs))
        {
            _github.Refs[repository] = refs = [];
        }

        refs.Add((JsonNode)node);
        return node;
    }

    private async Task<List<MergedBranch>> BranchesAsync(string repository = "shop/a") =>
        [.. (await new RepositoryCheckupClient(_github).BranchesAsync([repository], cancellationToken: Token)).Branches];

    private Task<IReadOnlyList<CleanResult>> CleanAsync(IEnumerable<MergedBranch> branches, CancellationToken token) =>
        new BranchCleaner(new PullRequestClient(_github), Wait).RunAsync(branches, cancellationToken: token);

    private static RepositoryState Read(JsonObject node) => CheckupReader.Read(JsonSerializer.SerializeToElement(node))!;

    // ------------------------------------------------------------ reading

    [Theory]
    [InlineData("ADMIN", true, false, AlertAccess.Read)]
    [InlineData("WRITE", false, false, AlertAccess.Off)]
    [InlineData("READ", true, false, AlertAccess.Hidden)]
    [InlineData("READ", false, false, AlertAccess.Hidden)]
    [InlineData("ADMIN", true, true, AlertAccess.Hidden)]
    public void No_alerts_only_means_none_when_GitHub_shows_them(string permission, bool isOn, bool isRefused, AlertAccess expected)
    {
        var node = AddRepository("shop/a", permission: permission, areAlertsOn: isOn);
        if (isRefused)
        {
            node["vulnerabilityAlerts"] = null;
        }

        Assert.Equal((expected, 0), (Read(node).AlertAccess, Read(node).Alerts.Count));
    }

    [Fact]
    public void The_main_branch_says_who_which_and_how_each_check_went()
    {
        var node = AddRepository("shop/a", "FAILURE");
        node["defaultBranchRef"]!["target"]!["statusCheckRollup"]!["contexts"]!["nodes"] = new JsonArray(
            new JsonObject { ["__typename"] = "CheckRun", ["name"] = "Lint", ["status"] = "COMPLETED", ["conclusion"] = "SUCCESS", ["detailsUrl"] = "https://ci.test/1" },
            new JsonObject { ["__typename"] = "CheckRun", ["name"] = "Pack", ["status"] = "IN_PROGRESS", ["conclusion"] = null, ["detailsUrl"] = null },
            new JsonObject { ["__typename"] = "StatusContext", ["context"] = "Tests", ["state"] = "FAILURE", ["targetUrl"] = "https://ci.test/2" });

        var main = Read(node).Main!;

        Assert.Equal(("main", "Rui", "Count the cart", BuildState.Failed), (main.Name, main.Author, main.Title, main.Build.State));
        Assert.Equal([("Lint", BuildState.Passed), ("Pack", BuildState.Running), ("Tests", BuildState.Failed)], main.Checks.Select(c => (c.Name, c.State)).OrderBy(c => c.Name));
    }

    [Fact]
    public async Task Alerts_that_may_not_be_seen_are_no_error_and_anything_else_is_said()
    {
        AddRepository("shop/a");
        _github.Errors = new JsonObject { ["message"] = "Resource not accessible", ["path"] = new JsonArray("repositoryOwner", "repositories", "nodes", 0, "vulnerabilityAlerts") };
        var page = await new RepositoryCheckupClient(_github).ReadAsync(cancellationToken: Token);
        Assert.Equal((1, null, null), (page.Repositories.Count, page.Warning, page.Problem));

        _github.Errors = new JsonObject { ["message"] = "Resource protected by organization SAML enforcement", ["path"] = new JsonArray("repositoryOwner") };
        page = await new RepositoryCheckupClient(_github).ReadAsync(cancellationToken: Token);
        Assert.Equal((1, "Resource protected by organization SAML enforcement"), (page.Repositories.Count, page.Warning));
    }

    // ------------------------------------------------------------ alerts

    private static SecurityAlert Seen(string repository, string? fixedIn, AlertSeverity severity = AlertSeverity.High, int? fix = null, string package = "Dapper") =>
        new(repository, 1, "NUGET", package, severity, "x", null, "= 1.0.0", fixedIn, "a.csproj", false, default, fix);

    private async Task<IReadOnlyList<PullRequest>> UpdatesAsync() => (await new PullRequestClient(_github).ListAsync(PullRequestList.Dependabot, [], cancellationToken: Token)).Items;

    [Fact]
    public async Task An_ordinary_update_that_reaches_the_fixed_version_solves_the_alert()
    {
        _github.Add("shop/a", 1, "Bump Dapper from 1.0.0 to 2.1.0", FakeGitHub.Metadata("major", "Dapper"));
        _github.Add("shop/b", 2, "Bump Dapper from 1.0.0 to 2.0.9", FakeGitHub.Metadata("major", "Dapper"));

        var package = Assert.Single(SecurityAlerts.Group([Seen("shop/a", "2.1.0"), Seen("shop/b", "2.1.0"), Seen("shop/c", "2.1.0", fix: 9)], await UpdatesAsync()));

        // The second one stops short, and GitHub itself linked the third.
        Assert.Equal([1, null, 9], package.Repositories.Select(r => r.Fix?.Number));
    }

    [Fact]
    public void Several_alerts_need_the_version_that_solves_them_all_and_none_when_one_has_none()
    {
        var groups = SecurityAlerts.Group(
        [
            Seen("shop/a", "2.9.0", AlertSeverity.Low), Seen("shop/a", "2.10.0"), Seen("shop/b", "2.9.0", fix: 5), Seen("shop/b", null),
            Seen("shop/c", "1.0.0", AlertSeverity.Critical, package: "Polly"),
        ], []);

        Assert.Equal([("Polly", AlertSeverity.Critical), ("Dapper", AlertSeverity.High)], groups.Select(g => (g.Name, g.Severity)));
        Assert.Equal([("2.10.0", null), (null, null)], groups[1].Repositories.Select(r => (r.FixedIn, (int?)r.Fix?.Number)));
    }

    [Theory]
    [InlineData("2.10.0", "2.9.0", 1)]
    [InlineData("2.1", "2.1.0", 0)]
    [InlineData("v5", "5.0.1", -1)]
    [InlineData("3.0.0-beta.2", "3.0.0", -1)]
    [InlineData("3.0.0+abc-1", "3.0.0", 0)]
    public void Versions_compare_by_their_numbers(string a, string b, int expected) => Assert.Equal(expected, Math.Sign(SecurityAlerts.Compare(a, b)));

    // ------------------------------------------------------------ branches

    [Fact]
    public async Task Branches_that_are_protected_in_use_or_that_stay_are_not_offered()
    {
        AddMerged("shop/a", 1);
        AddMerged("shop/a", 2, "develop");
        AddMerged("shop/a", 3, "release/2.0");
        AddMerged("shop/a", 4, change: b => b["branchProtectionRule"] = new JsonObject { ["id"] = "x" });
        AddMerged("shop/a", 5, change: b => b["refUpdateRule"] = new JsonObject { ["allowsDeletions"] = false });
        AddMerged("shop/a", 6, change: b => b["rules"]!["nodes"] = new JsonArray(new JsonObject { ["type"] = "DELETION" }));
        AddMerged("shop/a", 7, change: b => b["open"]!["totalCount"] = 1);
        AddMerged("shop/a", 8, change: b => b["merged"]!["nodes"] = new JsonArray());
        AddMerged("shop/a", 9, change: b => b["merged"]!["nodes"]![0]!["isCrossRepository"] = true);
        AddMerged("shop/a", 10, tip: "later");
        AddMerged("shop/a", 11, change: b => b["merged"]!["totalCount"] = 2);
        AddMerged("shop/a", 12, "qld");

        Assert.Equal([("feature/1", false), ("feature/10", true)], (await BranchesAsync()).Select(b => (b.PullRequest.HeadBranch, b.HasNewCommits)));
    }

    [Fact]
    public async Task A_new_branch_with_the_name_of_one_that_was_merged_and_deleted_is_not_offered()
    {
        static void Last(JsonObject branch, string? type) => branch["merged"]!["nodes"]![0]!["timelineItems"] =
            new JsonObject { ["nodes"] = type is null ? new JsonArray() : new JsonArray(new JsonObject { ["__typename"] = type }) };

        AddMerged("shop/a", 1, change: b => Last(b, null));
        AddMerged("shop/a", 2, tip: "later", change: b => Last(b, null));
        AddMerged("shop/a", 3, tip: "another", change: b => Last(b, "HeadRefDeletedEvent"));
        AddMerged("shop/a", 4, change: b => Last(b, "HeadRefDeletedEvent"));
        AddMerged("shop/a", 5, change: b => Last(b, "HeadRefRestoredEvent"));

        Assert.Equal([("feature/1", false), ("feature/2", true), ("feature/5", false)], (await BranchesAsync()).Select(b => (b.PullRequest.HeadBranch, b.HasNewCommits)));
        Assert.Contains("timelineItems(last: 1, itemTypes: [HEAD_REF_DELETED_EVENT, HEAD_REF_RESTORED_EVENT])", CheckupReader.BranchesQuery(1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_branch_is_looked_at_again_just_before_and_the_changed_ones_stay()
    {
        AddMerged("shop/a", 1);
        AddMerged("shop/a", 2);
        AddMerged("shop/a", 3);
        AddMerged("shop/a", 4);
        AddMerged("shop/a", 5, tip: "later");
        AddMerged("shop/a", 6);
        var seen = await BranchesAsync();
        _github.PullRequests["shop/a#2"]["headRefOid"] = "pushed";
        _github.Add("shop/a", 20, change: p => p["baseRefName"] = "feature/3");
        _github.Add("shop/a", 21, change: p => p["headRefName"] = "feature/4");
        _github.PullRequests["shop/a#21"]["headRefOid"] = "c4";
        _github.Branches.Remove("shop/a:feature/6");

        var results = await CleanAsync(seen, Token);

        Assert.Equal(
        [
            "deleted", "it has commits that weren't merged", "another pull request goes into it", "another pull request comes from it", "it has commits that weren't merged", "deleted",
        ], results.Select(r => r.Text));
        Assert.Equal(["DELETE repos/shop/a/git/refs/heads/feature/1"], _github.Changes);
    }

    [Fact]
    public async Task Whatever_its_name_a_branch_that_people_use_stays()
    {
        foreach (var number in Enumerable.Range(1, 4))
        {
            AddMerged("shop/a", number);
        }

        var seen = await BranchesAsync();
        _github.Add("shop/a", 20, change: p => (p["state"], p["baseRefName"]) = ("CLOSED", "feature/1"));
        _github.Add("shop/a", 21, change: p => (p["state"], p["headRefName"], p["headRefOid"]) = ("MERGED", "feature/2", "c2"));
        _github.Protected.Add("feature/3");

        var results = await CleanAsync(seen, Token);

        Assert.Equal(["pull requests went into it, so it looks like a branch that stays", "it was merged more than once, so it looks like a branch that stays", "a rule of the repository protects it", "deleted"], results.Select(r => r.Text));
        Assert.Equal(["DELETE repos/shop/a/git/refs/heads/feature/4"], _github.Changes);
    }

    [Fact]
    public async Task Without_the_whole_answer_about_a_branch_it_stays()
    {
        AddMerged("shop/a", 1);
        var seen = await BranchesAsync();
        _github.Errors = new JsonObject { ["message"] = "Something went wrong" };

        Assert.Equal((CleanOutcome.Kept, "Something went wrong"), (await CleanAsync(seen, Token)).Select(r => (r.Outcome, r.Text)).Single());
        Assert.Empty(_github.Changes);
    }

    [Fact]
    public async Task One_that_GitHub_refuses_does_not_stop_the_others_and_a_lost_login_does()
    {
        AddMerged("shop/a", 1);
        AddMerged("shop/a", 2);
        AddMerged("shop/a", 3);
        var seen = await BranchesAsync();
        _github.Refuse = c => c.EndsWith("/1", StringComparison.Ordinal) ? FakeGitHub.Http(422, "Repository rule violations found") : c.EndsWith("/2", StringComparison.Ordinal) ? FakeGitHub.Http(401, "Bad credentials") : null;

        var results = await CleanAsync(seen, Token);

        Assert.Equal([CleanOutcome.Kept, CleanOutcome.Kept, CleanOutcome.NotDone], results.Select(r => r.Outcome));
        Assert.Contains("rule", results[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, _github.Changes.Count);
    }

    [Fact]
    public async Task Asked_to_slow_down_it_waits_a_minute_and_stopping_leaves_the_rest()
    {
        AddMerged("shop/a", 1);
        AddMerged("shop/a", 2);
        var seen = await BranchesAsync();
        using var stop = new CancellationTokenSource();
        _github.Refuse = _ => _github.Changes.Count == 1 ? FakeGitHub.Http(403, "You have exceeded a secondary rate limit") : null;
        _github.After = _ => stop.Cancel();

        var results = await CleanAsync(seen, stop.Token);

        Assert.Equal([CleanOutcome.Deleted, CleanOutcome.NotDone], results.Select(r => r.Outcome));
        Assert.Equal([1, 65], _waits.Select(w => w.TotalSeconds));
    }

    // ------------------------------------------------------------ the tool

    private RepositoryCheckupViewModel Tool(IToolHost? host = null) => new(host ?? TestHost.Memory(), _github, new FakeGit(), null, Wait);

    [Fact]
    public Task Each_tab_has_its_count_and_what_the_lists_leave_out_is_said() => SingleThread.RunAsync(async () =>
    {
        AddRepository("marta/b", "FAILURE", hasFile: false);
        AddRepository("shop/a", alerts: [Alert(1, "Dapper", "HIGH", "2.1.0"), Alert(2, "Polly", "LOW", null)]);
        AddRepository("shop/c", null, areAlertsOn: false);
        AddRepository("shop/d", "PENDING", permission: "READ");
        AddMerged("shop/a", 1);
        AddMerged("shop/d", 2);
        using var tool = Tool();
        await tool.StartAsync();

        Assert.Equal([("Security alerts", "2"), ("Failing builds", "1"), ("Without Dependabot", "1"), ("Merged branches", "1")], tool.Tabs.Select(t => (t.Title, t.CountText)));
        Assert.Equal((false, null, "4 repositories of yours and of 1 organization · signed in as marta"), (tool.IsBusy, tool.Warning, tool.Summary));
        Assert.Equal("1 repository has Dependabot alerts turned off. GitHub doesn't show you the alerts of 1 repository. They may have some that aren't here.", tool.Alerts.Note);
        Assert.Equal(["2.1.0", "none yet"], tool.Alerts.Items.Select(r => r.FixText));
        Assert.Equal(["marta/b"], tool.Builds.Items.Select(r => r.Repository));
        Assert.Equal(["Failed (1)", "Running (1)", "Passed (1)", "No checks (1)", "Everything (4)"], tool.Builds.Choices.Select(c => c.Text));

        // Branches are only asked of the repositories where they could be deleted.
        Assert.DoesNotContain("branches of shop/d", _github.Asked);

        tool.SelectedOwner = tool.Owners.Single(o => o.Login == "marta");
        Assert.Empty(tool.Alerts.Items);
        Assert.False(tool.Alerts.HasNote);
        Assert.Empty(tool.Branches.Items);
        Assert.Equal("2", tool.Alerts.CountText);
    });

    [Fact]
    public Task Only_the_picked_branches_on_the_list_are_deleted_and_only_after_the_question() => SingleThread.RunAsync(async () =>
    {
        AddRepository("shop/a");
        AddRepository("marta/b");
        AddMerged("shop/a", 1);
        AddMerged("shop/a", 2, tip: "later");
        AddMerged("shop/a", 3);
        AddMerged("marta/b", 4);
        using var tool = Tool();
        await tool.StartAsync();
        Assert.Equal((0, false), (tool.Branches.Picked.Count, tool.Branches.IsAllPicked));
        tool.Branches.IsAllPicked = true;
        Assert.Equal((3, true), (tool.Branches.Picked.Count, tool.Branches.IsAllPicked));

        tool.SelectedTab = tool.Branches;
        tool.SelectedOwner = tool.Owners.Single(o => o.Login == "shop");
        tool.Branches.Items.Single(r => r.Name == "feature/3").IsPicked = false;
        Assert.Equal(("Delete 1 branch...", null), (tool.Branches.DeleteText, tool.Branches.IsAllPicked));

        tool.AskToDeleteCommand.Execute(null);
        Assert.True(tool.Run!.IsAsking);
        Assert.Empty(_github.Changes);

        await tool.Run.GoCommand.ExecuteAsync(null);
        Assert.Equal((true, "1 deleted"), (tool.Run.IsFinished, tool.Run.ProgressText));
        Assert.Equal(["DELETE repos/shop/a/git/refs/heads/feature/1"], _github.Changes);

        tool.CloseRunCommand.Execute(null);
        Assert.Equal((null, "3"), (tool.Run, tool.Branches.CountText));
        Assert.Equal(["feature/2", "feature/3"], tool.Branches.Items.Select(r => r.Name).Order());
    });

    [Fact]
    public Task One_that_only_went_into_qa_says_so_and_is_picked_by_hand() => SingleThread.RunAsync(async () =>
    {
        void Into(JsonObject branch, string into) => branch["merged"]!["nodes"]![0]!["baseRefName"] = into;
        AddRepository("shop/a");
        AddMerged("shop/a", 1);
        AddMerged("shop/a", 2, change: b => Into(b, "qa"));
        AddMerged("shop/a", 3, "ABC-123/qa", "c3", b => Into(b, "qa"));
        using var tool = Tool();
        await tool.StartAsync();

        tool.Branches.IsAllPicked = true;
        Assert.Equal(["ABC-123/qa", "feature/1"], tool.Branches.Picked.Select(r => r.Name).Order(StringComparer.Ordinal));
        Assert.True(tool.Branches.IsAllPicked);
        var row = tool.Branches.Items.Single(r => r.Name == "feature/2");
        Assert.Equal(("only in qa", true), (row.StateText, row.CanPick));
        row.IsPicked = true;
        Assert.Equal(3, tool.Branches.Picked.Count);
    });

    [Fact]
    public Task Without_an_answer_no_list_says_that_all_is_well() => SingleThread.RunAsync(async () =>
    {
        _github.Answer = FakeGitHub.Http(502, "Bad Gateway");
        using var tool = Tool();
        await tool.StartAsync();

        Assert.True(tool.HasWarning);
        Assert.All(tool.Tabs, t => Assert.Equal("GitHub didn't give this list. Refresh to ask again.", t.EmptyText));

        _github.IsMissing = true;
        await tool.LoadAsync();
        Assert.True(tool.NeedsSetup);
    });

    [Fact]
    public Task A_package_of_an_alert_opens_where_every_use_of_it_is() => SingleThread.RunAsync(async () =>
    {
        var action = Alert(4, "actions/cache", "HIGH", "4.0.0");
        action["securityVulnerability"]!["package"]!["ecosystem"] = "ACTIONS";
        AddRepository("shop/a", alerts: [Alert(1, "Dapper", "HIGH", "2.1.0"), Alert(2, "Dapper", "LOW", "3.0.1"), Alert(3, "Polly", "LOW", null), action]);
        using var tool = Tool(TestHost.Answering(out _, out var opened));
        await tool.StartAsync();
        foreach (var row in tool.Alerts.Items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList())
        {
            tool.Alerts.Selected = row;
            Assert.Equal(row.Name != "actions/cache", row.IsNuGet);
            await tool.Alerts.ShowUsesCommand.ExecuteAsync(null);
        }

        Assert.Equal([("Dapper", "2.1.0, 3.0.1"), ("Polly", null)], opened.Targets.Select(t => (t.Item!, t.Part)));
        Assert.All(opened.Targets, t => Assert.Equal(WhoUsesViewModel.ToolId, t.ToolId));
    });

    [Fact]
    public Task The_pull_requests_of_an_alert_open_in_their_own_tool() => SingleThread.RunAsync(async () =>
    {
        AddRepository("shop/a", alerts: Alert(1, "Dapper", "HIGH", "2.1.0"));
        AddRepository("shop/b");
        _github.Add("shop/a", 1, "Bump Dapper from 1.0.0 to 2.1.0", FakeGitHub.Metadata("major", "Dapper"));
        _github.Add("shop/b", 2, "Bump Polly from 1.0.0 to 2.1.0", FakeGitHub.Metadata("major", "Polly"));
        using var tool = Tool(TestHost.Answering(out _, out var opened));
        await tool.StartAsync();
        tool.Alerts.Selected = tool.Alerts.Items.Single();
        Assert.Equal("Show the pull request", tool.Alerts.Selected.ShowFixesText);

        await tool.Alerts.ShowFixesCommand.ExecuteAsync(null);
        var target = Assert.Single(opened.Targets);
        Assert.Equal(PullRequestsViewModel.ToolId, target.ToolId);

        using var other = new PullRequestsViewModel(TestHost.Memory(), _github, new FakeGit(), null, Wait);
        await other.ShowAsync(target);
        await other.StartAsync();
        Assert.Equal("shop/a", Assert.IsType<PullRequestRow>(Assert.Single(other.Items)).Title);
    });
}
