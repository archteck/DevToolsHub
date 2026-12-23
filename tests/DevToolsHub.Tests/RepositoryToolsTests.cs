using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>Plays git: answers by the first argument, records every call.</summary>
internal sealed class FakeGit : IGitRunner
{
    public List<(string Repository, string Command)> Calls { get; } = [];

    public Func<string, IReadOnlyList<string>, GitResult?> Answer { get; set; } = (_, _) => new GitResult(0, string.Empty, string.Empty);

    public Task<GitResult?> RunAsync(string repository, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        lock (Calls)
        {
            Calls.Add((repository, string.Join(' ', arguments)));
        }

        return Task.FromResult(Answer(repository, arguments));
    }
}

public sealed class WorkspaceTests
{
    [Fact]
    public void Same_folder_with_a_trailing_separator_changes_nothing()
    {
        var saved = new List<string?>();
        var folder = Path.GetTempPath();
        var workspace = new Workspace(null, saved.Add);
        var raised = 0;
        workspace.FolderChanged += (_, _) => raised++;
        workspace.SetFolder(folder);
        workspace.SetFolder(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar);
        workspace.SetFolder("  " + Path.TrimEndingDirectorySeparator(folder) + "  ");
        Assert.Equal(1, raised);
        Assert.Single(saved);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), workspace.Folder);
    }

    [Fact]
    public void A_tool_folder_becomes_the_workspace_only_when_there_is_none()
    {
        var workspace = new Workspace();
        var own = Path.Combine(Path.GetTempPath(), "repos-a");
        Assert.Equal(own, workspace.Adopt(own));
        Assert.True(Workspace.SamePath(own, workspace.Folder));
        Assert.True(Workspace.SamePath(own, workspace.Adopt(Path.Combine(Path.GetTempPath(), "repos-b"))));
        Assert.Null(new Workspace().Adopt(null));
    }
}

public sealed class GitStatusTests
{
    private const string Porcelain = """
        # branch.oid 1234567890abcdef
        # branch.head feature/csv-import
        # branch.upstream origin/feature/csv-import
        # branch.ab +2 -3
        1 M. N... 100644 100644 100644 aaa bbb src/a.cs
        1 .M N... 100644 100644 100644 aaa bbb src/b.cs
        1 MM N... 100644 100644 100644 aaa bbb src/c.cs
        2 R. N... 100644 100644 100644 aaa bbb R100 new.cs	old.cs
        u UU N... 100644 100644 100644 100644 aaa bbb ccc conflict.cs
        ? notes.txt
        ? more.txt
        """;

    [Fact]
    public void Porcelain_v2_gives_branch_upstream_and_counts()
    {
        var status = GitStatus.Parse(Porcelain);
        Assert.Equal("feature/csv-import", status.Branch);
        Assert.Equal("origin/feature/csv-import", status.Upstream);
        Assert.Equal(2, status.Ahead);
        Assert.Equal(3, status.Behind);
        Assert.Equal(3, status.Staged);
        Assert.Equal(2, status.Changed);
        Assert.Equal(1, status.Conflicts);
        Assert.Equal(2, status.Untracked);
        Assert.False(status.IsClean);
    }

    [Fact]
    public void Detached_head_without_upstream()
    {
        var status = GitStatus.Parse("# branch.oid abc\n# branch.head (detached)\n");
        Assert.True(status.Detached);
        Assert.False(status.HasUpstream);
        Assert.True(status.IsClean);
    }

    [Theory]
    [InlineData("# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -2\n", null)]
    [InlineData("# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -2\n? new.txt\n", null)]
    [InlineData("# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -0\n", "Already up to date.")]
    [InlineData("# branch.head main\n# branch.upstream origin/main\n# branch.ab +1 -2\n", "Has local commits and new remote ones: merge or rebase it yourself.")]
    [InlineData("# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -2\n1 .M N... 1 1 1 a b f.cs\n", "Has uncommitted changes.")]
    [InlineData("# branch.head main\n# branch.ab +0 -2\n", "The branch has no upstream.")]
    [InlineData("# branch.head (detached)\n", "Detached HEAD: not on a branch.")]
    public void Pull_all_only_fast_forwards_what_has_nothing_in_the_way(string porcelain, string? reason) =>
        Assert.Equal(reason, GitRepositories.WhyNotPull(GitStatus.Parse(porcelain)));

    [Fact]
    public async Task Pull_runs_git_only_when_it_is_safe()
    {
        var git = new FakeGit();
        var repos = new GitRepositories(git);
        var dirty = GitStatus.Parse("# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -1\n1 .M N... 1 1 1 a b f.cs\n");
        var outcome = await repos.PullAsync("/r", dirty, TestContext.Current.CancellationToken);
        Assert.False(outcome.Pulled);
        Assert.Empty(git.Calls);

        var behind = GitStatus.Parse("# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -3\n");
        outcome = await repos.PullAsync("/r", behind, TestContext.Current.CancellationToken);
        Assert.True(outcome.Pulled);
        Assert.Equal("Pulled 3 commits.", outcome.Message);
        Assert.Equal("pull --ff-only --no-prune --quiet", Assert.Single(git.Calls, c => !c.Command.StartsWith("config", StringComparison.Ordinal)).Command);
    }
}

public sealed class GitReposViewModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("devtoolshub-repos").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public Task Scans_the_workspace_and_pulls_only_the_safe_repositories() => SingleThread.RunAsync(async () =>
    {
        foreach (var name in new[] { "Api", "Legacy", Path.Combine("group", "Tools") })
        {
            Directory.CreateDirectory(Path.Combine(_root, name, ".git"));
            Directory.CreateDirectory(Path.Combine(_root, name, "src"));
        }

        Directory.CreateDirectory(Path.Combine(_root, "Api", "node_modules", "x", ".git"));
        var git = new FakeGit
        {
            Answer = (repo, args) => (Path.GetFileName(repo), args[0]) switch
            {
                (_, "log") => new GitResult(0, "1766222100\u001fA commit", string.Empty),
                ("Api", "status") => new GitResult(0, "# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -2\n", string.Empty),
                ("Legacy", "status") => new GitResult(0, "# branch.head main\n# branch.upstream origin/main\n# branch.ab +0 -1\n1 .M N... 1 1 1 a b f.cs\n", string.Empty),
                ("Tools", "status") => new GitResult(128, string.Empty, "fatal: not a git repository"),
                _ => new GitResult(0, string.Empty, string.Empty),
            },
        };
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_root);
        var vm = new GitReposViewModel(host, new GitRepositories(git));
        await vm.StartAsync();

        Assert.Equal(["Api", "group/Tools", "Legacy"], vm.Repositories.Select(r => r.Name));
        Assert.Contains("3 repositories · 1 with changes · 2 behind", vm.Summary, StringComparison.Ordinal);
        Assert.Equal("fatal: not a git repository", vm.Repositories[1].Error);
        Assert.True(vm.Repositories[0].CanPull);
        Assert.False(vm.Repositories[2].CanPull);

        vm.SelectedFilter = "With changes";
        Assert.Equal(["Legacy"], vm.Repositories.Select(r => r.Name));
        vm.SelectedFilter = "All";

        await vm.PullAllCommand.ExecuteAsync(null);
        var pulls = git.Calls.Where(c => c.Command.StartsWith("pull", StringComparison.Ordinal)).ToList();
        Assert.Equal("Api", Path.GetFileName(Assert.Single(pulls).Repository));
    });
}

public sealed class SecretScannerTests
{
    private static List<SecretFinding> Scan(string text) => [.. SecretScanner.ScanText("/r/appsettings.json", text)];

    [Fact]
    public void Finds_passwords_keys_and_tokens()
    {
        var findings = Scan("""
            {
              "ConnectionStrings": { "Db": "Server=sql.example.com;Database=Shop;User Id=app;Password=Summer2026!" },
              "Payments": { "ApiKey": "pk_live_51HxExampleNotReal0000", "BaseUrl": "https://pay.example.com" },
              "Storage": "DefaultEndpointsProtocol=https;AccountName=x;AccountKey=bm90LWEtcmVhbC1rZXktanVzdC1hbi1leGFtcGxlLWZvci10ZXN0cw==",
              "GitHub": { "Token": "ghp_0123456789abcdefghijABCDEFGHIJ012345" }
            }
            """);
        Assert.Equal([SecretKind.ConnectionStringPassword, SecretKind.SecretSetting, SecretKind.KnownKey, SecretKind.SecretSetting],
            findings.Select(f => f.Kind));
        Assert.Equal([2, 3, 4, 5], findings.Select(f => f.Line));
        Assert.All(findings, f => Assert.DoesNotContain("Summer2026", f.MaskedValue, StringComparison.Ordinal));
        Assert.Equal("Sum•••••• (11)", findings[0].MaskedValue);
    }

    [Fact]
    public void Leaves_placeholders_and_harmless_settings_alone()
    {
        var findings = Scan("""
            {
              "A": "Server=#{SqlServer}#;Database=Shop;User Id=#{SqlUser}#;Password=#{SqlPassword}#",
              "B": "Server=.;Database=Shop;Trusted_Connection=True",
              "C": "Server=.;Database=Shop;User Id=sa;Password=$(SqlPassword)",
              "D": "Server=.;Database=Shop;User Id=sa;Password=;",
              "ApiKey": "__ApiKey__",
              "ClientSecret": "",
              "Password": "${DB_PASSWORD}",
              "TokenLifetime": "01:00:00",
              "TokenEndpoint": "https://login.example.com/token",
              "RequirePassword": "true",
              "PasswordLength": "12",
              "UserSecretsId": "d3b07384-d113-4ec2-a5e9-0f1b6a1c2d3e"
            }
            """);
        Assert.Empty(findings);
    }

    [Fact]
    public void Reads_web_config_and_env_files()
    {
        var config = SecretScanner.ScanText("/r/Web.config", """
            <connectionStrings>
              <add name="Shop" connectionString="Data Source=SQL01;User ID=sa;Password=P@ssw0rd123" providerName="System.Data.SqlClient" />
            </connectionStrings>
            <appSettings>
              <add key="SmtpPassword" value="mail-secret-99" />
              <add key="SmtpHost" value="smtp.example.com" />
            </appSettings>
            """).ToList();
        Assert.Equal(["Shop", "SmtpPassword"], config.Select(f => f.Name));
        Assert.Equal(SecretKind.ConnectionStringPassword, config[0].Kind);

        var env = SecretScanner.ScanText("/r/.env", "# comment\nSMTP_PASSWORD=mail-pass-1234\nAPI_URL=https://api.example.com\nexport API_TOKEN=\"abcd1234efgh\"\n").ToList();
        Assert.Equal(["SMTP_PASSWORD", "API_TOKEN"], env.Select(f => f.Name));
    }

    [Theory]
    [InlineData("appsettings.json", true)]
    [InlineData("appsettings.Development.json", true)]
    [InlineData("Web.Release.config", true)]
    [InlineData(".env", true)]
    [InlineData(".env.local", true)]
    [InlineData("launchSettings.json", true)]
    [InlineData("FolderProfile.pubxml", true)]
    [InlineData("package.json", false)]
    [InlineData("Program.cs", false)]
    public void Reads_only_configuration_files(string name, bool expected) => Assert.Equal(expected, SecretScanner.IsCandidate(name));

    [Fact]
    public async Task Marks_the_findings_in_files_that_git_keeps()
    {
        var git = new FakeGit { Answer = (_, _) => new GitResult(0, "src/appsettings.json\0README.md\0", string.Empty) };
        var repo = Path.Combine(Path.GetTempPath(), "shop");
        IReadOnlyList<SecretFinding> findings =
        [
            new(Path.Combine(repo, "src", "appsettings.json"), 3, SecretKind.SecretSetting, "ApiKey", "x", "x", repo, null),
            new(Path.Combine(repo, ".env"), 1, SecretKind.SecretSetting, "TOKEN", "x", "x", repo, null),
            new(Path.Combine(Path.GetTempPath(), "loose.config"), 1, SecretKind.SecretSetting, "Pwd", "x", "x", null, null),
        ];
        var marked = await new TrackedFiles(git).MarkAsync(findings, TestContext.Current.CancellationToken);
        Assert.Equal([true, false, null], marked.Select(f => f.TrackedByGit));
        Assert.Single(git.Calls);
    }

    [Fact]
    public async Task The_tool_scans_the_workspace_and_masks_the_values()
    {
        var root = Directory.CreateTempSubdirectory("devtoolshub-secrets").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Shop", ".git"));
            Directory.CreateDirectory(Path.Combine(root, "Shop", "bin"));
            await File.WriteAllTextAsync(Path.Combine(root, "Shop", "appsettings.json"), """{ "Smtp": { "Password": "mail-secret-99" } }""", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(root, "Shop", "bin", "appsettings.json"), """{ "Smtp": { "Password": "copied-to-bin" } }""", TestContext.Current.CancellationToken);
            var host = TestHost.Memory();
            host.Workspace.SetFolder(root);
            var vm = new SecretScanViewModel(host, new TrackedFiles(new FakeGit { Answer = (_, _) => new GitResult(0, "appsettings.json\0", string.Empty) }));
            await vm.StartAsync();
            var row = Assert.Single(vm.Findings);
            Assert.Equal("appsettings.json:1", row.FileName);
            Assert.True(row.IsTracked);
            Assert.DoesNotContain("mail-secret-99", row.Masked, StringComparison.Ordinal);
            Assert.False(vm.NoFindings);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class ProjectInventoryTests : IDisposable
{
    private static readonly DateOnly s_today = new(2026, 12, 20);
    private readonly string _root = Directory.CreateTempSubdirectory("devtoolshub-inventory").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("net8.0", SupportState.OutOfSupport)]
    [InlineData("net9.0", SupportState.OutOfSupport)]
    [InlineData("net10.0", SupportState.Supported)]
    [InlineData("net10.0-windows", SupportState.Supported)]
    [InlineData("net48", SupportState.Supported)]
    [InlineData("v4.6.1", SupportState.OutOfSupport)]
    [InlineData("netcoreapp3.1", SupportState.OutOfSupport)]
    [InlineData("netstandard2.0", SupportState.Unknown)]
    [InlineData("net14.0", SupportState.Supported)]
    public void Knows_when_support_ends(string tfm, SupportState state) => Assert.Equal(state, DotnetSupport.Describe(tfm, s_today).State);

    [Fact]
    public void Support_ending_within_six_months_is_a_warning()
    {
        var info = DotnetSupport.Describe("net8.0", new DateOnly(2026, 6, 1));
        Assert.Equal(SupportState.EndingSoon, info.State);
        Assert.Equal(".NET 8 (LTS)", info.Name);
        Assert.Equal(".NET 10 (LTS) (windows)", DotnetSupport.Describe("net10.0-windows", s_today).Name);
    }

    [Fact]
    public void Reads_frameworks_from_props_versions_from_central_packages_and_the_global_json()
    {
        var repo = Path.Combine(_root, "Shop");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Write(Path.Combine(repo, "global.json"), """{ "sdk": { "version": "10.0.100", "rollForward": "latestFeature" } }""");
        Write(Path.Combine(repo, "Directory.Build.props"), "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Write(Path.Combine(repo, "Directory.Packages.props"), """<Project><ItemGroup><PackageVersion Include="Serilog" Version="4.1.0" /></ItemGroup></Project>""");
        Write(Path.Combine(repo, "src", "Shop.Api", "Shop.Api.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup><PackageReference Include="Serilog" /><PackageReference Include="Polly" Version="8.5.0" /></ItemGroup>
              <ItemGroup><ProjectReference Include="..\Shop.Core\Shop.Core.csproj" /></ItemGroup>
            </Project>
            """);
        Write(Path.Combine(repo, "src", "Shop.Core", "Shop.Core.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net8.0;netstandard2.0</TargetFrameworks></PropertyGroup></Project>
            """);
        Write(Path.Combine(repo, "src", "Shop.Core", "obj", "Ignored.csproj"), "<Project />");
        Write(Path.Combine(_root, "Old", "Old.Web.csproj"), """
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup><TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion></PropertyGroup>
              <ItemGroup><Reference Include="Newtonsoft.Json, Version=13.0.0.0, Culture=neutral" /></ItemGroup>
            </Project>
            """);

        var projects = ProjectInventory.Scan(_root, TestContext.Current.CancellationToken).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        Assert.Equal(["Old.Web", "Shop.Api", "Shop.Core"], projects.Select(p => p.Name));

        var api = projects[1];
        Assert.Equal(["net10.0"], api.TargetFrameworks);
        Assert.Equal("Microsoft.NET.Sdk.Web", api.Sdk);
        Assert.Equal("Exe", api.OutputType);
        Assert.Equal(["Shop.Core"], api.ProjectReferences);
        Assert.Equal([new PackageInfo("Serilog", "4.1.0"), new PackageInfo("Polly", "8.5.0")], api.Packages);
        Assert.Equal("10.0.100 (latestFeature)", api.GlobalJsonSdk);
        Assert.Equal(repo, api.Repository);

        Assert.Equal(["net8.0", "netstandard2.0"], projects[2].TargetFrameworks);

        var old = projects[0];
        Assert.False(old.SdkStyle);
        Assert.Equal(["v4.7.2"], old.TargetFrameworks);
        Assert.Equal("Newtonsoft.Json", Assert.Single(old.Packages).Id);
        Assert.Null(old.Repository);

        var csv = ProjectInventory.ToCsv(projects, _root, s_today);
        Assert.Contains("Shop.Core,Shop,Shop/src/Shop.Core/Shop.Core.csproj,\"net8.0;netstandard2.0\",", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tool_follows_the_workspace()
    {
        Write(Path.Combine(_root, "a", "A.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net6.0</TargetFramework></PropertyGroup></Project>");
        Write(Path.Combine(_root, "b", "B.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(Path.Combine(_root, "a"));
        var vm = new ProjectInventoryViewModel(host, TimeProvider.System);
        await vm.StartAsync();
        Assert.Equal("A", Assert.Single(vm.Projects).Name);

        host.Workspace.SetFolder(_root);
        await WaitForAsync(() => vm.Projects.Count == 2);
        Assert.Equal("A", vm.Projects[0].Name); // out of support first

        vm.OnlyNeedingWork = true;
        Assert.Single(vm.Projects);
        vm.OnlyNeedingWork = false;
        vm.ToggleFrameworkCommand.Execute(vm.FrameworkChips.Single(c => c.Moniker == "net10.0"));
        Assert.Equal("B", Assert.Single(vm.Projects).Name);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
