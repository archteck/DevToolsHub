using System.Text.Json.Nodes;
using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>The tables of the GitHub tools: their order, their filters and the files by folder.</summary>
public sealed class HubV250Tests
{
    private readonly FakeGitHub _github = new();

    private PullRequestsViewModel Tool(IToolHost? host = null) => new(host ?? TestHost.Memory(), _github, new FakeGit(), null, (_, _) => Task.CompletedTask);

    private static IEnumerable<string> Titles(PullRequestsViewModel tool) => tool.Items.Select(i => i is PullRequestGroup g ? g.Title : ((PullRequestRow)i).Title);

    [Fact]
    public void A_title_orders_then_turns_then_goes_back()
    {
        var filled = 0;
        var sort = new TableSort(() => filled++);
        string[] rows = ["b", "C", "a"];
        string Order() => string.Concat(sort.Order(rows, (r, column) => column == "name" ? r : null));

        Assert.Equal(("bCa", null), (Order(), sort.Text));
        sort.Toggle("name", false);
        Assert.Equal(("abC", "name"), (Order(), sort.Text));
        sort.Toggle("name", false);
        Assert.Equal(("Cba", "name desc"), (Order(), sort.Text));
        sort.Toggle("name", false);
        Assert.Equal(("bCa", null, 3), (Order(), sort.Text, filled));

        sort.Toggle("name", true);
        Assert.Equal("name desc", sort.Text);
        sort.Restore("gone desc");
        Assert.Equal(("bCa", 4), (Order(), filled));
    }

    [Fact]
    public Task The_date_orders_the_pull_requests_and_the_choice_is_remembered() => SingleThread.RunAsync(async () =>
    {
        _github.Add("shop/a", 1, "Middle", change: p => p["createdAt"] = "2026-12-10T10:00:00Z");
        _github.Add("shop/b", 2, "Oldest", change: p => p["createdAt"] = "2026-10-01T10:00:00Z");
        _github.Add("shop/c", 3, "Newest", change: p => p["createdAt"] = "2026-12-20T10:00:00Z");
        var host = TestHost.Memory();
        using (var tool = Tool(host))
        {
            tool.SelectedList = PullRequestsViewModel.Lists[1];
            await tool.StartAsync();
            Assert.Equal(["Oldest", "Middle", "Newest"], Titles(tool));
            tool.Sort.Toggle("opened", true);
            Assert.Equal(["Newest", "Middle", "Oldest"], Titles(tool));
        }

        using var again = Tool(host);
        await again.StartAsync();
        Assert.Equal(["Newest", "Middle", "Oldest"], Titles(again));
    });

    [Fact]
    public Task A_group_keeps_its_pull_requests_together_whatever_the_order() => SingleThread.RunAsync(async () =>
    {
        void On(JsonObject pr, string day) => pr["createdAt"] = $"2026-12-{day}T10:00:00Z";
        _github.Add("shop/a", 1, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"), p => On(p, "05"));
        _github.Add("shop/b", 2, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"), p => On(p, "20"));
        _github.Add("shop/c", 3, "Bump Dapper from 2.1.0 to 2.1.1", FakeGitHub.Metadata("patch", "Dapper"), p => On(p, "10"));
        using var tool = Tool();
        await tool.StartAsync();
        tool.Items.OfType<PullRequestGroup>().Single().IsExpanded = true;

        tool.Sort.Toggle("opened", true);
        Assert.Equal(["Serilog 4.3.0 → 4.3.1", "shop/b", "shop/a", "shop/c"], Titles(tool));
        tool.Sort.Toggle("opened", true);
        Assert.Equal(["Serilog 4.3.0 → 4.3.1", "shop/a", "shop/b", "shop/c"], Titles(tool));
        Assert.Equal(3, tool.Picked.Count);
    });

    [Fact]
    public Task A_state_shows_only_its_own_and_what_it_hides_is_not_merged() => SingleThread.RunAsync(async () =>
    {
        _github.Add("shop/a", 1, "Bump Serilog from 4.3.0 to 4.3.1", FakeGitHub.Metadata("patch"));
        _github.Add("shop/b", 2, "Bump Dapper from 2.1.0 to 2.1.1", FakeGitHub.Metadata("patch", "Dapper"), p => p["reviewDecision"] = "REVIEW_REQUIRED");
        _github.Add("shop/c", 3, "Bump Polly from 8.0.0 to 8.0.1", FakeGitHub.Metadata("patch", "Polly"), p => FakeGitHub.SetChecks(p, FakeGitHub.Checks("FAILURE")));
        _github.Add("shop/d", 4, "Bump NUnit from 4.0.0 to 4.0.1", FakeGitHub.Metadata("patch", "NUnit"), p => p["mergeable"] = "CONFLICTING");
        using var tool = Tool();
        await tool.StartAsync();
        Assert.Equal(["Every state (4)", "Ready to merge (1)", "Needs a review (1)", "Checks failed (1)", "Checks running (0)", "Can't be merged now (1)"], tool.States.Select(s => s.Text));
        Assert.Equal(2, tool.Picked.Count);

        foreach (var (key, repository) in new[] { ("ready", "shop/a"), ("review", "shop/b"), ("failed", "shop/c"), ("blocked", "shop/d") })
        {
            tool.SelectedState = tool.States.Single(s => s.Key == key);
            Assert.Equal([repository], Titles(tool));
            Assert.All(tool.Picked, r => Assert.Equal(repository, r.PullRequest.Repository));
        }

        tool.SelectedState = tool.States.Single(s => s.Key == "running");
        Assert.Equal((true, false), (tool.ShowsNoMatch, tool.HasPicked));

        // Sent here from an alert, everything it is about shows.
        await tool.ShowAsync(new ToolTarget(PullRequestsViewModel.ToolId, string.Empty, "Dapper"));
        Assert.Equal(["shop/b"], Titles(tool));
    });

    [Fact]
    public void Files_come_by_folder_and_folders_with_nothing_else_come_together()
    {
        string[] paths = ["README.md", "src/Shop/Web/Cart.cs", "src/Shop/Web/Pages/Home.razor", "tests/Shop.Tests/CartTests.cs", "src/Shop/App.cs"];

        Assert.Equal(
        [
            ("src/Shop", 0, -1), ("Web", 1, -1), ("Pages", 2, -1), ("Home.razor", 3, 2), ("Cart.cs", 2, 1), ("App.cs", 1, 4),
            ("tests/Shop.Tests", 0, -1), ("CartTests.cs", 1, 3), ("README.md", 0, 0),
        ], FileTree.Build(paths).Select(l => (l.Name, l.Depth, l.Index)));
        Assert.Equal("src/Shop/Web/Pages", FileTree.Build(paths)[2].Path);
        Assert.Empty(FileTree.Build([]));
    }

    [Fact]
    public Task Closing_a_folder_reads_nothing_and_every_file_still_has_to_be_read() => SingleThread.RunAsync(async () =>
    {
        _github.Files.AddRange(["README.md", "src/Cart.cs", "src/Pages/Home.razor"]);
        _github.Add("shop/a", 1);
        using var tool = Tool();
        tool.SelectedList = PullRequestsViewModel.Lists[1];
        await tool.StartAsync();
        var row = (PullRequestRow)tool.Items.Single();
        tool.Selected = row;
        Assert.Equal(["src", "Pages", "Home.razor", "Cart.cs", "README.md"], tool.FileLines.Select(l => l.Name));
        Assert.Equal("src/Pages/Home.razor", tool.SelectedFile!.File.File.Path);

        // With the keyboard: on a folder, the file on screen stays.
        var src = Assert.IsType<PullRequestFolderRow>(tool.FileLines[0]);
        tool.SelectedLine = src;
        Assert.Equal(("1/2", "Home.razor"), (src.CountText, tool.SelectedFile.Name));
        tool.FoldCommand.Execute(null);
        Assert.Equal(["src", "README.md"], tool.FileLines.Select(l => l.Name));
        Assert.Same(src, tool.SelectedLine);

        tool.SelectedLine = tool.FileLines[^1];
        Assert.Equal((false, "2 of 3 files read"), (row.IsRead, tool.FilesText));
        src.IsExpanded = true;
        tool.SelectedLine = tool.FileLines.Single(l => l.Name == "Cart.cs");
        Assert.Equal((true, true), (row.IsRead, src.IsRead));
    });

    [Fact]
    public Task Merged_branches_are_ordered_and_filtered_by_state() => SingleThread.RunAsync(async () =>
    {
        foreach (var (name, number, into, tip, day) in new[] { ("shop/b", 1, "main", "c1", "01"), ("shop/a", 2, "qa", "c2", "09"), ("shop/c", 3, "main", "later", "05") })
        {
            _github.Repositories[name] = Repository(name);
            _github.Refs[name] = [Merged(number, into, tip, day)];
        }

        var host = TestHost.Memory();
        using var tool = new RepositoryCheckupViewModel(host, _github, new FakeGit(), null, (_, _) => Task.CompletedTask);
        await tool.StartAsync();
        var branches = tool.Branches;
        IEnumerable<string> Repositories() => branches.Items.Select(r => r.Repository);
        Assert.Equal(["shop/b", "shop/c", "shop/a"], Repositories());

        branches.Sort.Toggle("merged", true);
        Assert.Equal(["shop/a", "shop/c", "shop/b"], Repositories());
        branches.Sort.Toggle("repository", false);
        Assert.Equal(["shop/a", "shop/b", "shop/c"], Repositories());
        branches.Sort.Toggle("state", false);
        Assert.Equal(["shop/b", "shop/a", "shop/c"], Repositories());

        Assert.Equal(["Every state (3)", "Merged (1)", "Not in the main branch (1)", "New commits (1)"], branches.States.Select(s => s.Text));
        branches.IsAllPicked = true;
        Assert.Single(branches.Picked);
        branches.SelectedState = branches.States[2];
        Assert.Equal(["shop/a"], Repositories());
        Assert.Empty(branches.Picked);

        // Each list keeps its own order.
        using var again = new RepositoryCheckupViewModel(host, _github, new FakeGit(), null, (_, _) => Task.CompletedTask);
        Assert.Equal(("state", null), (again.Branches.Sort.Text, again.Builds.Sort.Text));
    });

    private static JsonObject Repository(string name) => new()
    {
        ["nameWithOwner"] = name, ["url"] = "https://github.com/" + name, ["pushedAt"] = "2026-12-20T10:00:00Z", ["viewerPermission"] = "ADMIN", ["hasVulnerabilityAlertsEnabled"] = true,
        ["languages"] = new JsonObject { ["nodes"] = new JsonArray() }, ["yml"] = null, ["yaml"] = null, ["vulnerabilityAlerts"] = FakeGitHub.Page([]),
        ["defaultBranchRef"] = new JsonObject
        {
            ["name"] = "main",
            ["target"] = new JsonObject
            {
                ["oid"] = "m1", ["url"] = "https://github.com/x", ["messageHeadline"] = "Count", ["committedDate"] = "2026-12-20T10:00:00Z",
                ["author"] = new JsonObject { ["name"] = "Rui", ["user"] = null }, ["statusCheckRollup"] = null,
            },
        },
    };

    private static JsonObject Merged(int number, string into, string tip, string day) => new()
    {
        ["name"] = $"feature/{number}", ["target"] = new JsonObject { ["oid"] = tip }, ["branchProtectionRule"] = null, ["refUpdateRule"] = null,
        ["rules"] = new JsonObject { ["nodes"] = new JsonArray() }, ["open"] = new JsonObject { ["totalCount"] = 0 },
        ["merged"] = new JsonObject
        {
            ["totalCount"] = 1,
            ["nodes"] = new JsonArray(new JsonObject
            {
                ["number"] = number, ["title"] = "Search", ["url"] = "https://github.com/x", ["mergedAt"] = $"2026-12-{day}T10:00:00Z", ["createdAt"] = "2026-11-09T10:00:00Z",
                ["headRefName"] = $"feature/{number}", ["headRefOid"] = $"c{number}", ["baseRefName"] = into, ["isCrossRepository"] = false, ["author"] = new JsonObject { ["login"] = "rui" },
            }),
        },
    };
}
