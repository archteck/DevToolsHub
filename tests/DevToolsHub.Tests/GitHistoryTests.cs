using DevToolsHub.Abstractions;
using System.Text;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public sealed class GitHistoryParserTests
{
    private static readonly GitChangedFile s_file = new("a.cs", null, GitFileChange.Modified, 1, 1);

    [Fact]
    public void Reads_commits_with_their_parents_and_refs()
    {
        var commits = GitHistoryParser.ParseLog(
            "aaaa\u001fa\u001fbbbb cccc\u001fAna\u001f1766222100\u001fHEAD -> main, tag: v1.0, origin/main, origin/HEAD\u001fMerge x\0"
            + "bbbb\u001fb\u001f\u001fRui\u001f1766222000\u001f\u001f\0");
        Assert.Equal(["main", "v1.0", "origin/main"], commits[0].Refs);
        Assert.True(commits[0].IsMerge);
        Assert.Empty(commits[1].Parents);
        Assert.Equal(string.Empty, commits[1].Subject);
    }

    [Fact]
    public void Numbers_the_lines_and_marks_what_was_left_out()
    {
        var patch = GitHistoryParser.ParsePatch(
            "diff --git a/a.cs b/a.cs\n--- a/a.cs\n+++ b/a.cs\n@@ -10,3 +10,3 @@ class Shop\n same\n--- old text\n+++ new text\n same\n@@ -30 +30,2 @@\n last\n+more\n\\ No newline at end of file\n", s_file);
        Assert.Null(patch.Note);
        Assert.Equal(["⋯ class Shop", "same", "-- old text", "++ new text", "same", "⋯", "last", "more", "(no new line at the end of the file)"], patch.Lines.Select(l => l.Text));
        Assert.Equal((DiffKind.Removed, 11, null), (patch.Lines[2].Kind, patch.Lines[2].OldNumber, patch.Lines[2].NewNumber));
        Assert.Equal((DiffKind.Added, null, 31), (patch.Lines[7].Kind, patch.Lines[7].OldNumber, patch.Lines[7].NewNumber));
        Assert.NotNull(patch.Lines[2].Segments);
    }

    [Fact]
    public void Says_why_there_is_nothing_to_show()
    {
        Assert.Contains("binary", GitHistoryParser.ParsePatch("Binary files a/x and b/x differ\n", s_file).Note, StringComparison.Ordinal);
        Assert.Equal("Only the name changed.", GitHistoryParser.ParsePatch("rename to b\n", s_file with { Change = GitFileChange.Renamed }).Note);
        Assert.Equal("Only spaces changed.", GitHistoryParser.ParsePatch(string.Empty, s_file, ignoreWhitespace: true).Note);
        Assert.Contains("line endings", GitHistoryParser.ParsePatch("@@ -1 +1 @@\n-a\r\n+a\n", s_file).Note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_diff_is_cut()
    {
        var patch = GitHistoryParser.ParsePatch("@@ -0,0 +1,9000 @@\n" + string.Concat(Enumerable.Repeat("+x\n", 9000)), s_file);
        Assert.Equal(5000, patch.Lines.Count);
        Assert.Contains("Too long", patch.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Lines_in_an_old_code_page_keep_their_accents() =>
        Assert.Equal("opção\nopção", GitRunner.Decode([.. Encoding.UTF8.GetBytes("opção\n"), .. Encoding.Latin1.GetBytes("opção")]));
}

/// <summary>With the real git, in a temporary repository.</summary>
public sealed class GitHistoryTests : IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private readonly string _root = Directory.CreateTempSubdirectory("devtoolshub-history").FullName;
    private readonly GitRunner _git = new();
    private readonly GitHistory _history = new(new GitRunner());

    private string Repo => Path.Combine(_root, "Shop");

    private async Task GitAsync(params string[] arguments)
    {
        var result = await _git.RunAsync(Repo, ["-c", "user.name=Ana", "-c", "user.email=ana@example.com", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", .. arguments],
            s_timeout, TestContext.Current.CancellationToken);
        Assert.True(result is { Success: true }, $"git {string.Join(' ', arguments)}: {result?.Error}");
    }

    private async Task CommitAsync(string message, params string[] options)
    {
        await GitAsync("add", "-A");
        await GitAsync(["commit", "-m", message, .. options]);
    }

    private Task WriteAsync(string file, string text) => File.WriteAllTextAsync(Path.Combine(Repo, file), text, TestContext.Current.CancellationToken);

    private async Task<GitLog> LogAsync(string revision = "HEAD", GitSearchKind kind = GitSearchKind.Message, string search = "", int skip = 0) =>
        await _history.LogAsync(Repo, revision, kind, search, skip, TestContext.Current.CancellationToken);

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Repo);
        await GitAsync("init", "--initial-branch=main");
        Assert.True(await LogAsync() is { Error: null, Commits.Count: 0 });

        await WriteAsync("Preço [1].cs", "one\ntwo\nthree\nfour\nfive\n");
        await WriteAsync("logo.bin", "\0\u0001\u0002");
        await CommitAsync("First commit");
        await GitAsync("mv", "Preço [1].cs", "Price.cs");
        await WriteAsync("Price.cs", "one\ntwo\n3\nfour\nfive\n");
        File.Delete(Path.Combine(Repo, "logo.bin"));
        await CommitAsync("Rename the price\n\nBecause of the accents.", "--author=Rui <rui@example.com>");
        await GitAsync("switch", "-c", "feature/vat");
        await WriteAsync("Vat.cs", "vat\n");
        await CommitAsync("Add VAT");
        await GitAsync("switch", "main");
        await WriteAsync("Price.cs", "one\n  two\n3\nfour\nfive\n");
        await CommitAsync("Indent");
        await GitAsync("merge", "--no-ff", "-m", "Merge VAT", "feature/vat");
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

    [Fact]
    public async Task Finds_commits_by_branch_message_hash_author_and_file()
    {
        var all = await LogAsync();
        Assert.Null(all.Error);
        Assert.Equal(5, all.Commits.Count);
        Assert.Equal("Merge VAT", all.Commits[0].Subject);
        Assert.Equal(["Add VAT", "Rename the price", "First commit"], (await LogAsync("refs/heads/feature/vat")).Commits.Select(c => c.Subject));
        Assert.Equal(5, (await LogAsync(GitHistory.AllBranches)).Commits.Count);

        Assert.Equal(["Rename the price"], (await LogAsync(search: "ACCENTS.")).Commits.Select(c => c.Subject));
        Assert.Equal(["First commit"], (await LogAsync(search: all.Commits[^1].Hash[..9])).Commits.Select(c => c.Subject));
        Assert.Equal(["Rename the price"], (await LogAsync(kind: GitSearchKind.Author, search: "rui")).Commits.Select(c => c.Subject));
        Assert.Equal(["Add VAT"], (await LogAsync(kind: GitSearchKind.File, search: "vat")).Commits.Select(c => c.Subject));
        Assert.Empty((await LogAsync(search: "--all")).Commits);
        Assert.NotNull((await LogAsync("refs/heads/none")).Error);
        await Assert.ThrowsAsync<ArgumentException>(() => LogAsync("--output=x"));
    }

    [Fact]
    public async Task Shows_what_each_commit_changed()
    {
        var token = TestContext.Current.CancellationToken;
        var commits = (await LogAsync()).Commits.ToDictionary(c => c.Subject);

        var first = await _history.DetailsAsync(Repo, commits["First commit"], token);
        Assert.Equal(["Preço [1].cs", "logo.bin"], first.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.All(first.Files, f => Assert.Equal(GitFileChange.Added, f.Change));
        var price = await _history.PatchAsync(Repo, commits["First commit"], first.Files.Single(f => f.Path != "logo.bin"), cancellationToken: token);
        Assert.Equal(["one", "two", "three", "four", "five"], price.Lines.Select(l => l.Text));

        var rename = await _history.DetailsAsync(Repo, commits["Rename the price"], token);
        Assert.Contains("Because of the accents.", rename.Message, StringComparison.Ordinal);
        var renamed = rename.Files.Single(f => f.Path == "Price.cs");
        Assert.Equal(("Preço [1].cs", GitFileChange.Renamed, 1, 1), (renamed.OldPath, renamed.Change, renamed.Added, renamed.Removed));
        Assert.True(rename.Files.Single(f => f.Path == "logo.bin") is { Change: GitFileChange.Deleted, Added: null });
        var lines = (await _history.PatchAsync(Repo, commits["Rename the price"], renamed, cancellationToken: token)).Lines;
        Assert.Equal(("three", "3"), (lines.Single(l => l.Kind == DiffKind.Removed).Text, lines.Single(l => l.Kind == DiffKind.Added).Text));
        Assert.Contains("binary", (await _history.PatchAsync(Repo, commits["Rename the price"], rename.Files.Single(f => f.Path == "logo.bin"), cancellationToken: token)).Note, StringComparison.Ordinal);

        var indent = Assert.Single((await _history.DetailsAsync(Repo, commits["Indent"], token)).Files);
        Assert.Equal("Only spaces changed.", (await _history.PatchAsync(Repo, commits["Indent"], indent, ignoreWhitespace: true, token)).Note);
        Assert.Equal("Vat.cs", Assert.Single((await _history.DetailsAsync(Repo, commits["Merge VAT"], token)).Files).Path);
    }

    [Fact]
    public async Task A_long_output_is_stopped_at_the_limit()
    {
        var result = await _git.RunLimitedAsync(Repo, ["log", "-p"], s_timeout, 100, TestContext.Current.CancellationToken);
        Assert.True(result is { Success: true, Truncated: true, Output.Length: 100 });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _git.RunLimitedAsync(Repo, ["log"], s_timeout, 100, new CancellationToken(true)));
    }

    [Fact]
    public Task The_tool_opens_the_history_and_goes_back() => SingleThread.RunAsync(async () =>
    {
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_root);
        using var vm = new GitReposViewModel(host, new GitRepositories(new GitRunner()));
        await vm.StartAsync();
        await vm.ShowHistoryCommand.ExecuteAsync(vm.Branches.Single(b => b.Name == "feature/vat"));
        var history = vm.History!;
        Assert.Equal(("History of Shop", "feature/vat", "3 commits"), (history.Title, history.SelectedBranch.Name, history.Summary));

        await UntilAsync(() => history.Lines.Count > 0);
        Assert.Equal("Add VAT", history.SelectedCommit!.Subject);
        Assert.Equal("Vat.cs", history.SelectedFile!.PathText);
        Assert.Equal("vat", Assert.Single(history.Lines).Text);

        history.SelectedCommit = history.Commits.Single(c => c.Subject == "Rename the price");
        await UntilAsync(() => history.HasMessage && history.Lines.Count > 1);
        Assert.Equal("Because of the accents.", history.Message);
        Assert.Equal("2 files · +1 −1 lines", history.FilesText);

        history.SearchText = "nothing like it";
        await history.LoadCommand.ExecuteAsync(null);
        Assert.Equal("No commit matches.", history.Summary);
        Assert.False(history.HasCommit);
        Assert.Empty(history.Files);

        vm.GoBackCommand.Execute(null);
        Assert.True(vm.ShowsLists);
        Assert.Equal("Shop", vm.SelectedRepository?.Name);
    });

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(done());
    }
}
