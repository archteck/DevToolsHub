using DevToolsHub.Abstractions;
using DevToolsHub.Collector.Core.Services;
using DevToolsHub.EfMigrations.Core.Services;
using DevToolsHub.EfMigrations.UI.ViewModels;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Packages.UI.ViewModels;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Secrets.Core.Services;
using DevToolsHub.Secrets.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.ViewModels;
using NSubstitute;

namespace DevToolsHub.Tests;

/// <summary>2.0.0: the page of one solution, and the tools that open at what it found.</summary>
public sealed class HubV200Tests : IDisposable
{
    private const string Web = """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""";
    private const string Library = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""";

    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(30);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("devtoolshub-v200");
    private readonly GitRunner _git = new();

    public void Dispose()
    {
        // git makes its objects read only, which Windows doesn't delete.
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            file.Attributes = FileAttributes.Normal;
        }

        _root.Delete(recursive: true);
    }

    private string At(string name) => Path.GetFullPath(Path.Combine(_root.FullName, name));

    private string Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
        return At(name);
    }

    private async Task Git(string repository, params string[] arguments)
    {
        var result = await _git.RunAsync(At(repository), ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", .. arguments], s_wait, TestContext.Current.CancellationToken);
        Assert.True(result!.Success, result.Error);
    }

    private static string Solution(params string[] projects) => $"<Solution>{string.Concat(projects.Select(p => $"""<Project Path="{p}" />"""))}</Solution>";

    private static string Migration(string name, string up) =>
        $$"""
        using Microsoft.EntityFrameworkCore.Migrations;
        namespace Shop.Data.Migrations;
        public partial class {{name}} : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                {{up}}
            }
            protected override void Down(MigrationBuilder migrationBuilder) { }
        }
        """;

    private static string Designer(string id, string name) =>
        $$"""
        using Microsoft.EntityFrameworkCore.Infrastructure;
        using Microsoft.EntityFrameworkCore.Migrations;
        namespace Shop.Data.Migrations;
        [DbContext(typeof(ShopContext))]
        [Migration("{{id}}")]
        partial class {{name}} { }
        """;

    private void WriteMigration(string id, string name, string up)
    {
        Write($"shop/Data/Migrations/{id}.cs", Migration(name, up));
        Write($"shop/Data/Migrations/{id}.Designer.cs", Designer(id, name));
    }

    /// <summary>A solution with an API and its data, and next to it a project that isn't in the solution.</summary>
    private string WriteShop()
    {
        Write("shop/Api/Api.csproj", Web);
        Write("shop/Api/Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddScoped<IStore, Store>();
            builder.Services.AddSingleton<Cache>();
            var app = builder.Build();
            var url = builder.Configuration.GetValue<string>("Shop:Url") ?? throw new InvalidOperationException();
            app.MapGet("/books", (Cache cache) => "");
            app.MapGet("/health", () => "ok").AllowAnonymous();
            app.Run();
            public interface IStore;
            public class Store : IStore;
            public class Cache(IStore store) { public IStore Store => store; }
            """);
        Write("shop/Api/appsettings.json", """{ "Smtp": { "Password": "mail-secret-99" } }""");
        Write("shop/Api/appsettings.Production.json", "{ }");
        Write("shop/Data/Data.csproj", Library.Replace("</Project>", """<ItemGroup><PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" Version="10.0.0" /></ItemGroup></Project>""", StringComparison.Ordinal));
        Write("shop/Data/ShopContext.cs", "using Microsoft.EntityFrameworkCore;\nnamespace Shop.Data;\npublic class ShopContext : DbContext;\n");
        WriteMigration("20261201100000_Initial", "Initial", """migrationBuilder.DropTable(name: "Ancient");""");
        Write("shop/Other/Other.csproj", Library.Replace("net10.0", "net6.0", StringComparison.Ordinal));
        Write("shop/Other/appsettings.json", """{ "Smtp": { "Password": "someone-elses-77" } }""");
        return Write("shop/Shop.slnx", Solution("Api/Api.csproj", "Data/Data.csproj"));
    }

    private async Task<string> CommitShopAsync()
    {
        var solution = WriteShop();
        await Git("shop", "init", "-q", "-b", "main");
        await Git("shop", "add", "-A");
        await Git("shop", "commit", "-q", "-m", "Shop");
        await Git("shop", "switch", "-q", "-c", "feature/books");
        WriteMigration("20261210100000_Rework", "Rework", """migrationBuilder.DropTable(name: "OldOrders");""");
        return solution;
    }

    private async Task<Dictionary<SolutionCheck, SolutionCheckResult>> ReadAsync(string solution, params SolutionCheck[] wanted)
    {
        var results = new System.Collections.Concurrent.ConcurrentDictionary<SolutionCheck, SolutionCheckResult>();
        await new SolutionReader(_git, secretsRoot: At("secrets")).ReadAsync(SolutionProjects.Read(solution), wanted.Length == 0 ? SolutionReader.Read.ToHashSet() : [.. wanted],
            r => Assert.True(results.TryAdd(r.Check, r)), TestContext.Current.CancellationToken);
        return new(results);
    }

    private SolutionViewModel Page(HubSettingsStore store, IToolHost host, params string[] tools)
    {
        var workspace = new Workspace();
        var page = new SolutionViewModel(workspace, store, null, _ => { }, _git, new SolutionReader(_git, secretsRoot: At("secrets"))) { Host = host };
        page.SetTools([.. ModuleCatalog.All.Where(m => tools.Length == 0 || tools.Contains(m.Id)).Select(m => new ToolItemViewModel(m))]);
        return page;
    }

    private static IEnumerable<SolutionFindingRow> Rows(SolutionViewModel page) => page.Entries.OfType<SolutionFindingRow>();

    // ---------------------------------------------------------------- what a solution has

    [Fact]
    public void A_solution_lists_its_projects_and_what_is_missing()
    {
        var api = Write("a/Api/Api.csproj", Web);
        var shared = Write("shared/Shared.csproj", Library);
        var solution = SolutionProjects.Read(Write("a/A.slnx", Solution("Api/Api.csproj", "../shared/Shared.csproj", "Gone/Gone.csproj", "Db/Db.sqlproj")));
        Assert.Null(solution.Error);
        Assert.Equal([api, shared], solution.Projects);
        Assert.Equal(["Gone/Gone.csproj"], solution.Missing);
        Assert.Equal([At("a"), At("shared")], solution.Folders);

        var filter = SolutionProjects.Read(Write("a/filters/Api.slnf", """{ "solution": { "path": "..\\A.slnx", "projects": [ "Api\\Api.csproj" ] } }"""));
        Assert.Equal([api], filter.Projects);
        Assert.Equal(At("a/A.slnx"), filter.FullPath);

        Assert.NotNull(SolutionProjects.Read(Write("a/Broken.slnx", "<Solution")).Error);
        Assert.NotNull(SolutionProjects.Read(At("a/None.slnx")).Error);
    }

    [Fact]
    public void A_file_belongs_to_the_nearest_project()
    {
        var solution = SolutionProjects.Read(WriteShop());
        Assert.Equal((At("shop/Api/Api.csproj"), false), solution.ProjectOf(At("shop/Api/Program.cs")));
        Assert.Equal((null, true), solution.ProjectOf(At("shop/Other/appsettings.json")));
        Assert.Equal((null, false), solution.ProjectOf(At("shop/.env")));
    }

    // ---------------------------------------------------------------- the checks

    [Fact]
    public async Task Each_check_reads_only_the_projects_of_the_solution()
    {
        var results = await ReadAsync(await CommitShopAsync());
        Assert.Equal(SolutionReader.Read.Order(), results.Keys.Order());

        var migration = Assert.Single(results[SolutionCheck.Migrations].Findings);
        Assert.Equal((true, "Deletes data: OldOrders", "Rework · Data"), (migration.IsFirst, migration.Title, migration.Detail));
        Assert.Equal("1 new since main", results[SolutionCheck.Migrations].Note);

        var secret = Assert.Single(results[SolutionCheck.Secrets].Findings);
        Assert.Equal((true, "Password"), (secret.IsFirst, secret.Title));
        Assert.DoesNotContain("mail-secret", secret.Why, StringComparison.Ordinal);

        var service = Assert.Single(results[SolutionCheck.Injection].Findings);
        Assert.Equal((true, "Cache → IStore"), (service.IsFirst, service.Title));

        var endpoint = Assert.Single(results[SolutionCheck.Endpoints].Findings);
        Assert.Equal((false, "GET /books"), (endpoint.IsFirst, endpoint.Title));

        var setting = Assert.Single(results[SolutionCheck.Settings].Findings);
        Assert.Equal((false, "Shop:Url", "Shop:Url"), (setting.IsFirst, setting.Title, setting.Part));

        // The project on .NET 6 is in the folder, but not in the solution.
        Assert.Empty(results[SolutionCheck.Support].Findings);
    }

    [Fact]
    public async Task Without_git_only_the_newest_migration_is_read()
    {
        var solution = WriteShop();
        WriteMigration("20261210100000_Rework", "Rework", """migrationBuilder.DropTable(name: "OldOrders");""");
        var result = (await ReadAsync(solution, SolutionCheck.Migrations))[SolutionCheck.Migrations];
        Assert.Equal("Deletes data: OldOrders", Assert.Single(result.Findings).Title);
        Assert.Equal("The newest of each DbContext", result.Note);
    }

    [Fact]
    public async Task A_solution_without_apps_says_so_and_a_broken_settings_file_comes_first()
    {
        Write("lib/A/A.csproj", Library);
        var library = Write("lib/Lib.slnx", Solution("A/A.csproj"));
        var none = await ReadAsync(library, SolutionCheck.Settings, SolutionCheck.Endpoints, SolutionCheck.Migrations);
        Assert.All(none.Values, r => Assert.Equal(SolutionCheckState.Nothing, r.State));

        Write("lib/A/appsettings.json", "{ \"a\": ");
        var broken = Assert.Single((await ReadAsync(library, SolutionCheck.Settings))[SolutionCheck.Settings].Findings);
        Assert.True(broken.IsFirst);
        Assert.Equal("appsettings.json", broken.Title);
    }

    [Fact]
    public void The_packages_are_the_ones_of_the_last_check_that_still_have_that_version()
    {
        var project = Write("p/P/P.csproj", Library.Replace("</Project>", """<ItemGroup><PackageReference Include="Old.One" Version="1.0.0" /><PackageReference Include="Updated" Version="2.0.0" /></ItemGroup></Project>""", StringComparison.Ordinal));
        var solution = SolutionProjects.Read(Write("p/P.slnx", Solution("P/P.csproj")));
        var reader = new SolutionReader(_git);
        FoundVulnerability Found(string id, string? comesWith = null) => new() { Id = id, Version = "1.0.0", Severity = "High", ComesWith = comesWith, Projects = [project] };
        var check = new PackageCheckResult { Folder = _root.FullName, CheckedAt = DateTimeOffset.UtcNow, Found = [Found("Old.One"), Found("Updated"), Found("Inner", "Outer"), new() { Id = "Else", Version = "1.0.0", Projects = [At("x.csproj")] }] };
        var result = reader.Packages(solution, check);
        Assert.Equal(["Old.One 1.0.0", "Inner 1.0.0"], result.Findings.Select(f => f.Title));
        Assert.Contains("comes with Outer", result.Findings[1].Why, StringComparison.Ordinal);

        Assert.Equal(SolutionCheckState.NotRun, reader.Packages(solution, null).State);
        check.Folder = At("elsewhere");
        Assert.Equal(SolutionCheckState.NotRun, reader.Packages(solution, check).State);
        check.Folder = _root.FullName;
        check.Found = null; // a check of an older version
        Assert.Equal(SolutionCheckState.NotRun, reader.Packages(solution, check).State);
    }

    [Fact]
    public void The_last_test_run_of_each_solution_is_kept()
    {
        var store = new HubSettingsStore(At("settings.json"));
        var runs = new LastTestRuns(store);
        var solution = SolutionProjects.Read(WriteShop());
        Assert.Equal(SolutionCheckState.NotRun, new SolutionReader(_git).Tests(solution, runs.Of(solution.FullPath)).State);

        var failures = Enumerable.Range(1, 120).Select(i => new LastFailedTest { Name = $"T{i}", Project = At("shop/Api/Api.csproj"), Line = i }).ToList();
        runs.Save(new LastTestRun { Solution = solution.FullPath, RanAt = DateTimeOffset.UtcNow, Failed = 120, Failures = failures });
        var result = new SolutionReader(_git).Tests(solution, new LastTestRuns(new HubSettingsStore(At("settings.json"))).Of(solution.FullPath));
        Assert.Equal(LastTestRuns.MostFailures, result.Findings.Count);
        Assert.Equal("120 failed in all", result.Unsettled);
        Assert.All(result.Findings, f => Assert.Equal(solution.FullPath, f.Item));

        runs.Save(new LastTestRun { Solution = solution.FullPath, RanAt = DateTimeOffset.UtcNow, Passed = 120 });
        Assert.Empty(new SolutionReader(_git).Tests(solution, runs.Of(solution.FullPath)).Findings);
    }

    // ---------------------------------------------------------------- the page

    [Fact]
    public async Task The_page_puts_the_worst_first_and_each_side_filters_the_list() => await SingleThread.RunAsync(async () =>
    {
        var host = TestHost.Answering(out _, out var opened);
        using var page = Page(new HubSettingsStore(At("settings.json")), host);
        var solution = await CommitShopAsync();
        await page.OpenAsync(solution);

        Assert.Equal(("Shop", "feature/books"), (page.Name, page.Branch));
        Assert.Equal(["Fix first  3", "Worth a look  2"], page.Entries.OfType<SolutionHeading>().Select(h => h.Title));
        Assert.Equal(["Deletes data: OldOrders", "Password", "Cache → IStore", "GET /books", "Shop:Url"], Rows(page).Select(r => r.Title));
        Assert.StartsWith("2 projects · read just now", page.Summary, StringComparison.Ordinal);
        Assert.True(page.Checks.Single(c => c.Check == SolutionCheck.Support).IsGood);

        page.SelectedProject = page.Projects.Single(p => p.Name == "Data");
        Assert.Equal("Deletes data: OldOrders", Assert.Single(Rows(page)).Title);
        Assert.Equal("1", page.Checks[0].CountText);
        page.SelectedCheck = page.Checks.Single(c => c.Check == SolutionCheck.Endpoints);
        Assert.Equal("Nothing to fix here", page.EmptyTitle);
        page.SelectedProject = page.Projects[0];
        var endpoint = Assert.Single(Rows(page));
        page.Selected = endpoint;
        Assert.True(endpoint.IsOpen);

        await page.OpenInToolCommand.ExecuteAsync(endpoint);
        Assert.Equal(new ToolTarget("endpoint-map", At("shop"), endpoint.Finding.Item), Assert.Single(opened.Targets));

        page.SelectedCheck = page.Checks.Single(c => c.Check == SolutionCheck.Tests);
        Assert.Equal("Open Test coverage", page.NextStep);
        await page.OpenCheckCommand.ExecuteAsync(null);
        Assert.Equal(new ToolTarget("test-coverage", At("shop"), solution), opened.Targets[^1]);
        await page.CheckPrCommand.ExecuteAsync(null);
        Assert.Equal(new ToolTarget("pr-check", At("shop")), opened.Targets[^1]);
    });

    [Fact]
    public async Task What_is_marked_as_fine_here_is_fine_in_the_tool_too() => await SingleThread.RunAsync(async () =>
    {
        var store = new HubSettingsStore(At("settings.json"));
        var host = TestHost.Create(store);
        using var page = Page(store, host);
        await page.OpenAsync(await CommitShopAsync());
        var secret = Rows(page).Single(r => r.Title == "Password");
        page.Selected = secret;
        page.MarkFineCommand.Execute(secret);
        Assert.DoesNotContain(Rows(page), r => r.Title == "Password");
        Assert.Equal("Cache → IStore", (page.Selected as SolutionFindingRow)?.Title);
        Assert.Equal("1 marked as fine", page.FineText);

        var tool = new SecretScanViewModel(host, new TrackedFiles(_git)) { Folder = At("shop/Api") };
        await tool.ScanCommand.ExecuteAsync(null);
        Assert.Empty(tool.Findings);

        page.ToggleFineCommand.Execute(null);
        page.LookAgainCommand.Execute(Assert.Single(Rows(page)));
        Assert.False(page.ShowsFine);
        Assert.Contains(Rows(page), r => r.Title == "Password");
    });

    [Fact]
    public async Task It_reads_again_only_when_a_file_changed() => await SingleThread.RunAsync(async () =>
    {
        var store = new HubSettingsStore(At("settings.json"));
        using var page = Page(store, TestHost.Create(store));
        await page.OpenAsync(await CommitShopAsync());
        var reads = 0;
        page.PropertyChanged += (_, e) => reads += e.PropertyName == nameof(page.IsReading) && page.IsReading ? 1 : 0;
        await page.ShowAsync();
        Assert.Equal(0, reads);

        Write("shop/Api/New.cs", "// new");
        await page.ShowAsync();
        Assert.Equal(1, reads);
    });

    [Fact]
    public async Task A_tool_turned_off_is_not_checked_and_a_solution_that_is_gone_says_so() => await SingleThread.RunAsync(async () =>
    {
        var store = new HubSettingsStore(At("settings.json"));
        using var page = Page(store, TestHost.Create(store), "secret-scan");
        var solution = await CommitShopAsync();
        await page.OpenAsync(solution);
        Assert.Equal([null, SolutionCheck.Secrets], page.Checks.Select(c => c.Check));
        Assert.Equal("Password", Assert.Single(Rows(page)).Title);
        Assert.False(page.CanCheckPr);

        File.Delete(solution);
        await page.ShowAsync();
        Assert.True(page.HasProblem);
        Assert.Empty(page.Entries);
    });

    [Fact]
    public async Task Many_of_one_check_leave_room_for_the_others() => await SingleThread.RunAsync(async () =>
    {
        Write("m/Api/Api.csproj", Web);
        Write("m/Api/Program.cs", "var app = WebApplication.CreateBuilder(args).Build();\n" + string.Concat(Enumerable.Range(10, 9).Select(i => $"app.MapGet(\"/b{i}\", () => \"\");\n")));
        var store = new HubSettingsStore(At("settings.json"));
        using var page = Page(store, TestHost.Create(store));
        await page.OpenAsync(Write("m/M.slnx", Solution("Api/Api.csproj")));
        Assert.Equal(5, Rows(page).Count());
        var more = Assert.Single(page.Entries.OfType<SolutionMore>());
        Assert.Equal("4 more in Endpoint map", more.Text);
        page.ShowMoreCommand.Execute(more);
        Assert.Equal(9, Rows(page).Count());
    });

    // ---------------------------------------------------------------- the window

    [Fact]
    public async Task The_solution_opens_tools_at_the_finding_and_the_window_goes_back_to_it() => await SingleThread.RunAsync(async () =>
    {
        var store = new HubSettingsStore(At("settings.json"));
        var shell = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        shell.Host = new ToolHost(store, new TestHost.NoDialogs(), new TestHost.MemoryClipboard(), shell, new TestHost.FakeShortcuts(), tools: shell);
        var solution = await CommitShopAsync();
        shell.GoSolutionCommand.Execute(null);
        Assert.True(shell.IsSolution);
        Assert.False(shell.IsHome);
        Assert.False(shell.HasCurrentTool);
        await shell.Solution.OpenAsync(solution);

        await shell.Solution.OpenInToolCommand.ExecuteAsync(Rows(shell.Solution).First(r => r.Finding.Check == SolutionCheck.Injection));
        Assert.True(shell.CameFromSolution);
        Assert.False(shell.IsSolution);
        var tool = Assert.IsType<InjectionCheckViewModel>(shell.CurrentTool);
        await tool.StartAsync(); // its view does this
        Assert.Equal("Cache → IStore", tool.Selected!.Service.Service);
        Assert.Null(shell.Workspace.Folder);

        shell.GoSolutionCommand.Execute(null);
        Assert.False(shell.CameFromSolution);
        await shell.Solution.OpenInToolCommand.ExecuteAsync(Rows(shell.Solution).First(r => r.Finding.Check == SolutionCheck.Migrations));
        var migrations = Assert.IsType<EfMigrationsViewModel>(shell.CurrentTool);
        await migrations.InitializeAsync(); // its view does this
        await UntilAsync(() => migrations.SelectedMigration is not null);
        Assert.Equal("Rework", migrations.SelectedMigration!.Name);

        // Closing the tool goes back too; any other way out forgets where it came from.
        await shell.CloseToolCommand.ExecuteAsync(null);
        Assert.True(shell.IsSolution);
        shell.SelectedTool = shell.Tools.First(t => t.Id == "guids");
        Assert.False(shell.CameFromSolution);
        shell.GoSolutionCommand.Execute(null);
        shell.CloseTools();

        // The next time it opens where it was.
        var next = new MainWindowViewModel(ModuleCatalog.All, new HubSettingsStore(At("settings.json")), Substitute.For<IUpdateService>());
        Assert.Equal("Shop.slnx", next.Solution.SideText);
        next.CloseTools();
    });

    [Fact]
    public async Task A_workspace_with_one_solution_brings_it_to_the_page() => await SingleThread.RunAsync(async () =>
    {
        var one = Write("one/Books.slnx", Solution());
        var filter = Write("one/Api.slnf", """{ "solution": { "path": "Books.slnx", "projects": [] } }""");
        Write("two/A.slnx", Solution());
        Write("two/B.slnx", Solution());
        Directory.CreateDirectory(At("none"));
        var other = Write("other/src/Old.sln", string.Empty);
        var store = new HubSettingsStore(At("settings.json"));
        var shell = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        shell.Host = new ToolHost(store, new TestHost.NoDialogs(), new TestHost.MemoryClipboard(), shell, new TestHost.FakeShortcuts(), tools: shell);
        var page = shell.Solution;

        shell.Workspace.SetFolder(At("one"));
        await UntilAsync(() => page.Path == one);
        Assert.Contains("Books.slnx", shell.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(one, new HubSettingsStore(At("settings.json")).LoadShell().Solution);
        Assert.Empty(page.Projects); // nothing is read until the page shows

        // With several, or none, the user picks: the one of the other folder goes at once, also from the settings.
        shell.Workspace.SetFolder(At("two"));
        Assert.Null(page.Path);
        Assert.Null(new HubSettingsStore(At("settings.json")).LoadShell().Solution);
        await UntilAsync(() => page.Choices.Count == 2 && !page.IsLooking);
        Assert.Null(page.Path);
        Assert.True(page.ShowsChoices);
        shell.Workspace.SetFolder(At("none"));
        await UntilAsync(() => page.Choices.Count == 0 && !page.IsLooking);
        Assert.Null(page.Path);

        // The page in view reads it at once.
        shell.GoSolutionCommand.Execute(null);
        shell.Workspace.SetFolder(At("other"));
        await UntilAsync(() => page.Path == other && page.Projects.Count == 1 && !page.IsReading);

        // A filter is only a part of the solution: the whole one opens.
        await page.OpenAsync(filter);
        shell.Workspace.SetFolder(At("one"));
        await UntilAsync(() => page.Choices.Count == 2 && !page.IsLooking && !page.IsReading);
        Assert.Equal(one, page.Path);
        shell.CloseTools();
    });

    [Fact]
    public async Task A_new_workspace_stops_the_reading_of_the_solution_before() => await SingleThread.RunAsync(async () =>
    {
        var solution = await CommitShopAsync();
        Write("two/A.slnx", Solution());
        Write("two/B.slnx", Solution());
        var store = new HubSettingsStore(At("settings.json"));
        var shell = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        shell.Host = new ToolHost(store, new TestHost.NoDialogs(), new TestHost.MemoryClipboard(), shell, new TestHost.FakeShortcuts(), tools: shell);
        var page = shell.Solution;
        shell.GoSolutionCommand.Execute(null);
        var reading = page.OpenAsync(solution);
        Assert.True(page.IsReading);

        shell.Workspace.SetFolder(At("two"));
        Assert.False(page.IsReading);
        await reading;
        await UntilAsync(() => page.Choices.Count == 2 && !page.IsLooking);
        Assert.Null(page.Path);
        Assert.Empty(page.Projects);
        Assert.Empty(page.Entries);
        Assert.Equal(string.Empty, page.Summary);
        shell.CloseTools();

        // The next time there is no solution to read: it opens on the home page.
        var next = new MainWindowViewModel(ModuleCatalog.All, new HubSettingsStore(At("settings.json")), Substitute.For<IUpdateService>());
        next.OpenInitialTool();
        Assert.True(next.IsHome);
        next.CloseTools();
    });

    [Fact]
    public async Task A_scan_that_ends_late_does_not_bring_the_old_workspace_back() => await SingleThread.RunAsync(async () =>
    {
        Directory.CreateDirectory(At("one"));
        Directory.CreateDirectory(At("two"));
        Directory.CreateDirectory(At("three"));
        var workspace = new Workspace(At("one"));
        var store = new HubSettingsStore(At("settings.json"));
        var host = new ToolHost(store, new TestHost.NoDialogs(), new TestHost.MemoryClipboard(), Substitute.For<INotifier>(), new TestHost.FakeShortcuts(), workspace);
        var secrets = new SecretsViewModel(host, new UserSecretsPaths(At("secrets")));
        var packages = new PackagesViewModel(host, Substitute.For<IPackageSource>());
        var migrations = new EfMigrationsViewModel(host, Substitute.For<IEfRunner>());
        await PickWhileScanningAsync(secrets, nameof(secrets.IsBusy), secrets.InitializeAsync);
        await PickWhileScanningAsync(packages, nameof(packages.IsBusy), packages.InitializeAsync);
        await PickWhileScanningAsync(migrations, nameof(migrations.IsScanning), migrations.InitializeAsync);

        // What another page opens outside the workspace is only for that tool.
        await secrets.ShowAsync(new ToolTarget("user-secrets", At("three")));
        await packages.ShowAsync(new ToolTarget("nuget-packages", At("three")));
        Assert.Equal(At("three"), secrets.ProjectRoot);
        Assert.Equal(At("three"), packages.ProjectRoot);
        Assert.Equal(At("two"), workspace.Folder);

        // Picked in a tool, it is for all.
        packages.ProjectRoot = At("one");
        await packages.ScanCommand.ExecuteAsync(null);
        Assert.Equal(At("one"), workspace.Folder);
        packages.Dispose();
        migrations.Dispose();

        // The other folder is picked as the scan starts: these ones are too short to pick it in the middle.
        async Task PickWhileScanningAsync(System.ComponentModel.INotifyPropertyChanged tool, string busy, Func<Task> scan)
        {
            workspace.SetFolder(At("one"));
            await IdleAsync();
            var picked = false;
            tool.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == busy && !picked)
                {
                    picked = true;
                    workspace.SetFolder(At("two"));
                }
            };
            await scan();
            await IdleAsync();
            Assert.True(picked);
            Assert.Equal(At("two"), workspace.Folder);
        }

        // The tools already open follow the workspace too, and scan by themselves.
        Task IdleAsync() => UntilAsync(() => !secrets.IsBusy && !packages.IsBusy && !migrations.IsScanning);
    });

    [Fact]
    public async Task Picking_another_solution_while_one_is_read_reads_it() => await SingleThread.RunAsync(async () =>
    {
        var first = await CommitShopAsync();
        var second = Write("second/Second.slnx", Solution());
        var page = Page(new HubSettingsStore(At("settings.json")), TestHost.Memory());
        var reading = page.OpenAsync(first);
        Assert.True(page.IsReading);
        await page.OpenAsync(second);
        await reading;
        Assert.Equal(second, page.Path);
        Assert.False(page.IsReading);
        Assert.Single(page.Projects);
        Assert.Contains("0 projects", page.Summary, StringComparison.Ordinal);
        page.Dispose();
    });

    [Fact]
    public async Task Closing_the_app_keeps_the_tool_that_was_in_use_as_the_last_one()
    {
        var store = new HubSettingsStore(At("settings.json"));
        var shell = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        shell.Host = new ToolHost(store, new TestHost.NoDialogs(), new TestHost.MemoryClipboard(), shell, new TestHost.FakeShortcuts(), tools: shell);
        shell.SelectedTool = shell.Tools.First(t => t.Id == MassUpgradeViewModel.ToolId);
        shell.SelectedTool = shell.Tools.First(t => t.Id == "json-logs");

        // Each tool with work that can be lost is asked, and shown for it.
        Assert.True(await shell.CanCloseAsync());
        shell.CloseTools();

        var saved = new HubSettingsStore(At("settings.json")).LoadShell();
        Assert.Equal("json-logs", saved.LastToolId);
        Assert.Equal("json-logs", saved.Recent[0]);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 1000 && !done(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(done());
    }

    // ---------------------------------------------------------------- the logs

    [Fact]
    public void The_settings_next_to_the_logs_are_not_a_log_of_the_day_they_were_deployed()
    {
        Write("logs/app-20261201.log", "[10:00:00 INF] Hi\n");
        Write("logs/appsettings.json", "{ }");
        Write("logs/Shop.deps.json", "{ }");
        Write("logs/Shop.runtimeconfig.json", "{ }");
        Assert.Equal("app-20261201.log", Path.GetFileName(Assert.Single(LogFolder.List(At("logs"))).Path));
    }
}
