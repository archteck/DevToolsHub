using System.Globalization;
using System.Text.Json.Nodes;
using DevToolsHub.DotnetEnv.Core.Services;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using NSubstitute;
using DotnetStream = DevToolsHub.DotnetEnv.Core.Services.IDotnetCli;
using FeedPackage = DevToolsHub.Packages.Core.Services.PackageInfo;

namespace DevToolsHub.Tests;

/// <summary>The upgrade of many repositories, against real git repositories on the disk and a dotnet that does what the test says.</summary>
public sealed partial class MassUpgradeRunnerTests : IAsyncLifetime
{
    private const string Passed = "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 9 ms - Shop.Tests.dll (net12.0)";
    private const string Broken = "/x/Cart.cs(3,5): error CS0619: 'Cart.Old()' is obsolete [/x/Shop.csproj]";
    private readonly string _root = Directory.CreateTempSubdirectory("devtoolshub-mass").FullName;
    private readonly Git _git = new();
    private readonly GitHub _github = new();
    private readonly PrCheckerTests.FakeCli _dotnet = new();
    private readonly List<string> _asked = [];
    private string? _feedProblem;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>git with a name for the commits, which a build agent doesn't have.</summary>
    private sealed class Git : IGitRunner
    {
        private readonly GitRunner _git = new();

        public List<string> Calls { get; } = [];

        public Func<IReadOnlyList<string>, Task>? Before { get; set; }

        public async Task<GitResult?> RunAsync(string repository, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            lock (Calls)
            {
                Calls.Add(string.Join(' ', arguments));
            }

            if (Before is { } before)
            {
                await before(arguments);
            }

            return await _git.RunAsync(repository, ["-c", "user.name=Ana", "-c", "user.email=ana@example.com", "-c", "commit.gpgsign=false", .. arguments], timeout, cancellationToken);
        }
    }

    private sealed class GitHub : IGitHubCli
    {
        public List<string> Opened { get; } = [];

        public GitResult? Refuse { get; set; }

        /// <summary>It is opened, and the answer is lost on the way.</summary>
        public bool LosesAnswer { get; set; }

        /// <summary>The bare repositories it describes, by their names on GitHub.</summary>
        public Dictionary<string, string> Repositories { get; } = [];

        /// <summary>The ones that the user can only read.</summary>
        public HashSet<string> ReadOnly { get; } = [];

        public int FilesRead { get; private set; }

        private static string[] Lines(string repository, params string[] arguments) =>
            new GitRunner().RunAsync(repository, arguments, TimeSpan.FromMinutes(1)).GetAwaiter().GetResult()!.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        private JsonObject Graph(string query, string? login, string? name)
        {
            var data = new JsonObject { ["viewer"] = new JsonObject { ["login"] = "marta", ["organizations"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["login"] = "shop" }) } } };
            if (login is not null)
            {
                data["repositoryOwner"] = new JsonObject
                {
                    ["repositories"] = FakeGitHub.Page([.. Repositories.Where(r => r.Key.StartsWith(login + "/", StringComparison.Ordinal)).Select(r => (JsonNode)new JsonObject
                    {
                        ["nameWithOwner"] = r.Key, ["viewerPermission"] = ReadOnly.Contains(r.Key) ? "READ" : "WRITE", ["defaultBranchRef"] = new JsonObject { ["name"] = "main" },
                        ["refs"] = FakeGitHub.Page([.. Lines(r.Value, "for-each-ref", "--format=%(refname:lstrip=2) %(objectname)", "refs/heads")
                            .Select(l => (JsonNode)new JsonObject { ["name"] = l.Split(' ')[0], ["target"] = new JsonObject { ["oid"] = l.Split(' ')[1] } })]),
                    })]),
                };
            }
            else if (name is not null)
            {
                var files = new JsonObject();
                foreach (var part in query.Split("object(oid: \"").Skip(1).Select((p, i) => (Key: "b" + i, Id: p.Split('"')[0])))
                {
                    FilesRead++;
                    files[part.Key] = new JsonObject { ["text"] = string.Join('\n', Lines(Repositories[name], "cat-file", "blob", part.Id)), ["isTruncated"] = false };
                }

                data["repository"] = files;
            }

            return new JsonObject { ["data"] = data };
        }

        public Task<GitResult?> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            string? Find(string name) => arguments.FirstOrDefault(a => a.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
            if (arguments[1] == "graphql")
            {
                return Task.FromResult<GitResult?>(new(0, Graph(Find("query")!, Find("login"), Find("name") is { } n ? $"{Find("owner")}/{n}" : null).ToJsonString(), string.Empty));
            }

            if (arguments[1].Contains("/git/trees/", StringComparison.Ordinal))
            {
                var parts = arguments[1].Split('/', '?');
                var tree = Lines(Repositories[$"{parts[1]}/{parts[2]}"], "ls-tree", "-r", parts[5]).Select(l => l.Split(' ', '\t')).Select(l => (JsonNode)new JsonObject { ["path"] = l[3], ["type"] = l[1], ["sha"] = l[2] });
                return Task.FromResult<GitResult?>(new(0, new JsonObject { ["truncated"] = false, ["tree"] = new JsonArray([.. tree]) }.ToJsonString(), string.Empty));
            }

            string Field(string name) => arguments.First(a => a.StartsWith(name + "=", StringComparison.Ordinal))[(name.Length + 1)..];
            JsonObject Answer(int number) => new() { ["number"] = number, ["html_url"] = "https://github.com/shop/orders/pull/" + number };
            if (arguments[1] != "-X")
            {
                var head = Uri.UnescapeDataString(arguments[1].Split("head=")[1].Split('&')[0]).Split(':')[1];
                var at = Opened.FindIndex(o => o.StartsWith(head + " > ", StringComparison.Ordinal));
                return Task.FromResult<GitResult?>(new(0, (at < 0 ? new JsonArray() : new JsonArray(Answer(at + 1))).ToJsonString(), string.Empty));
            }

            if (Refuse is { } refused)
            {
                Refuse = null;
                return Task.FromResult<GitResult?>(refused);
            }

            Opened.Add($"{Field("head")} > {Field("base")}\n{Field("title")}\n{Field("body")}");
            return Task.FromResult(LosesAnswer ? null : new GitResult(0, Answer(Opened.Count).ToJsonString(), string.Empty));
        }
    }

    // ------------------------------------------------------------ the repositories

    private string Remote(string repository = "shop/orders") => Path.Combine(_root, "remote", repository.Replace('/', '.'));

    private string Work => Path.Combine(_root, "work");

    private static async Task<string> GitAsync(string folder, params string[] arguments)
    {
        var result = await new Git().RunAsync(folder, arguments, TimeSpan.FromMinutes(1), Token);
        Assert.True(result is { Success: true }, $"git {string.Join(' ', arguments)}: {result?.Error}");
        return result!.Output.Trim();
    }

    private async Task AddRepositoryAsync(string repository, params string[] branches)
    {
        var source = Path.Combine(_root, "source", repository.Replace('/', '.'));
        _github.Repositories[repository] = Remote(repository);
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(Remote(repository));
        await GitAsync(Remote(repository), "init", "--bare", "-q", "--initial-branch=main");
        await GitAsync(source, "init", "-q", "--initial-branch=main");
        await GitAsync(source, "remote", "add", "origin", Remote(repository));
        async Task Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source, file))!);
            await File.WriteAllTextAsync(Path.Combine(source, file), text, Token);
        }

        await Write("Shop.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.EntityFrameworkCore" Version="11.0.1" />
                <PackageReference Include="Serilog" Version="4.0.0" />
              </ItemGroup>
            </Project>
            """);
        await Write("tests/Shop.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="xunit" Version="2.9.0" /><PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.0.0" /></ItemGroup>
            </Project>
            """);
        await Write("Shop.slnx", """<Solution><Project Path="Shop.csproj" /><Project Path="tests/Shop.Tests.csproj" /></Solution>""");
        await Write("Cart.cs", "class Cart;\n");
        await Write("global.json", """{ "sdk": { "version": "11.0.100" } }""");
        await GitAsync(source, "add", ".");
        await GitAsync(source, "commit", "-q", "-m", "The shop");
        await GitAsync(source, "push", "-q", "origin", "main");
        foreach (var branch in branches.Where(b => b != "main"))
        {
            await GitAsync(source, "push", "-q", "origin", "main:refs/heads/" + branch);
        }
    }

    /// <summary>A colleague pushes to a branch.</summary>
    private async Task PushedByOthersAsync(string branch, string file, string text)
    {
        var source = Path.Combine(_root, "source", "shop.orders");
        await GitAsync(source, "fetch", "-q", "origin");
        await GitAsync(source, "checkout", "-q", "-B", "theirs", "origin/" + branch);
        await File.WriteAllTextAsync(Path.Combine(source, file), text, Token);
        await GitAsync(source, "add", ".");
        await GitAsync(source, "commit", "-q", "-m", "By a colleague");
        await GitAsync(source, "push", "-q", "origin", "theirs:" + branch);
    }

    private Task<string> OnGitHubAsync(string file, string branch, string repository = "shop/orders") => GitAsync(Remote(repository), "show", $"{branch}:{file}");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Work);
        _dotnet.Answer = arguments => arguments[0] == "test" ? (0, Passed) : (0, string.Empty);
        await AddRepositoryAsync("shop/orders", "qa", "prod");
    }

    public ValueTask DisposeAsync()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    private MassUpgradeRunner Runner() => new(_git, _github, _dotnet, (_, packages, _, _) =>
    {
        _asked.AddRange(packages);
        return Task.FromResult(new UpgradeVersions(packages.Where(p => p != "Microsoft.Extensions.Gone").ToDictionary(p => p, _ => "12.0.1"), [.. packages.Where(p => p == "Microsoft.Extensions.Gone")], _feedProblem));
    }, Remote, (_, _) => Task.CompletedTask);

    private MassUpgrade Upgrade(params string[] branches) => MassUpgrade.Create(Work, 12, "ABC-123", "12.0.100", branches.Select(b => b.Contains(':', StringComparison.Ordinal) ? (b.Split(':')[0], b.Split(':')[1]) : ("shop/orders", b)));

    /// <summary>Fails the build of the branches whose Cart.cs doesn't say "fixed".</summary>
    private void NeedsFix(params string[] branches) => _dotnet.Answer = arguments =>
    {
        var folder = Path.GetDirectoryName(arguments.FirstOrDefault(Path.IsPathRooted))!;
        return arguments[0] == "test" ? (0, Passed)
            : arguments[0] == "build" && branches.Contains(Path.GetFileName(folder)) && !File.ReadAllText(Path.Combine(folder, "Cart.cs")).Contains("fixed", StringComparison.Ordinal) ? (1, Broken) : (0, string.Empty);
    };

    // ------------------------------------------------------------ tests

    [Fact]
    public async Task Opens_a_pull_request_for_each_branch_with_the_same_versions()
    {
        var upgrade = Upgrade("qa", "main");
        Assert.Equal(UpgradeEnd.Finished, await Runner().RunAsync(upgrade, Token));
        Assert.All(upgrade.Jobs, j => Assert.Equal((UpgradeJobState.PullRequest, "3 tests passed."), (j.State, j.Message)));
        Assert.Equal(["ABC-123/qa > qa", "ABC-123/main > main"], _github.Opened.Select(o => o.Split('\n')[0]));

        // Each package was only looked for once, and only the ones of .NET.
        Assert.Equal(["Microsoft.EntityFrameworkCore"], _asked);
        foreach (var branch in (string[])["ABC-123/qa", "ABC-123/main"])
        {
            var project = await OnGitHubAsync("Shop.csproj", branch);
            Assert.Contains("net12.0", project, StringComparison.Ordinal);
            Assert.Contains("\"Microsoft.EntityFrameworkCore\" Version=\"12.0.1\"", project, StringComparison.Ordinal);
            Assert.Contains("\"Serilog\" Version=\"4.0.0\"", project, StringComparison.Ordinal);
            Assert.Contains("12.0.100", await OnGitHubAsync("global.json", branch), StringComparison.Ordinal);
            var message = await GitAsync(Remote(), "log", "-1", "--format=%B", branch);
            Assert.StartsWith("Upgrade to .NET 12\n\n", message, StringComparison.Ordinal);
            Assert.Equal("net12.0", DotnetUpgradeMark.Target(message));
            Assert.All((await GitAsync(Remote(), "diff", "--name-only", branch.Split('/')[1], branch)).Split('\n'), f => Assert.True(DotnetUpgradeMark.IsUpgraded(f)));
        }

        // The branches themselves weren't touched, and nothing was left on the disk but the notes.
        Assert.Contains("net11.0", await OnGitHubAsync("Shop.csproj", "qa"), StringComparison.Ordinal);
        Assert.Equal([MassUpgrade.FileName], Directory.EnumerateFileSystemEntries(upgrade.Root).Select(Path.GetFileName));
        var text = _github.Opened[0];
        Assert.Contains("3 tests passed.", text, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, text, StringComparison.Ordinal);

        // The empty lease only lets a new branch in: it can't overwrite one.
        Assert.All(_git.Calls.Where(c => c.Contains(" push ", StringComparison.Ordinal)), c => Assert.Matches("push --force-with-lease=refs/heads/ABC-123/(qa|main): origin [0-9a-f]+:refs/heads/ABC-123/", c));
    }

    [Fact]
    public async Task Stops_at_an_error_and_goes_on_with_the_correction()
    {
        NeedsFix("qa");
        var upgrade = Upgrade("qa", "main");
        var runner = Runner();
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        var qa = upgrade.Jobs[0];
        Assert.Equal((UpgradeJobState.Failed, UpgradeJobState.Waiting), (qa.State, upgrade.Jobs[1].State));
        Assert.Equal("CS0619", Assert.Single(runner.FailureOf(qa)!.Findings).Title);
        Assert.Empty(_github.Opened);

        // Tried again with nothing changed, it says the same.
        runner.Retry(upgrade, qa);
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));

        var folder = upgrade.FolderOf(qa);
        await File.WriteAllTextAsync(Path.Combine(folder, "Cart.cs"), "class Cart; // fixed\n", Token);
        await File.WriteAllTextAsync(Path.Combine(folder, "Basket.cs"), "class Basket;\n", Token);
        Directory.CreateDirectory(Path.Combine(folder, "bin"));
        await File.WriteAllTextAsync(Path.Combine(folder, "bin", "Shop.dll"), "x", Token);
        Assert.Contains(await runner.ChangesAsync(upgrade, qa, Token), c => c.Path.EndsWith("Cart.cs", StringComparison.Ordinal));
        runner.Retry(upgrade, qa);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal(["Fix what the new version broke", "Upgrade to .NET 12"], (await GitAsync(Remote(), "log", "-2", "--format=%s", "ABC-123/qa")).Split('\n'));
        Assert.Equal("class Basket;", await OnGitHubAsync("Basket.cs", "ABC-123/qa"));
        Assert.DoesNotContain("bin/", await GitAsync(Remote(), "ls-tree", "-r", "--name-only", "ABC-123/qa"), StringComparison.Ordinal);
        Assert.Contains("The commits after the first one", _github.Opened[0], StringComparison.Ordinal);
        Assert.DoesNotContain("The commits after the first one", _github.Opened[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Goes_on_after_errors_when_asked_and_takes_the_correction_to_another_branch()
    {
        NeedsFix("qa", "prod");
        var upgrade = Upgrade("qa", "prod", "main");
        upgrade.GoesOnAfterErrors = true;
        var runner = Runner();
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        var (qa, prod) = (upgrade.Jobs[0], upgrade.Jobs[1]);
        Assert.Equal([UpgradeJobState.Failed, UpgradeJobState.Failed, UpgradeJobState.PullRequest], upgrade.Jobs.Select(j => j.State));
        Assert.Null(MassUpgradeRunner.FixFor(upgrade, prod));

        await File.WriteAllTextAsync(Path.Combine(upgrade.FolderOf(qa), "Cart.cs"), "class Cart; // fixed\n", Token);
        runner.Retry(upgrade, qa);
        await runner.RunAsync(upgrade, Token);
        Assert.Same(qa, MassUpgradeRunner.FixFor(upgrade, prod));
        Assert.Null(await runner.ApplyFixAsync(upgrade, qa, prod, Token));
        runner.Retry(upgrade, prod);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Contains("fixed", await OnGitHubAsync("Cart.cs", "ABC-123/prod"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tells_whether_it_failed_before_the_upgrade()
    {
        NeedsFix("qa", "qa~before");
        var upgrade = Upgrade("qa");
        var runner = Runner();
        await runner.RunAsync(upgrade, Token);
        Assert.NotNull(await runner.CheckBeforeAsync(upgrade, upgrade.Jobs[0], cancellationToken: Token));
        NeedsFix("qa");
        Assert.Null(await runner.CheckBeforeAsync(upgrade, upgrade.Jobs[0], cancellationToken: Token));
        Assert.False(Directory.Exists(upgrade.FolderOf(upgrade.Jobs[0]) + "~before"));
        Assert.Equal(UpgradeJobState.Failed, upgrade.Jobs[0].State);
    }

    [Fact]
    public async Task Goes_on_from_the_disk_after_a_stop()
    {
        var upgrade = Upgrade("qa", "main");
        _dotnet.Block = new TaskCompletionSource();
        using var stop = new CancellationTokenSource();
        var run = Runner().RunAsync(upgrade, stop.Token);
        await _dotnet.Block.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        await stop.CancelAsync();
        Assert.Equal(UpgradeEnd.Stopped, await run);
        _dotnet.Block = null;

        var again = MassUpgrade.Load(upgrade.Root)!;
        Assert.All(again.Jobs, j => Assert.Equal(UpgradeJobState.Waiting, j.State));
        Assert.Equal(UpgradeEnd.Finished, await Runner().RunAsync(again, Token));
        Assert.Equal(["Microsoft.EntityFrameworkCore"], _asked);
        Assert.Equal(2, _github.Opened.Count);
    }

    [Fact]
    public async Task A_write_cut_halfway_is_only_thrown_away_by_the_user()
    {
        NeedsFix("qa");
        var upgrade = Upgrade("qa");
        await Runner().RunAsync(upgrade, Token);
        var job = upgrade.Jobs[0];
        await GitAsync(upgrade.FolderOf(job), "reset", "-q", "--hard", job.BaseCommit!);
        await File.WriteAllTextAsync(Path.Combine(upgrade.FolderOf(job), "Shop.csproj"), "<Proj", Token);
        (job.UpgradeCommit, job.IsWriting, job.State) = (null, true, UpgradeJobState.Working);
        upgrade.Save();

        _dotnet.Answer = arguments => arguments[0] == "test" ? (0, Passed) : (0, string.Empty);
        var again = MassUpgrade.Load(upgrade.Root)!;
        var runner = Runner();
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(again, Token));
        Assert.Contains("start over", again.Jobs[0].Message, StringComparison.Ordinal);
        Assert.Equal("<Proj", await File.ReadAllTextAsync(Path.Combine(again.FolderOf(again.Jobs[0]), "Shop.csproj"), Token));

        await runner.StartOverAsync(again, again.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(again, Token));
        Assert.Contains("net12.0", await OnGitHubAsync("Shop.csproj", "ABC-123/qa"), StringComparison.Ordinal);
    }

    private const string Mine = "class Cart; // mine\n";

    private static Task WriteAsync(MassUpgrade upgrade, string file) => File.WriteAllTextAsync(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), file), Mine, Token);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_the_user_corrects_after_a_failed_or_stopped_write_goes_in_the_pull_request(bool isStopped)
    {
        var upgrade = Upgrade("qa");
        var runner = Runner();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _git.Before = async arguments =>
        {
            if (isStopped && arguments[0] == "ls-files" && upgrade.Jobs[0].IsWriting)
            {
                await stop.CancelAsync();
            }
            else if (!isStopped && arguments[0] == "commit")
            {
                throw new IOException("The disk is full.");
            }
        };
        Assert.Equal(isStopped ? UpgradeEnd.Stopped : UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, stop.Token));
        _git.Before = null;
        Assert.False(upgrade.Jobs[0].IsWriting);
        Assert.Empty(await GitAsync(upgrade.FolderOf(upgrade.Jobs[0]), "status", "--porcelain"));

        await WriteAsync(upgrade, "Cart.cs");
        await WriteAsync(upgrade, "Basket.cs");
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal(Mine.Trim(), await OnGitHubAsync("Cart.cs", "ABC-123/qa"));
        Assert.Equal(Mine.Trim(), await OnGitHubAsync("Basket.cs", "ABC-123/qa"));

        // What a person wrote has to be read by another.
        Assert.DoesNotContain("DevToolsHub-Upgrade", await GitAsync(Remote(), "log", "--format=%B", "qa..ABC-123/qa"), StringComparison.Ordinal);
        Assert.Contains("changes made by hand", _github.Opened[0], StringComparison.Ordinal);
    }

    private static Task CommitMineAsync(MassUpgrade upgrade, string file) => CommitAsync(upgrade, file, Mine);

    /// <summary>The user commits in the folder, which the app never asks for.</summary>
    private static async Task CommitAsync(MassUpgrade upgrade, string file, string text)
    {
        var folder = upgrade.FolderOf(upgrade.Jobs[0]);
        await File.WriteAllTextAsync(Path.Combine(folder, file), text, Token);
        await GitAsync(folder, "add", "-A");
        await GitAsync(folder, "commit", "-q", "-m", "Mine");
    }

    /// <summary>An upgrade of qa that stopped before the app wrote anything.</summary>
    private async Task<MassUpgrade> StoppedByTheFeedAsync(MassUpgradeRunner runner)
    {
        _feedProblem = "The feed didn't answer.";
        var upgrade = Upgrade("qa");
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        _feedProblem = null;
        runner.Retry(upgrade, upgrade.Jobs[0]);
        return upgrade;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_upgrade_made_by_hand_goes_in_a_pull_request(bool isCommitted)
    {
        var runner = Runner();
        var upgrade = await StoppedByTheFeedAsync(runner);
        var folder = upgrade.FolderOf(upgrade.Jobs[0]);
        foreach (var file in (string[])["Shop.csproj", "tests/Shop.Tests.csproj", "global.json"])
        {
            var text = await File.ReadAllTextAsync(Path.Combine(folder, file), Token);
            await File.WriteAllTextAsync(Path.Combine(folder, file), text.Replace("net11.0", "net12.0", StringComparison.Ordinal).Replace("11.0.1\"", "12.0.1\"", StringComparison.Ordinal).Replace("11.0.100", "12.0.100", StringComparison.Ordinal), Token);
        }

        await (isCommitted ? CommitMineAsync(upgrade, "Cart.cs") : WriteAsync(upgrade, "Cart.cs"));
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal(UpgradeJobState.PullRequest, upgrade.Jobs[0].State);
        Assert.Equal(Mine.Trim(), await OnGitHubAsync("Cart.cs", "ABC-123/qa"));
        Assert.Contains("only has changes made by hand", _github.Opened[0], StringComparison.Ordinal);
        Assert.DoesNotContain("| What |", _github.Opened[0], StringComparison.Ordinal);
        Assert.Null(DotnetUpgradeMark.Target(await GitAsync(Remote(), "log", "-1", "--format=%B", "ABC-123/qa")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_the_user_commits_before_the_app_goes_in_the_pull_request(bool isMoved)
    {
        var runner = Runner();
        var upgrade = await StoppedByTheFeedAsync(runner);
        await CommitMineAsync(upgrade, "Cart.cs");
        var builds = 0;
        _dotnet.Answer = arguments =>
        {
            if (isMoved && arguments[0] == "build" && builds++ == 0)
            {
                PushedByOthersAsync("qa", "Stock.cs", "class Stock;\n").GetAwaiter().GetResult();
            }

            return arguments[0] == "test" ? (0, Passed) : (0, string.Empty);
        };
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal(Mine.Trim(), await OnGitHubAsync("Cart.cs", "ABC-123/qa"));
        Assert.Contains("net12.0", await OnGitHubAsync("Shop.csproj", "ABC-123/qa"), StringComparison.Ordinal);
        Assert.Contains("also has changes made by hand", _github.Opened[0], StringComparison.Ordinal);
        Assert.Equal(await GitAsync(Remote(), "rev-parse", "ABC-123/qa"), upgrade.Jobs[0].UpgradeCommit);
    }

    [Fact]
    public async Task What_is_committed_while_it_builds_is_tested_first()
    {
        var upgrade = Upgrade("qa");
        var runner = Runner();
        var builds = 0;
        _dotnet.Answer = arguments =>
        {
            if (arguments[0] == "build" && builds++ == 0)
            {
                CommitMineAsync(upgrade, "Cart.cs").GetAwaiter().GetResult();
            }

            return arguments[0] == "test" ? (0, Passed) : (0, string.Empty);
        };
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        Assert.Contains("wasn't tested", upgrade.Jobs[0].Message, StringComparison.Ordinal);
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal((2, Mine.Trim()), (builds, await OnGitHubAsync("Cart.cs", "ABC-123/qa")));
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("stash")]
    [InlineData("branch")]
    public async Task What_is_put_away_while_it_is_sent_keeps_the_folder(string what)
    {
        var upgrade = Upgrade("qa");
        var folder = upgrade.FolderOf(upgrade.Jobs[0]);
        _git.Before = async arguments =>
        {
            if (arguments.Contains("push"))
            {
                _git.Before = null;
                if (what == "stash")
                {
                    await WriteAsync(upgrade, "Cart.cs");
                    await GitAsync(folder, "stash");
                    return;
                }

                await CommitMineAsync(upgrade, "Cart.cs");
                if (what == "branch")
                {
                    await GitAsync(folder, "branch", "aside");
                    await GitAsync(folder, "reset", "-q", "--hard", "HEAD~1");
                }
            }
        };
        Assert.Equal(UpgradeEnd.Finished, await Runner().RunAsync(upgrade, Token));
        Assert.Contains("Its folder stays", upgrade.Jobs[0].Message, StringComparison.Ordinal);
        Assert.Contains("mine", await GitAsync(folder, "show", (what switch { "stash" => "stash@{0}", "branch" => "aside", _ => "HEAD" }) + ":Cart.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_of_the_user_that_git_ignores_keeps_the_folder()
    {
        await PushedByOthersAsync("qa", ".gitignore", "*.local.json\n*.log\n");
        NeedsFix("qa");
        var answer = _dotnet.Answer;
        var upgrade = Upgrade("qa");
        _dotnet.Answer = arguments =>
        {
            File.WriteAllText(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), "build.log"), "x");
            return answer(arguments);
        };
        var runner = Runner();
        await runner.RunAsync(upgrade, Token);
        await File.WriteAllTextAsync(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), "Cart.cs"), "class Cart; // fixed\n", Token);
        await WriteAsync(upgrade, "shop.local.json");
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.EndsWith("Its folder stays: git ignores shop.local.json, and it isn't in the pull request.", upgrade.Jobs[0].Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), "shop.local.json")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closed_before_it_noted_its_commit_nothing_is_taken_back(bool hasCommit)
    {
        NeedsFix("qa");
        var upgrade = Upgrade("qa");
        await Runner().RunAsync(upgrade, Token);
        var job = upgrade.Jobs[0];
        if (hasCommit)
        {
            await CommitAsync(upgrade, "Cart.cs", "class Cart; // fixed\n");
        }

        (job.UpgradeCommit, job.IsWriting, job.State) = (null, true, UpgradeJobState.Working);
        upgrade.Save();
        _dotnet.Answer = arguments => arguments[0] == "test" ? (0, Passed) : (0, string.Empty);
        var again = MassUpgrade.Load(upgrade.Root)!;
        Assert.Equal(UpgradeEnd.Finished, await Runner().RunAsync(again, Token));
        Assert.Equal(hasCommit, (await OnGitHubAsync("Cart.cs", "ABC-123/qa")).Contains("fixed", StringComparison.Ordinal));
        Assert.Equal(hasCommit, _github.Opened[0].Contains("made by hand", StringComparison.Ordinal));
    }

    [Fact]
    public async Task New_commits_merged_by_hand_are_enough()
    {
        NeedsFix("qa");
        var upgrade = Upgrade("qa");
        var runner = Runner();
        await runner.RunAsync(upgrade, Token);
        await File.WriteAllTextAsync(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), "Cart.cs"), "class Cart; // fixed\n", Token);
        await PushedByOthersAsync("qa", "Cart.cs", "class Cart; // theirs\n");
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        Assert.Contains("merge origin/qa into it by hand", upgrade.Jobs[0].Message, StringComparison.Ordinal);

        await _git.RunAsync(upgrade.FolderOf(upgrade.Jobs[0]), ["merge", "origin/qa"], TimeSpan.FromMinutes(1), Token);
        await CommitAsync(upgrade, "Cart.cs", "class Cart; // fixed and theirs\n");
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal("class Cart; // fixed and theirs", await OnGitHubAsync("Cart.cs", "ABC-123/qa"));
    }

    [Fact]
    public async Task A_folder_that_could_not_be_prepared_goes_at_once_and_one_with_changes_is_never_replaced()
    {
        var source = Path.Combine(_root, "source", "shop.orders");
        await File.WriteAllTextAsync(Path.Combine(source, ".gitmodules"), "[submodule \"x\"]\n\tpath = x\n\turl = /nowhere/x.git\n", Token);
        await GitAsync(source, "add", ".gitmodules");
        await GitAsync(source, "update-index", "--add", "--cacheinfo", "160000,1111111111111111111111111111111111111111,x");
        await GitAsync(source, "commit", "-q", "-m", "A submodule");
        await GitAsync(source, "push", "-q", "origin", "main:qa");
        var upgrade = Upgrade("qa");
        var runner = Runner();
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        Assert.False(Directory.Exists(upgrade.FolderOf(upgrade.Jobs[0])));

        Directory.CreateDirectory(upgrade.FolderOf(upgrade.Jobs[0]));
        await WriteAsync(upgrade, "Cart.cs");
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        Assert.Contains("start over", upgrade.Jobs[0].Message, StringComparison.Ordinal);
        Assert.Equal(Mine, await File.ReadAllTextAsync(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), "Cart.cs"), Token));
    }

    [Theory]
    [InlineData("Basket.cs", false)]
    [InlineData("Cart.cs", false)]
    [InlineData("Basket.cs", true)]
    [InlineData("Cart.cs", true)]
    public async Task What_is_written_while_it_builds_is_never_lost(string file, bool isMoved)
    {
        var upgrade = Upgrade("qa");
        var runner = Runner();
        var builds = 0;
        _dotnet.Answer = arguments =>
        {
            if (arguments[0] == "build" && builds++ == 0)
            {
                WriteAsync(upgrade, file).GetAwaiter().GetResult();
                if (isMoved)
                {
                    PushedByOthersAsync("qa", "Stock.cs", "class Stock;\n").GetAwaiter().GetResult();
                }
            }

            return arguments[0] == "test" ? (0, Passed) : (0, string.Empty);
        };
        var end = await runner.RunAsync(upgrade, Token);
        Assert.Equal(Mine, await File.ReadAllTextAsync(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), file), Token));
        if (end == UpgradeEnd.Finished)
        {
            Assert.True(file == "Cart.cs" || upgrade.Jobs[0].Message.EndsWith("Its folder stays: Basket.cs isn't in the pull request.", StringComparison.Ordinal));
            return;
        }

        Assert.Equal(("Cart.cs", true), (file, isMoved));
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal((Mine.Trim(), "class Stock;"), (await OnGitHubAsync("Cart.cs", "ABC-123/qa"), await OnGitHubAsync("Stock.cs", "ABC-123/qa")));
    }

    [Fact]
    public async Task A_branch_created_a_moment_before_the_push_is_not_touched()
    {
        var upgrade = Upgrade("qa");
        _git.Before = async arguments =>
        {
            if (arguments.Contains("push"))
            {
                _git.Before = null;
                await GitAsync(Remote(), "branch", "ABC-123/qa", "qa");
            }
        };
        Assert.Equal(UpgradeEnd.NeedsUser, await Runner().RunAsync(upgrade, Token));
        Assert.Equal(await GitAsync(Remote(), "rev-parse", "qa"), await GitAsync(Remote(), "rev-parse", "ABC-123/qa"));
        Assert.Empty(_github.Opened);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Goes_on_from_the_new_commits_when_the_branch_moved(bool hasFix)
    {
        var upgrade = Upgrade("qa");
        var runner = Runner();
        if (hasFix)
        {
            NeedsFix("qa");
            await runner.RunAsync(upgrade, Token);
            await File.WriteAllTextAsync(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), "Cart.cs"), "class Cart; // fixed\n", Token);
            runner.Retry(upgrade, upgrade.Jobs[0]);
        }

        var answer = _dotnet.Answer;
        var builds = 0;
        _dotnet.Answer = arguments =>
        {
            if (arguments[0] == "build" && builds++ == 0)
            {
                PushedByOthersAsync("qa", "Stock.cs", "class Stock;\n").GetAwaiter().GetResult();
            }

            return answer(arguments);
        };
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal(2, builds);
        Assert.Equal("class Stock;", await OnGitHubAsync("Stock.cs", "ABC-123/qa"));
        Assert.Contains("net12.0", await OnGitHubAsync("Shop.csproj", "ABC-123/qa"), StringComparison.Ordinal);
        string[] expected = hasFix ? ["Fix what the new version broke", "Upgrade to .NET 12", "By a colleague"] : ["Upgrade to .NET 12", "By a colleague"];
        Assert.Equal(expected, (await GitAsync(Remote(), "log", (-expected.Length).ToString(CultureInfo.InvariantCulture), "--format=%s", "ABC-123/qa")).Split('\n'));
    }

    [Fact]
    public async Task Never_touches_a_branch_that_was_there()
    {
        await PushedByOthersAsync("ABC-123/qa".Replace("ABC-123/", string.Empty, StringComparison.Ordinal), "Mine.cs", "class Mine;\n");
        await GitAsync(Remote(), "branch", "ABC-123/qa", "qa");
        var before = await GitAsync(Remote(), "rev-parse", "ABC-123/qa");
        var upgrade = Upgrade("qa");
        Assert.Equal(UpgradeEnd.NeedsUser, await Runner().RunAsync(upgrade, Token));
        Assert.Contains("already has a branch ABC-123/qa", upgrade.Jobs[0].Message, StringComparison.Ordinal);
        Assert.Equal(before, await GitAsync(Remote(), "rev-parse", "ABC-123/qa"));
    }

    [Fact]
    public async Task A_branch_created_meanwhile_is_not_touched()
    {
        var upgrade = Upgrade("qa");
        _dotnet.Answer = arguments =>
        {
            if (arguments[0] == "test")
            {
                GitAsync(Remote(), "branch", "ABC-123/qa", "main").GetAwaiter().GetResult();
            }

            return arguments[0] == "test" ? (0, Passed) : (0, string.Empty);
        };
        Assert.Equal(UpgradeEnd.NeedsUser, await Runner().RunAsync(upgrade, Token));
        Assert.StartsWith("Not sent", upgrade.Jobs[0].Message, StringComparison.Ordinal);
        Assert.Contains("net11.0", await OnGitHubAsync("Shop.csproj", "ABC-123/qa"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Finds_the_pull_request_whose_answer_was_lost()
    {
        _github.LosesAnswer = true;
        var upgrade = Upgrade("qa");
        var runner = Runner();
        await runner.RunAsync(upgrade, Token);
        Assert.Equal(UpgradeJobState.Failed, upgrade.Jobs[0].State);
        _github.LosesAnswer = false;
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal((1, 1), (_github.Opened.Count, upgrade.Jobs[0].PullRequestNumber));
    }

    [Fact]
    public async Task A_correction_after_the_branch_was_sent_goes_in_the_pull_request()
    {
        _github.Refuse = FakeGitHub.Http(500, "Server Error");
        var upgrade = Upgrade("qa");
        var runner = Runner();
        await runner.RunAsync(upgrade, Token);
        Assert.Contains("is on GitHub, but the pull request wasn't opened", upgrade.Jobs[0].Message, StringComparison.Ordinal);
        await File.WriteAllTextAsync(Path.Combine(upgrade.FolderOf(upgrade.Jobs[0]), "Cart.cs"), "class Cart; // later\n", Token);
        runner.Retry(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Contains("later", await OnGitHubAsync("Cart.cs", "ABC-123/qa"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tests_that_did_not_run_are_never_said_to_pass()
    {
        _dotnet.Answer = _ => (0, string.Empty);
        var upgrade = Upgrade("qa");
        await Runner().RunAsync(upgrade, Token);
        Assert.Equal((UpgradeJobState.PullRequest, false), (upgrade.Jobs[0].State, upgrade.Jobs[0].HasTests));
        Assert.Equal("It builds. No tests ran.", upgrade.Jobs[0].Message);
        Assert.Contains("no tests that ran", _github.Opened[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_tests_wrote_is_not_kept_on_the_disk()
    {
        _dotnet.Answer = arguments => arguments[0] == "test"
            ? (1, "  Failed Shop.Tests.Pays [5 ms]\n  Error Message:\n   card 4111 refused\nFailed!  - Failed:     1, Passed:     2, Skipped:     0, Total:     3, Duration: 9 ms - Shop.Tests.dll (net12.0)") : (0, string.Empty);
        var upgrade = Upgrade("qa");
        var runner = Runner();
        await runner.RunAsync(upgrade, Token);
        Assert.Equal("The tests: 1 test failed, 2 passed.", upgrade.Jobs[0].Message);
        Assert.Contains("4111", runner.FailureOf(upgrade.Jobs[0])!.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("4111", await File.ReadAllTextAsync(Path.Combine(upgrade.Root, MassUpgrade.FileName), Token), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_feed_that_does_not_answer_is_an_error_and_a_package_without_version_is_left()
    {
        _feedProblem = "The feed Shop wants a login.";
        var upgrade = Upgrade("qa");
        var runner = Runner();
        Assert.Equal(UpgradeEnd.NeedsUser, await runner.RunAsync(upgrade, Token));
        Assert.Equal(_feedProblem, upgrade.Jobs[0].Message);

        _feedProblem = null;
        await PushedByOthersAsync("qa", "Extra.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.Extensions.Gone" Version="11.0.0" /></ItemGroup></Project>""");
        await runner.StartOverAsync(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Contains("\"Microsoft.Extensions.Gone\" Version=\"11.0.0\"", await OnGitHubAsync("Extra.csproj", "ABC-123/qa"), StringComparison.Ordinal);
        Assert.Contains("**Left as they were**, without a 12.x in the package sources: `Microsoft.Extensions.Gone`", _github.Opened[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stops_after_the_first_repository_when_asked()
    {
        await AddRepositoryAsync("shop/stock", "master");
        var upgrade = Upgrade("qa", "main", "shop/stock:master");
        upgrade.StopsAfterFirst = true;
        var runner = Runner();
        Assert.Equal(UpgradeEnd.AfterFirst, await runner.RunAsync(upgrade, Token));
        Assert.Equal(2, _github.Opened.Count);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.Equal(3, _github.Opened.Count);
    }

    [Fact]
    public async Task Skips_and_deletes_only_what_is_its_own()
    {
        NeedsFix("qa");
        var upgrade = Upgrade("qa", "main");
        var runner = Runner();
        await runner.RunAsync(upgrade, Token);
        runner.Skip(upgrade, upgrade.Jobs[0]);
        Assert.Equal(UpgradeEnd.Finished, await runner.RunAsync(upgrade, Token));
        Assert.True(Directory.Exists(upgrade.FolderOf(upgrade.Jobs[0])));
        await File.WriteAllTextAsync(Path.Combine(Work, "mine.txt"), "x", Token);
        await File.WriteAllTextAsync(Path.Combine(upgrade.Root, "notes.txt"), "x", Token);
        MassUpgradeRunner.DeleteAll(upgrade);
        Assert.Equal(["notes.txt"], Directory.EnumerateFileSystemEntries(upgrade.Root).Select(Path.GetFileName));
        Assert.True(File.Exists(Path.Combine(Work, "mine.txt")));
    }
}

/// <summary>The tool itself, from the list to the last pull request.</summary>
public sealed partial class MassUpgradeRunnerTests
{
    private MassUpgradeViewModel Tool(Services.ToolHost host, params string[] sdks)
    {
        var dotnet = Substitute.For<DotnetStream>();
        dotnet.RunAsync(Arg.Any<string?>(), Arg.Any<IReadOnlyList<string>>(), Arg.Any<CancellationToken>()).Returns(new CliResult(0, string.Concat(sdks.Select(s => $"{s} [/usr/lib/dotnet/sdk]\n")), string.Empty));
        dotnet.StreamAsync(default, default!, default, default!, default).ReturnsForAnyArgs(c => _dotnet.StreamAsync(c.ArgAt<string?>(0), c.ArgAt<IReadOnlyList<string>>(1), c.ArgAt<TimeSpan>(2), c.ArgAt<Action<string, bool>>(3), c.ArgAt<CancellationToken>(4)));
        var packages = Substitute.For<IPackageSource>();
        packages.GetPackageAsync(default!, default!, default).ReturnsForAnyArgs(c => new PackageLookup(new FeedPackage(c.ArgAt<string>(0),
            [Version("11.0.5"), Version("12.0.2"), Version("12.0.1"), Version("12.1.0-rc.1"), Version("13.0.0")]), []));
        return new MassUpgradeViewModel(host, _github, _git, dotnet, packages, null, Remote, (_, _) => Task.CompletedTask);

        static PackageVersionInfo Version(string version) => new(NuGetVersion.Parse(version), true, null, []);
    }

    private static async Task UntilAsync(Func<bool> isTrue)
    {
        for (var i = 0; i < 1200 && !isTrue(); i++)
        {
            await Task.Delay(50, Token);
        }

        Assert.True(isTrue());
    }

    [Fact]
    public Task Goes_from_the_list_to_the_pull_requests() => SingleThread.RunAsync(async () =>
    {
        await AddRepositoryAsync("shop/stock", "ABC-123/main");
        await AddRepositoryAsync("shop/web");
        _github.ReadOnly.Add("shop/web");
        NeedsFix("qa");
        var host = TestHost.Answering(out var answers, out _);
        using var tool = Tool(host, "12.0.103", "12.0.101", "13.0.100-rc.1");
        await tool.StartAsync();
        Assert.Equal(["net12.0", "net11.0", "net10.0", "net9.0", "net8.0"], tool.Targets.Select(t => t.Framework));
        Assert.Equal(("net12.0", "12.0.103", "shop"), (tool.Target!.Framework, tool.Target.Sdk, tool.SelectedOwner));
        Assert.Equal(0, _github.FilesRead);

        (tool.Prefix, tool.WorkFolder) = ("ABC-123", Work);
        await tool.FindAsync();
        await UntilAsync(() => !tool.IsBusy);

        // Three branches with the same two projects: each text is asked once.
        Assert.Equal(6, _github.FilesRead);
        Assert.Equal([("main", true), ("prod", true), ("qa", true)], tool.Branches.Select(b => (b.Name, b.IsPicked)));
        Assert.Equal("shop/orders", Assert.Single(tool.Rows).Name);
        Assert.Equal(["qa · 11", "prod · 11", "main · 11"], tool.Rows[0].Branches.Select(b => b.Text));
        Assert.Equal(("https://github.com/shop/orders", 11), (tool.Rows[0].Url, tool.Rows[0].Oldest));
        tool.SelectedChoice = tool.Choices.Single(c => c.Key == MassRepositoryRow.Blocked);
        Assert.Equal(["It already has a branch ABC-123/main.", "You can't push to this repository."], tool.Rows.Select(r => r.Note));

        tool.Target = tool.Targets.Single(t => t.Framework == "net10.0");
        Assert.False(tool.CanStart);
        tool.Target = tool.Targets[0];
        tool.Branches.Single(b => b.Name == "prod").IsPicked = false;
        await UntilAsync(() => tool.CanStart);
        Assert.Equal("Upgrade 2 branches...", tool.StartText);

        // Nothing is on the disk before the question is answered.
        tool.AskCommand.Execute(null);
        Assert.Equal("Upgrade 2 branches of 1 repository to .NET 12?", tool.Question!.Title);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Work));
        await tool.GoCommand.ExecuteAsync(null);
        var run = tool.Run!;
        Assert.Equal(("qa", true, false), (run.Selected!.Job.Branch, run.CanAct, run.IsRunning));
        Assert.Equal("CS0619", Assert.Single(run.Findings).Title);
        await UntilAsync(() => run.HasChanges);

        // It says so when the app is opened again, with the correction made meanwhile.
        await File.WriteAllTextAsync(Path.Combine(run.Upgrade.FolderOf(run.Selected.Job), "Cart.cs"), "class Cart; // fixed\n", Token);
        using var again = Tool(host, "12.0.103");
        await again.StartAsync();
        run = again.Run!;
        Assert.True(run.CanAct);
        await run.RetryCommand.ExecuteAsync(null);
        Assert.Equal(["ABC-123/qa > qa", "ABC-123/main > main"], _github.Opened.Select(o => o.Split('\n')[0]));
        Assert.Contains("\"Microsoft.EntityFrameworkCore\" Version=\"12.0.2\"", await OnGitHubAsync("Shop.csproj", "ABC-123/qa"), StringComparison.Ordinal);
        Assert.Equal("Done: 2 pull requests opened.", run.Verdict);

        // Nothing is left to ask about.
        await again.CloseRunCommand.ExecuteAsync(null);
        Assert.Null(again.Run);
        Assert.Empty(answers.Asked);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Work));
    });

    [Fact]
    public Task Leaves_out_what_failed_and_deletes_it_only_when_told() => SingleThread.RunAsync(async () =>
    {
        NeedsFix("qa", "prod", "main");
        var host = TestHost.Answering(out var answers, out _);
        using var tool = Tool(host, "12.0.103");
        await tool.StartAsync();
        (tool.Prefix, tool.WorkFolder) = ("fix", Work);
        await tool.FindAsync();
        await UntilAsync(() => tool.CanStart);
        tool.AskCommand.Execute(null);
        await tool.GoCommand.ExecuteAsync(null);
        await tool.Run!.SkipRepositoryCommand.ExecuteAsync(null);
        Assert.All(tool.Run.Rows, r => Assert.Equal("left out", r.StateText));
        Assert.Empty(_github.Opened);

        // Keep them, then delete them.
        await tool.CloseRunCommand.ExecuteAsync(null);
        Assert.Contains("1 branch has files here", Assert.Single(answers.Asked), StringComparison.Ordinal);
        var folder = Assert.Single(Directory.GetDirectories(Work));
        Assert.True(Directory.Exists(Path.Combine(folder, "shop.orders", "qa")));
        Assert.Null(tool.Run);
    });
}

public sealed class MassUpgradeTests
{
    [Theory]
    [InlineData("ABC-123", true)]
    [InlineData("fix/", true)]
    [InlineData("team/fix", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("-x", false)]
    [InlineData("a..b", false)]
    [InlineData(".x", false)]
    [InlineData("x.lock", false)]
    [InlineData("a:b", false)]
    [InlineData("/x", false)]
    public void Takes_only_prefixes_git_takes(string prefix, bool isFine) => Assert.Equal(isFine, MassUpgrade.WhyNotPrefix(prefix) is null);

    [Theory]
    [InlineData("fix/master", "master,qa", true)]
    [InlineData("fix/master", "master,fix", false)]
    [InlineData("fix/master", "Fix/Master", false)]
    [InlineData("fix/release", "fix/release/2.0", false)]
    [InlineData("fix/master", "fixes,fix/qa", true)]
    public void Knows_the_branches_that_cannot_be_side_by_side(string name, string branches, bool isFine) =>
        Assert.Equal(isFine, MassUpgrade.WhyNotBranch(name, branches.Split(',')) is null);

    [Fact]
    public void Folders_stay_inside_and_never_repeat()
    {
        var work = Directory.CreateTempSubdirectory("devtoolshub-mass").FullName;
        try
        {
            var upgrade = MassUpgrade.Create(work, 12, "team/fix/", "12.0.100", [("shop/orders", "release/1"), ("shop/orders", "release-1"), ("shop/..", ".."), ("shop/orders", ".git")]);
            Assert.Equal("team/fix/release/1", upgrade.Jobs[0].NewBranch);
            Assert.Equal(4, upgrade.Jobs.Select(upgrade.FolderOf).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(upgrade.Jobs, j => Assert.StartsWith(upgrade.Root + Path.DirectorySeparatorChar, upgrade.FolderOf(j), StringComparison.Ordinal));
            upgrade.Jobs.RemoveAt(2);
            upgrade.Save();
            Assert.NotNull(MassUpgrade.Load(upgrade.Root));
            Assert.NotEqual(upgrade.Root, MassUpgrade.Create(work, 12, "team/fix", "12.0.100", []).Root);

            // A file someone changed can't have the app delete a folder of somewhere else.
            upgrade.Jobs[0].Folder = "../../documents/x";
            upgrade.Save();
            Assert.Null(MassUpgrade.Load(upgrade.Root));
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    [Fact]
    public void Reads_the_framework_of_a_branch_from_its_files()
    {
        static string Project(string property, string packages = "") => $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{property}</PropertyGroup><ItemGroup>{packages}</ItemGroup></Project>";
        var read = RemoteFrameworks.Read(new Dictionary<string, string?>
        {
            ["src/Api/Api.csproj"] = Project("<TargetFrameworks>net10.0;net11.0</TargetFrameworks>"),
            ["src/Web/Web.csproj"] = Project(string.Empty),
            ["src/Directory.Build.props"] = "<Project><PropertyGroup><Net>net12.0</Net><TargetFramework>$(Net)</TargetFramework></PropertyGroup></Project>",
            ["tests/Tests.csproj"] = Project("<TargetFramework>net12.0</TargetFramework>", "<PackageReference Include=\"xunit.v3\" />"),
        });
        Assert.Equal((11, 3, true, false), (read.Oldest, read.Projects, read.HasTests, read.IsPartial));
        Assert.Equal((BranchState.Behind, BranchState.UpToDate), (read.StateFor(12), read.StateFor(11)));

        Assert.Equal(BranchState.NoProjects, RemoteFrameworks.Read(new Dictionary<string, string?>()).StateFor(12));
        Assert.Equal(BranchState.OtherFramework, RemoteFrameworks.Read(new Dictionary<string, string?> { ["a.csproj"] = Project("<TargetFramework>net48</TargetFramework>") }).StateFor(12));

        // What couldn't be read is never up to date.
        Assert.Equal(BranchState.Unknown, RemoteFrameworks.Read(new Dictionary<string, string?> { ["a.csproj"] = null }).StateFor(12));
        Assert.Equal(BranchState.Unknown, RemoteFrameworks.Read(new Dictionary<string, string?> { ["a.csproj"] = Project("<TargetFramework>$(Elsewhere)</TargetFramework>") }).StateFor(12));
        Assert.Equal(BranchState.Unknown, RemoteFrameworks.Unread.StateFor(12));
    }
}
