using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DevToolsHub.Abstractions;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Tests.Packages;

namespace DevToolsHub.Tests;

/// <summary>Who uses a package: what the files of a branch say, which versions are solved, and what nobody can tell.</summary>
public sealed class PackageFinderTests
{
    private const string Lock = """
        { "version": 1, "dependencies": { "net8.0": {
          "Contoso.Http": { "type": "Direct", "requested": "[2.*, )", "resolved": "2.4.1", "dependencies": { "Contoso.Json": "3.1.0" } },
          "Contoso.Json": { "type": "Transitive", "resolved": "3.1.0" },
          "shop.core": { "type": "Project" } } } }
        """;

    private readonly GitHub _github = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Project(string items) => $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    {items}\n  </ItemGroup>\n</Project>";

    private static string Uses(string id, string? version = null) => $"<PackageReference Include=\"{id}\"{(version is null ? string.Empty : $" Version=\"{version}\"")} />";

    private static RemotePackages Read(params (string Path, string? Text)[] files) => RemotePackages.Read([.. files.Select(f => new RemoteFile(f.Path, GitHub.IdOf(f.Path + f.Text), f.Text))], false);

    private static IEnumerable<string> Versions(RemotePackages packages, string id = "Contoso.Json") => packages.Find(id).Select(u => $"{u.Kind} {u.Version}");

    // ------------------------------------------------------------ the files of a branch

    [Fact]
    public void A_project_says_the_version_and_the_line()
    {
        var packages = Read(("src/Shop/Shop.csproj", Project(Uses("contoso.json", "3.1"))));

        var use = Assert.Single(packages.Find("Contoso.Json"));
        Assert.Equal((PackageUseKind.Project, "3.1.0"), (use.Kind, use.Version));
        Assert.Equal(new PackagePlace("src/Shop/Shop.csproj", 3, "uses it"), Assert.Single(use.Places));
        Assert.Empty(packages.Find("Contoso"));
        Assert.Equal(["contoso.json"], packages.Names);
        Assert.False(packages.KnowsIndirect);
    }

    [Fact]
    public void A_central_version_comes_from_the_nearest_folder()
    {
        var packages = Read(
            ("Directory.Packages.props", Project("<PackageVersion Include=\"Contoso.Json\" Version=\"3.0.0\" />")),
            ("src/Directory.Packages.props", Project("<PackageVersion Include=\"Contoso.Json\" Version=\"3.1.4\" />")),
            ("src/Shop/Shop.csproj", Project(Uses("Contoso.Json"))),
            ("tools/Seed/Seed.csproj", Project("<PackageReference Include=\"Contoso.Json\" VersionOverride=\"2.0.0\" />")),
            ("tests/Shop.Tests/Shop.Tests.csproj", Project(Uses("Contoso.Json"))));

        Assert.Equal(["Project 3.1.4", "Project 3.0.0", "Project 2.0.0"], Versions(packages));
        Assert.Equal(["src/Shop/Shop.csproj", "src/Directory.Packages.props"], packages.Find("Contoso.Json")[0].Places.Select(p => p.Path));
    }

    [Fact]
    public void A_central_version_that_no_project_names_isnt_a_use()
        => Assert.Equal(["Central 3.0.0"], Versions(Read(("Directory.Packages.props", Project("<PackageVersion Include=\"Contoso.Json\" Version=\"3.0.0\" />")), ("Shop.csproj", Project(Uses("Polly"))))));

    [Fact]
    public void A_property_and_a_condition_give_every_version_it_can_be()
    {
        var packages = Read(
            ("Directory.Build.props", "<Project><PropertyGroup><JsonVersion>3.1.0</JsonVersion><JsonVersion Condition=\"'$(Old)' == 'true'\">2.9.0</JsonVersion></PropertyGroup></Project>"),
            ("Shop.csproj", Project(Uses("Contoso.Json", "$(JsonVersion)"))),
            ("Api.csproj", Project("<PackageReference Include=\"Contoso.Json\" Version=\"3.2.0\" Condition=\"'$(TargetFramework)' == 'net8.0'\" />")),
            ("Lost.csproj", Project(Uses("Contoso.Json", "$(Nowhere)"))));

        Assert.Equal(["Project 2.9.0", "Project 3.1.0", "Project 3.2.0", "Project $(Nowhere)"], Versions(packages).Order(StringComparer.Ordinal).OrderBy(v => v.Contains('$', StringComparison.Ordinal)));
    }

    [Fact]
    public void Packages_config_lists_them_all()
    {
        var packages = Read(("Old/Old.csproj", "<Project />"), ("Old/packages.config", "<packages>\n  <package id=\"Contoso.Json\" version=\"3.1.0\" targetFramework=\"net48\" />\n</packages>"));

        Assert.Equal(["Project 3.1.0"], Versions(packages));
        Assert.Equal(2, packages.Find("Contoso.Json")[0].Places[0].Line);
        Assert.True(packages.KnowsIndirect);
    }

    [Fact]
    public void A_lock_file_says_who_brings_it_and_what_a_floating_version_became()
    {
        var packages = Read(("Shop/Shop.csproj", Project(Uses("Contoso.Http", "2.*"))), ("Shop/packages.lock.json", Lock));

        var use = Assert.Single(packages.Find("Contoso.Json"));
        Assert.Equal((PackageUseKind.Indirect, "3.1.0"), (use.Kind, use.Version));
        Assert.Equal(["Contoso.Http"], use.Through);
        Assert.Equal(["Project 2.4.1"], Versions(packages, "Contoso.Http"));
        Assert.True(packages.KnowsIndirect);
        Assert.False(Read(("Shop/Shop.csproj", Project(Uses("Contoso.Http", "2.*"))), ("Shop/packages.lock.json", Lock), ("Api/Api.csproj", Project(Uses("Polly", "8.0.0")))).KnowsIndirect);
    }

    [Fact]
    public void A_file_that_isnt_valid_or_didnt_come_is_said()
    {
        var packages = Read(("A.csproj", "<Project"), ("B.csproj", null), ("packages.lock.json", "[]"), ("C.csproj", Project(Uses("Polly", "8.0.0"))));

        Assert.Equal(["A.csproj", "B.csproj", "packages.lock.json"], packages.UnreadFiles);
        Assert.True(packages.IsPartial);
    }

    [Theory]
    [InlineData("src/Shop/Shop.csproj", true)]
    [InlineData("Directory.Packages.props", true)]
    [InlineData("build/Versions.props", true)]
    [InlineData("src/Shop/packages.lock.json", true)]
    [InlineData("src/Shop/packages.Shop.lock.json", true)]
    [InlineData("Old/packages.config", true)]
    [InlineData("packages/Contoso.1.0.0/build/Contoso.props", false)]
    [InlineData("src/Shop/obj/Shop.csproj.nuget.g.props", false)]
    [InlineData("web/package-lock.json", false)]
    [InlineData("src/Shop/Cart.cs", false)]
    public void Only_the_files_that_name_packages_are_asked(string path, bool isWanted) => Assert.Equal(isWanted, RemotePackages.IsWanted(path));

    // ------------------------------------------------------------ the versions

    [Theory]
    [InlineData("3.1.4", "3.1.3", PackageState.Before)]
    [InlineData("3.1.4", "3.1.4", PackageState.Solved)]
    [InlineData("3.1.4", "3.1.4-rc.1", PackageState.Before)]
    [InlineData("3.1.4", "3.1.*", PackageState.Unknown)]
    [InlineData("3.1.4", "3.2.*", PackageState.Solved)]
    [InlineData("3.1.4", "[3.0.0, 4.0.0)", PackageState.Unknown)]
    [InlineData("3.1.4", "$(JsonVersion)", PackageState.Unknown)]
    [InlineData("8.0.5, 9.0.3", "8.0.5", PackageState.Solved)]
    [InlineData("8.0.5, 9.0.3", "9.0.1", PackageState.Before)]
    [InlineData("8.0.5, 9.0.3", "7.0.0", PackageState.Before)]
    [InlineData("8.0.5, 9.0.3", "10.0.0", PackageState.Solved)]
    [InlineData("8.0.2, 8.0.5", "8.0.3", PackageState.Before)]
    public void A_version_is_solved_in_its_own_line(string solved, string version, PackageState state) => Assert.Equal(state, SolvedVersions.Parse(solved)!.StateOf(version));

    [Fact]
    public void What_isnt_a_version_isnt_taken() => Assert.All(new[] { null, "", " , ", "soon", "3.1.4, soon" }, t => Assert.Null(SolvedVersions.Parse(t)));

    // ------------------------------------------------------------ GitHub

    [Fact]
    public async Task Only_the_main_branch_and_the_environments_are_read_and_only_what_moved_again()
    {
        _github.Add("shop/orders", "main", ("Shop.csproj", Project(Uses("Contoso.Json", "3.1.0"))));
        _github.Add("shop/orders", "qa", ("Shop.csproj", Project(Uses("Contoso.Json", "3.1.4"))));
        _github.Add("shop/orders", "prod/pt", ("Shop.csproj", Project(Uses("Contoso.Json", "3.1.0"))));
        _github.Add("shop/orders", "feature/cart", ("Shop.csproj", Project(Uses("Contoso.Json", "9.9.9"))));
        var finder = new PackageFinder(_github);

        var page = await finder.ReadAsync(null, Token);
        Assert.Equal(["main", "prod/pt", "qa"], Assert.Single(page.Repositories).Branches.Select(b => b.Name));
        Assert.Equal((3, 2), (_github.Trees, _github.Files));

        _github.Add("shop/orders", "qa", ("Shop.csproj", Project(Uses("Contoso.Json", "3.2.0"))));
        page = await finder.ReadAsync(null, Token);
        Assert.Equal((4, 3), (_github.Trees, _github.Files));
        Assert.Equal(["Project 3.2.0"], Versions(page.Repositories[0].Branches[2].Packages));
    }

    [Fact]
    public async Task Too_much_at_once_is_asked_in_smaller_pieces()
    {
        _github.Add("shop/orders", "main", [.. Enumerable.Range(0, 30).Select(i => ($"P{i}/P{i}.csproj", Project(Uses("Contoso.Json", $"3.0.{i}"))))]);
        _github.Most = 10;

        var page = await new PackageFinder(_github).ReadAsync(null, Token);
        Assert.False(page.Repositories[0].Branches[0].Packages.IsPartial);
        Assert.Equal(30, page.Repositories[0].Branches[0].Packages.Find("Contoso.Json").Count);

        _github.Most = 1;
        page = await new PackageFinder(_github).ReadAsync(null, Token);
        Assert.Equal(30, page.Repositories[0].Branches[0].Packages.UnreadFiles.Count);
    }

    // ------------------------------------------------------------ the tool

    private void AddShop()
    {
        _github.Add("shop/orders", "main", ("Orders.csproj", Project(Uses("Contoso.Json", "3.1.0"))));
        _github.Add("shop/orders", "qa", ("Orders.csproj", Project(Uses("Contoso.Json", "3.1.4"))));
        _github.Add("shop/orders", "prod", ("Orders.csproj", Project(Uses("Contoso.Json", "3.1.0"))));
        _github.Add("shop/payments", "main", ("Payments/Payments.csproj", Project(Uses("Contoso.Http", "2.4.1"))), ("Payments/packages.lock.json", Lock));
        _github.Add("shop/stock", "main", ("Stock.csproj", Project(Uses("Polly", "8.0.0"))));
        _github.Add("marta/blog", "main", ("Blog.csproj", Project(Uses("Contoso.Json", "4.0.0"))));
        _github.Add("shop/site", "main", ("index.html", "<p>Hello</p>"));
    }

    private static IEnumerable<string> Rows(WhoUsesViewModel tool) => tool.Items.Select(r => $"{r.Repository} {r.VersionText} {r.BranchesText} {r.StateText}");

    [Fact]
    public Task The_list_has_a_line_for_each_repository_and_version() => SingleThread.RunAsync(async () =>
    {
        AddShop();
        using var tool = new WhoUsesViewModel(TestHost.Memory(), _github, new FakeSource(), NoConfig);
        await tool.StartAsync();
        Assert.Contains("Write the name", tool.EmptyText, StringComparison.Ordinal);
        Assert.Equal(["Contoso.Http", "Contoso.Json", "Polly"], tool.Names);

        tool.Package = "contoso";
        Assert.Equal("Choose the whole name from the list", tool.Answer);
        tool.Package = "Nobody.Has";
        Assert.Equal("No project names it", tool.Answer);
        tool.Package = " contoso.json ";
        Assert.Equal(["shop/orders 3.1.0 main, prod uses it", "shop/payments 3.1.0 main uses it", "shop/orders 3.1.4 qa uses it", "marta/blog 4.0.0 main uses it"], Rows(tool));
        Assert.Equal("3 repositories of 5", tool.Answer);
        Assert.StartsWith("In 1 repository some branch", tool.Note, StringComparison.Ordinal);

        tool.SolvedIn = "3.1.4";
        Assert.Equal("2 repositories before 3.1.4", tool.Answer);
        Assert.Equal(["before the fix", "before the fix", "solved", "solved"], tool.Items.Select(r => r.StateText));
        Assert.Equal(["Every use (3)", "Before the fix (2)", "Solved (2)", "Can't tell (1)"], tool.States.Select(s => s.Text));

        tool.SelectedState = tool.States[1];
        tool.SelectedBranch = tool.Branches.Single(b => b.Key == "prod");
        Assert.Equal(["shop/orders 3.1.0 main, prod before the fix"], Rows(tool));
        tool.SelectedBranch = tool.Branches[0];
        tool.FilterText = "payments.csproj";
        Assert.Empty(tool.Items);
        tool.FilterText = "packages.lock";
        Assert.Equal("Through Contoso.Http", Assert.Single(tool.Items).Source);
        tool.FilterText = string.Empty;

        tool.ToggleMissingCommand.Execute(null);
        Assert.Equal(["shop/stock ? main can't tell"], Rows(tool));
        Assert.Equal("Back to the uses", tool.NoteAction);
        tool.ToggleMissingCommand.Execute(null);
        Assert.Equal(4, tool.Items.Count);

        tool.SolvedIn = "soon";
        Assert.Contains("3.1.4", tool.Answer, StringComparison.Ordinal);
        Assert.All(tool.Items, r => Assert.True(r.IsUses));

        tool.SelectedOwner = tool.Owners.Single(o => o.Login == "marta");
        Assert.Equal(["marta/blog 4.0.0 main uses it"], Rows(tool));
    });

    [Fact]
    public Task The_choice_of_order_stays_and_the_selected_line_too() => SingleThread.RunAsync(async () =>
    {
        AddShop();
        _github.Add("shop/a", "main", ("A.csproj", Project(Uses("Contoso.Json", "3.10.0"))));
        var host = TestHost.Memory();
        using (var tool = new WhoUsesViewModel(host, _github, new FakeSource(), NoConfig) { Package = "Contoso.Json" })
        {
            await tool.StartAsync();
            tool.Selected = tool.Items[0];
            tool.Sort.Toggle("version", true);
            Assert.Equal(["4.0.0", "3.10.0", "3.1.4", "3.1.0", "3.1.0"], tool.Items.Select(r => r.Version));
            Assert.Equal("shop/orders", tool.Selected?.Repository);

            tool.Sort.Toggle("repository", false);
            await tool.CopyListCommand.ExecuteAsync(null);
        }

        using var again = new WhoUsesViewModel(host, _github, new FakeSource(), NoConfig) { Package = "Contoso.Json" };
        await again.StartAsync();
        Assert.Equal("marta/blog", again.Items[0].Repository);
        Assert.StartsWith("Repository\tContoso.Json\tBranches", ((TestHost.MemoryClipboard)host.Clipboard).Text, StringComparison.Ordinal);
    });

    [Fact]
    public Task The_files_of_a_line_open_on_GitHub() => SingleThread.RunAsync(async () =>
    {
        _github.Add("shop/orders", "main", ("src/C# old/Orders.csproj", Project(Uses("Contoso.Json", "3.1.0"))));
        _github.Add("shop/orders", "prod/pt", ("src/C# old/Orders.csproj", Project(Uses("Contoso.Json", "3.1.0"))));
        using var tool = new WhoUsesViewModel(TestHost.Memory(), _github, new FakeSource(), NoConfig) { Package = "Contoso.Json" };
        await tool.StartAsync();

        var row = Assert.Single(tool.Items);
        Assert.Equal(("In the project", "1 project"), (row.Source, row.SourceInfo));
        Assert.Equal(new PackagePlaceRow("src/C# old/Orders.csproj, line 3", "uses it · main, prod/pt", "https://github.com/shop/orders/blob/main/src/C%23%20old/Orders.csproj#L3"), Assert.Single(row.Places));
    });

    [Fact]
    public Task What_wasnt_read_is_never_taken_as_clean() => SingleThread.RunAsync(async () =>
    {
        _github.Add("shop/orders", "main", ("Orders.csproj", "<Project"));
        _github.Add("shop/site", "main", ("index.html", "<p>Hello</p>"));
        using var tool = new WhoUsesViewModel(TestHost.Memory(), _github, new FakeSource(), NoConfig) { Package = "Contoso.Json" };
        await tool.StartAsync();

        Assert.Empty(tool.Items);
        Assert.Equal("1 repository couldn't be read completely.", tool.Note);
        Assert.Contains("doesn't mean", tool.EmptyText, StringComparison.Ordinal);
        tool.ToggleMissingCommand.Execute(null);
        Assert.Equal(["shop/orders ? main not read"], Rows(tool));
    });

    [Fact]
    public Task An_alert_opens_it_before_or_after_it_was_read() => SingleThread.RunAsync(async () =>
    {
        AddShop();
        using var tool = new WhoUsesViewModel(TestHost.Memory(), _github, new FakeSource(), NoConfig);
        await tool.ShowAsync(new ToolTarget(WhoUsesViewModel.ToolId, string.Empty, "Contoso.Json", "3.1.4"));
        Assert.Equal("2 repositories before 3.1.4", tool.Answer);

        tool.SelectedOwner = tool.Owners.Single(o => o.Login == "marta");
        tool.FilterText = "blog";
        tool.SelectedState = tool.States[2];
        await tool.ShowAsync(new ToolTarget(WhoUsesViewModel.ToolId, string.Empty, "Polly"));
        Assert.Equal(["shop/stock 8.0.0 main uses it"], Rows(tool));
        Assert.Equal((string.Empty, 7), (tool.SolvedIn, _github.Trees));
    });

    [Fact]
    public Task The_feeds_are_only_asked_when_the_user_wants_it() => SingleThread.RunAsync(async () =>
    {
        _github.Add("shop/orders", "main", ("Orders.csproj", Project(Uses("Contoso.Json", "3.1.0"))));
        _github.Add("shop/carts", "main", ("Carts.csproj", Project(Uses("Contoso.Http", "2.0.0"))));
        _github.Add("shop/stock", "main", ("Stock.csproj", Project(Uses("Polly", "8.0.0"))));
        _github.Add("shop/emails", "main", ("Emails.csproj", Project(Uses("Shop.Mail", "1.0.0"))));
        var feed = new FakeSource();
        feed.Brings("Contoso.Http/2.0.0", "Contoso.Json 3.0.1");
        feed.Brings("Contoso.Json/3.0.1");
        feed.Brings("Contoso.Json/3.1.0");
        feed.Brings("Polly/8.0.0");
        var host = TestHost.Memory();
        using (var tool = new WhoUsesViewModel(host, _github, feed, NoConfig) { Package = "Contoso.Json", SolvedIn = "3.1.4" })
        {
            await tool.StartAsync();
            Assert.Equal("1 repository before 3.1.4", tool.Answer);
            Assert.True(tool.CanAskFeeds);
            Assert.StartsWith("In 3 repositories", tool.Note, StringComparison.Ordinal);
            Assert.Equal((0, 0), (feed.Calls, feed.NeedsAsked));

            tool.AskFeedsCommand.Execute(null);
            await WaitAsync(tool);
            Assert.Equal("1 repository before 3.1.4, and probably 1 more", tool.Answer);
            Assert.Equal(["shop/orders 3.1.0 main before the fix", "shop/carts 3.0.1 main probably before"], Rows(tool));
            Assert.Equal(("Through Contoso.Http", "an estimate, by NuGet"), (tool.Items[1].Source, tool.Items[1].SourceInfo));
            Assert.False(tool.CanAskFeeds);
            Assert.Equal(["Every use (2)", "Before the fix (1)", "Probably before (1)", "Solved (0)", "Can't tell (1)"], tool.States.Select(s => s.Text));

            // What no feed knows is still not clean, and what they know is.
            Assert.StartsWith("In 1 repository", tool.Note, StringComparison.Ordinal);
            tool.ToggleMissingCommand.Execute(null);
            Assert.Equal(["shop/emails ? main can't tell"], Rows(tool));
            Assert.Contains("Shop.Mail", tool.Items[0].Places[0].Title, StringComparison.Ordinal);
            tool.ToggleMissingCommand.Execute(null);
        }

        // It is remembered, and turning it off hides the estimates.
        using var again = new WhoUsesViewModel(host, _github, feed, NoConfig) { Package = "Contoso.Json" };
        await again.StartAsync();
        Assert.Equal("1 repository of 4, and probably 1 more", again.Answer);
        again.AsksFeeds = false;
        Assert.Equal(["shop/orders 3.1.0 main uses it"], Rows(again));
        Assert.True(again.CanAskFeeds);
    });

    [Fact]
    public Task A_feed_that_fails_is_said() => SingleThread.RunAsync(async () =>
    {
        _github.Add("shop/carts", "main", ("Carts.csproj", Project(Uses("Contoso.Http", "2.0.0"))));
        var feed = new FakeSource();
        feed.FailingFeeds["nuget.org"] = "no answer";
        using var tool = new WhoUsesViewModel(TestHost.Memory(), _github, feed, NoConfig) { Package = "Contoso.Json", AsksFeeds = true };
        await tool.StartAsync();

        Assert.Contains("nuget.org: no answer", tool.FeedWarning, StringComparison.Ordinal);
        Assert.StartsWith("In 1 repository", tool.Note, StringComparison.Ordinal);

        feed.FailingFeeds.Clear();
        feed.Brings("Contoso.Http/2.0.0", "Contoso.Json 3.0.1");
        feed.Brings("Contoso.Json/3.0.1");
        await tool.LoadAsync();
        Assert.False(tool.HasFeedWarning);
        Assert.Equal(["shop/carts 3.0.1 main probably"], Rows(tool));
    });

    private static NuGetConfigReader NoConfig => new(Path.Combine(Path.GetTempPath(), "devtoolshub-no-such.config"));

    private static async Task WaitAsync(WhoUsesViewModel tool)
    {
        while (tool.IsBusy)
        {
            await Task.Delay(10, Token);
        }
    }

    /// <summary>Repositories in memory, the way gh describes them.</summary>
    private sealed class GitHub : IGitHubCli
    {
        private readonly Dictionary<string, Dictionary<string, (string Commit, (string Path, string Text)[] Files)>> _repositories = [];
        private readonly Dictionary<string, string> _texts = [];

        public int Trees { get; private set; }

        public int Files { get; private set; }

        /// <summary>More texts than this in one question is a 502.</summary>
        public int Most { get; set; } = int.MaxValue;

        public static string IdOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..40];

        public void Add(string repository, string branch, params (string Path, string Text)[] files)
        {
            if (!_repositories.TryGetValue(repository, out var branches))
            {
                _repositories[repository] = branches = [];
            }

            branches[branch] = (IdOf(repository + branch + string.Join('|', files)), files);
            foreach (var (_, text) in files)
            {
                _texts[IdOf(text)] = text;
            }
        }

        public Task<GitResult?> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            string? Find(string name) => arguments.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
            lock (_texts)
            {
                if (arguments[1].Contains("/git/trees/", StringComparison.Ordinal))
                {
                    Trees++;
                    var parts = arguments[1].Split('/', '?');
                    var files = _repositories[$"{parts[1]}/{parts[2]}"].Values.First(b => b.Commit == parts[5]).Files;
                    return Ok(new JsonObject { ["truncated"] = false, ["tree"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["path"] = f.Path, ["type"] = "blob", ["sha"] = IdOf(f.Text) })]) });
                }

                var data = new JsonObject { ["viewer"] = new JsonObject { ["login"] = "marta", ["organizations"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["login"] = "shop" }) } } };
                if (Find("login") is { } login)
                {
                    data["repositoryOwner"] = new JsonObject
                    {
                        ["repositories"] = FakeGitHub.Page([.. _repositories.Where(r => r.Key.StartsWith(login + "/", StringComparison.Ordinal)).Select(r => (JsonNode)new JsonObject
                        {
                            ["nameWithOwner"] = r.Key, ["viewerPermission"] = "READ", ["defaultBranchRef"] = new JsonObject { ["name"] = "main" },
                            ["refs"] = FakeGitHub.Page([.. r.Value.Select(b => (JsonNode)new JsonObject { ["name"] = b.Key, ["target"] = new JsonObject { ["oid"] = b.Value.Commit } })]),
                        })]),
                    };
                }
                else if (Find("name") is not null)
                {
                    var ids = Find("query")!.Split("object(oid: \"").Skip(1).Select(p => p.Split('"')[0]).ToList();
                    if (ids.Count > Most)
                    {
                        return Task.FromResult<GitResult?>(FakeGitHub.Http(502, "Bad Gateway"));
                    }

                    Files += ids.Count;
                    var files = new JsonObject();
                    for (var i = 0; i < ids.Count; i++)
                    {
                        files["b" + i] = new JsonObject { ["text"] = _texts[ids[i]], ["isTruncated"] = false };
                    }

                    data["repository"] = files;
                }

                return Ok(new JsonObject { ["data"] = data });
            }

            static Task<GitResult?> Ok(JsonNode node) => Task.FromResult<GitResult?>(new(0, node.ToJsonString(), string.Empty));
        }
    }
}
