using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using NSubstitute;

namespace DevToolsHub.Tests;

public sealed class GitBranchParserTests
{
    private static string Line(string reference, string head = " ", string upstream = "", string track = "", string time = "1766222100", string symref = "", string worktree = "") =>
        string.Join('\u001f', reference, head, upstream, track, time, "Ana", "abc1234", symref, worktree, "A commit");

    [Fact]
    public void Reads_local_and_remote_branches()
    {
        var branches = GitBranchParser.Parse(string.Join('\n',
            Line("refs/heads/feature/a", "*", "refs/remotes/origin/feature/a", "ahead 1, behind 2", worktree: "/r"),
            Line("refs/heads/old", upstream: "refs/remotes/origin/old", track: "gone"),
            Line("refs/heads/elsewhere", worktree: "/other"),
            Line("refs/remotes/origin/HEAD", symref: "refs/remotes/origin/main"),
            Line("refs/remotes/origin/main"),
            Line("refs/remotes/team/fork/feature/b")), ["origin", "team", "team/fork"]);

        Assert.Equal(["feature/a", "old", "elsewhere", "origin/main", "team/fork/feature/b"], branches.Select(b => b.Name));
        Assert.Equal((true, 1, 2, "origin/feature/a"), (branches[0].IsCurrent, branches[0].Ahead, branches[0].Behind, branches[0].Upstream));
        Assert.Null(branches[0].OtherWorktree);
        Assert.True(branches[1].UpstreamGone);
        Assert.Equal("/other", branches[2].OtherWorktree);
        Assert.Equal("feature/b", branches[4].LocalName);
    }

    [Fact]
    public void Default_branch_is_where_origin_points_then_main_then_master()
    {
        var branches = GitBranchParser.Parse(string.Join('\n', Line("refs/heads/master"), Line("refs/remotes/origin/develop"), Line("refs/remotes/origin/main")), ["origin"]);
        Assert.Equal("refs/remotes/origin/develop", GitBranchParser.DefaultRef("refs/remotes/origin/develop\n", branches));
        Assert.Equal("refs/remotes/origin/main", GitBranchParser.DefaultRef(string.Empty, branches));
        Assert.Equal("refs/heads/master", GitBranchParser.DefaultRef("refs/remotes/origin/gone", branches.Take(1)));
        Assert.Null(GitBranchParser.DefaultRef(string.Empty, []));
    }
}

/// <summary>With the real git: a remote and a clone of it in a temporary folder.</summary>
public sealed class GitBranchesTests : IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private readonly string _root = Directory.CreateTempSubdirectory("devtoolshub-branches").FullName;
    private readonly GitRunner _git = new();
    private readonly GitRepositories _repositories = new(new GitRunner());

    private string Clone => Path.Combine(_root, "work", "Shop");

    private async Task GitAsync(string folder, params string[] arguments)
    {
        var result = await _git.RunAsync(folder, ["-c", "user.name=Ana", "-c", "user.email=ana@example.com", "-c", "commit.gpgsign=false", .. arguments],
            s_timeout, TestContext.Current.CancellationToken);
        Assert.True(result is { Success: true }, $"git {string.Join(' ', arguments)}: {result?.Error}");
    }

    private async Task CommitAsync(string file)
    {
        await File.WriteAllTextAsync(Path.Combine(Clone, file), file, TestContext.Current.CancellationToken);
        await GitAsync(Clone, "add", ".");
        await GitAsync(Clone, "commit", "-m", "Add " + file);
    }

    public async ValueTask InitializeAsync()
    {
        var remote = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(remote);
        Directory.CreateDirectory(Clone);
        await GitAsync(remote, "init", "--bare", "--initial-branch=main");
        await GitAsync(Clone, "init", "--initial-branch=main");
        await GitAsync(Clone, "remote", "add", "origin", remote);
        await CommitAsync("readme.txt");
        await GitAsync(Clone, "push", "-u", "origin", "main");

        // One merged, one with a commit of its own, one only on the remote, one deleted on the remote.
        await GitAsync(Clone, "branch", "merged");
        await GitAsync(Clone, "switch", "-c", "feature/open");
        await CommitAsync("open.txt");
        await GitAsync(Clone, "push", "origin", "feature/open:feature/remote-only", "feature/open:gone");
        await GitAsync(Clone, "branch", "--track", "gone", "origin/gone");
        await GitAsync(Clone, "push", "origin", "--delete", "gone");
        await GitAsync(Clone, "switch", "main");
    }

    public ValueTask DisposeAsync()
    {
        // Git marks its objects read-only, and Windows doesn't delete read-only files.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
        return ValueTask.CompletedTask;
    }

    private async Task<Dictionary<string, GitBranch>> BranchesAsync()
    {
        var list = await _repositories.BranchesAsync(Clone, TestContext.Current.CancellationToken);
        Assert.Null(list.Error);
        Assert.Equal("origin/main", list.DefaultBranch);
        return list.WithoutDuplicates().ToDictionary(b => b.Name);
    }

    [Fact]
    public async Task Lists_every_branch_once_with_its_state()
    {
        var branches = await BranchesAsync();
        Assert.Equal(["feature/open", "gone", "main", "merged", "origin/feature/remote-only"], branches.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("main", branches.Keys.First());
        Assert.True(branches["main"] is { IsCurrent: true, IsDefault: true, IsMerged: false, Upstream: "origin/main" });
        Assert.True(branches["merged"] is { IsMerged: true, Upstream: null });
        Assert.True(branches["gone"] is { UpstreamGone: true, IsMerged: false });
        Assert.True(branches["origin/feature/remote-only"] is { IsRemote: true, Subject: "Add open.txt", Author: "Ana" });
    }

    [Fact]
    public async Task Switches_and_checks_out_a_remote_branch()
    {
        var token = TestContext.Current.CancellationToken;
        var branches = await BranchesAsync();
        Assert.True((await _repositories.SwitchAsync(Clone, branches["feature/open"], token)).Done);
        var outcome = await _repositories.SwitchAsync(Clone, branches["origin/feature/remote-only"], token);
        Assert.True(outcome.Done, outcome.Message);
        var status = (await _repositories.StatusAsync(Clone, token)).Status!;
        Assert.Equal(("feature/remote-only", "origin/feature/remote-only"), (status.Branch, status.Upstream));
        Assert.DoesNotContain("origin/feature/remote-only", (await BranchesAsync()).Keys);
    }

    [Fact]
    public async Task Never_switches_over_uncommitted_changes()
    {
        var token = TestContext.Current.CancellationToken;
        var branches = await BranchesAsync();
        await File.WriteAllTextAsync(Path.Combine(Clone, "readme.txt"), "work in progress", token);
        var outcome = await _repositories.SwitchAsync(Clone, branches["feature/open"], token);
        Assert.False(outcome.Done);
        Assert.Contains("uncommitted", outcome.Message, StringComparison.Ordinal);
        Assert.Equal("main", (await _repositories.StatusAsync(Clone, token)).Status!.Branch);
    }

    [Fact]
    public async Task Deletes_only_merged_branches()
    {
        var token = TestContext.Current.CancellationToken;
        var branches = await BranchesAsync();
        Assert.True((await _repositories.DeleteAsync(Clone, branches["merged"], token)).Done);
        foreach (var name in new[] { "main", "feature/open", "gone", "origin/feature/remote-only" })
        {
            Assert.False((await _repositories.DeleteAsync(Clone, branches[name], token)).Done, name);
        }

        Assert.Equal(["feature/open", "gone", "main", "origin/feature/remote-only"], (await BranchesAsync()).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public Task The_tool_shows_the_branches_and_finds_a_repository_by_any_of_them() => SingleThread.RunAsync(async () =>
    {
        var host = TestHost.Memory();
        host.Workspace.SetFolder(Path.Combine(_root, "work"));
        var vm = new GitReposViewModel(host, _repositories);
        await vm.StartAsync();

        var row = Assert.Single(vm.Repositories);
        Assert.Same(row, vm.SelectedRepository);
        Assert.Equal("4 local · 2 remote", row.BranchCountText);
        Assert.Equal(5, vm.Branches.Count);
        Assert.Equal("4 local · 1 only on the remote · 1 merged into origin/main", vm.BranchSummary);

        vm.SelectedBranchFilter = "Merged";
        Assert.Equal("merged", Assert.Single(vm.Branches).Name);
        vm.SelectedBranchFilter = GitReposViewModel.BranchFilters[0];

        vm.FilterText = "remote-only";
        Assert.Single(vm.Repositories);
        vm.FilterText = "nothing like it";
        Assert.Empty(vm.Repositories);
        Assert.Empty(vm.Branches);
        vm.FilterText = string.Empty;

        await vm.SwitchBranchCommand.ExecuteAsync(vm.Branches.FirstOrDefault(b => b.Name == "feature/open")
            ?? new BranchRowViewModel((await BranchesAsync())["feature/open"], row.Status, null, string.Empty));
        Assert.Equal("feature/open", row.Branch);
        Assert.Equal("feature/open", Assert.Single(vm.Branches, b => b.IsCurrent).Name);
        Assert.False(row.HasNote);
    });

    /// <summary>The real git, with every command written down.</summary>
    private sealed class RecordingGit : IGitRunner
    {
        private readonly GitRunner _git = new();

        public List<IReadOnlyList<string>> Commands { get; } = [];

        public Task<GitResult?> RunAsync(string repository, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            lock (Commands)
            {
                Commands.Add(arguments);
            }

            return _git.RunAsync(repository, arguments, timeout, cancellationToken);
        }
    }

    private async Task<string> RefsAsync(string folder) =>
        (await _git.RunAsync(folder, ["for-each-ref"], s_timeout, TestContext.Current.CancellationToken))!.Output;

    [Fact]
    public Task Deletes_only_after_asking_and_never_on_the_remote() => SingleThread.RunAsync(async () =>
    {
        var remote = Path.Combine(_root, "remote.git");
        await GitAsync(Clone, "push", "-u", "origin", "merged");
        var before = await RefsAsync(remote);
        Assert.Contains("refs/heads/merged", before, StringComparison.Ordinal);

        var git = new RecordingGit();
        var dialogs = Substitute.For<IDialogService>();
        var memory = TestHost.Memory();
        var host = new ToolHost(new HubSettingsStore(Path.Combine(_root, "settings.json")), dialogs, memory.Clipboard, memory.Notifier, memory.Shortcuts);
        host.Workspace.SetFolder(Path.Combine(_root, "work"));
        using var vm = new GitReposViewModel(host, new GitRepositories(git));
        await vm.StartAsync();
        bool Deletes(IReadOnlyList<string> c) => c.Any(a => a is "-d" or "-D" or "--delete");

        // Cancelled, then closed without an answer.
        foreach (var answer in new[] { 1, -1 })
        {
            dialogs.ChooseAsync(default!, default!, default!).ReturnsForAnyArgs(answer);
            await vm.DeleteBranchCommand.ExecuteAsync(vm.Branches.Single(b => b.Name == "merged"));
            Assert.Contains(vm.Branches, b => b.Name == "merged");
            Assert.DoesNotContain(git.Commands, Deletes);
        }

        dialogs.ChooseAsync(default!, default!, default!).ReturnsForAnyArgs(0);
        await vm.DeleteBranchCommand.ExecuteAsync(vm.Branches.Single(b => b.Name == "merged"));
        Assert.DoesNotContain(vm.Branches, b => b.Name == "merged");
        Assert.Equal(["branch", "-d", "--", "merged"], Assert.Single(git.Commands, Deletes));
        await dialogs.ReceivedWithAnyArgs(3).ChooseAsync(default!, default!, default!);

        await vm.FetchAllCommand.ExecuteAsync(null);
        await vm.PullAllCommand.ExecuteAsync(null);
        await vm.SwitchBranchCommand.ExecuteAsync(vm.Branches.Single(b => b.Name == "feature/open"));
        await vm.ShowHistoryCommand.ExecuteAsync(null);
        Assert.DoesNotContain(git.Commands, c => c.Any(a => a is "push" or "send-pack" or "update-ref"));
        Assert.Equal(before, await RefsAsync(remote));
    });

    [Fact]
    public async Task Fetch_keeps_local_tags_and_branches_whatever_the_configuration_says()
    {
        var token = TestContext.Current.CancellationToken;
        await GitAsync(Clone, "tag", "only-here");
        await GitAsync(Clone, "config", "fetch.pruneTags", "true");
        await GitAsync(Clone, "push", "origin", "--delete", "feature/remote-only");
        await GitAsync(Clone, "update-ref", "refs/remotes/origin/feature/remote-only", "main");
        Assert.True((await _repositories.FetchAsync(Clone, token))!.Success);
        var refs = await RefsAsync(Clone);
        Assert.Contains("refs/tags/only-here", refs, StringComparison.Ordinal);
        Assert.DoesNotContain("origin/feature/remote-only", refs, StringComparison.Ordinal);

        await GitAsync(Clone, "config", "--add", "remote.origin.fetch", "+refs/tags/*:refs/tags/*");
        Assert.True((await _repositories.FetchAsync(Clone, token))!.Success);
        Assert.Equal(refs, await RefsAsync(Clone));

        await GitAsync(Clone, "config", "--add", "remote.origin.fetch", "+refs/*:refs/*");
        var mirror = await _repositories.FetchAsync(Clone, token);
        Assert.False(mirror!.Success);
        Assert.Contains("mirror", mirror.FirstLine, StringComparison.Ordinal);
        Assert.Equal(refs, await RefsAsync(Clone));
    }
}
