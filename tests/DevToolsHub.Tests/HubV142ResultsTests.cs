using System.Collections.ObjectModel;
using System.Text;
using DevToolsHub.Abstractions;
using DevToolsHub.Collector.Core.Models;
using DevToolsHub.Collector.Core.Services;
using DevToolsHub.Collector.UI.ViewModels;
using DevToolsHub.HttpFile.Core.Models;
using DevToolsHub.HttpFile.Core.Services;
using DevToolsHub.HttpFile.UI.ViewModels;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Packages.UI.ViewModels;
using DevToolsHub.Repos.Core;
using DevToolsHub.Services;
using DevToolsHub.Tests.Packages;
using DevToolsHub.ViewModels;
using NSubstitute;

namespace DevToolsHub.Tests;

/// <summary>What a run, a request and a restore leave to look at: failed tests, untested changes, history, packages inside others.</summary>
public sealed class HubV142ResultsTests : IDisposable
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(20);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("hub-v142");

    public void Dispose()
    {
        foreach (var file in _root.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            file.Attributes = FileAttributes.Normal;
        }

        _root.Delete(recursive: true);
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_root.FullName, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // ---------------------------------------------------------------- test coverage

    [Fact]
    public void The_diff_says_which_lines_are_new()
    {
        const string diff = """
            diff --git a/src/Price.cs b/src/Price.cs
            --- a/src/Price.cs
            +++ b/src/Price.cs
            @@ -3 +3,2 @@ class Price
            ---- a line that looks like a header
            +++ b/another that does
            +    return 1;
            @@ -10,2 +11,0 @@
            -gone
            -gone too
            @@ -20,0 +20 @@
            +added
            """;
        var (name, lines) = Assert.Single(ChangedCodeReader.ParseDiff(diff));
        Assert.Equal("src/Price.cs", name);
        Assert.Equal([3, 4, 20], lines.Order());
    }

    private static string Cobertura(string source, string file, params (int Line, int Hits)[] lines) =>
        $"""<coverage line-rate="0.5" branch-rate="1" lines-covered="1" lines-valid="2"><sources><source>{source}</source></sources><packages><package name="Shop"><classes><class name="Price" filename="{file}"><methods /><lines>{string.Concat(lines.Select(l => $"<line number=\"{l.Line}\" hits=\"{l.Hits}\" />"))}</lines></class></classes></package></packages></coverage>""";

    [Fact]
    public void A_changed_line_is_tested_when_any_project_runs_it()
    {
        var root = _root.FullName;
        ChangedFile File(string name, params int[] lines) => new(Path.Combine(root, name), name, lines.ToHashSet());
        var changes = new ChangedCode(root, "origin/main", [File("Price.cs", 1, 2, 3, 4, 8, 9), File("Other.cs", 1), File(Path.Combine("Shop.Tests", "PriceTests.cs"), 1)], null);
        var one = Write("one.xml", Cobertura(root, "Price.cs", (1, 1), (2, 0), (3, 0), (8, 0), (9, 0), (20, 0)));
        var other = Write("other.xml", Cobertura(string.Empty, "/_/Price.cs", (2, 0), (3, 5)));

        var result = ChangeCoverage.Of(changes, [one, other], [Path.Combine(root, "Shop.Tests")]);

        var file = Assert.Single(result.Files);
        Assert.Equal((2, 5), (file.Covered, file.Measured));
        Assert.Equal(["2", "8–9"], file.Untested.Select(u => u.Text));
        Assert.Equal("Other.cs", Assert.Single(result.NotMeasured).Name);
    }

    [Fact]
    public Task Coverage_shows_the_failed_tests_and_the_changed_lines_without_one() => SingleThread.RunAsync(async () =>
    {
        var token = TestContext.Current.CancellationToken;
        var git = new GitRunner();
        async Task Git(params string[] arguments) => Assert.True((await git.RunAsync(_root.FullName, ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", .. arguments], s_wait, token))!.Success);
        await Git("init", "-q", "-b", "main");
        var code = Write("src/Price.cs", "a\nb\nc\n");
        var solution = Write("Shop.slnx", "<Solution />");
        var test = Write("tests/Shop.Tests.csproj", "<Project />");
        await Git("add", ".");
        await Git("commit", "-q", "-m", "First");
        await Git("switch", "-q", "-c", "work");
        await File.WriteAllTextAsync(code, "a\nnew\nc\n", token);
        await Git("commit", "-q", "-a", "-m", "Second");
        await File.WriteAllTextAsync(code, "a\nnew\nc\nnot committed\n", token);
        Write("src/New.cs", "x\ny\n");
        var report = Write("report.xml", Cobertura(string.Empty, code, (1, 0), (2, 1), (4, 0)));

        var service = Substitute.For<IReportGeneratorService>();
        service.CreateReportAsync(Arg.Any<string?>(), Arg.Any<List<ProjectModel>>(), Arg.Any<ReportOptions?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var project = call.ArgAt<List<ProjectModel>>(1)[0];
            project.Tests = new TestRunSummary(3, 1, 0, [new FailedTest("Shop.PriceTests.Adds", "Expected: 4", test, 7)]);
            project.CoberturaPath = report;
            return Task.FromResult("Success");
        });
        var opened = new List<(string, int)>();
        using var vm = new CollectorViewModel(TestHost.Memory(), Substitute.For<ISelectionService>(), service,
            findEditors: () => [new CodeOpener("Editor", "no-such-program", (file, line) => { opened.Add((file, line)); return []; })])
        {
            SolutionPath = solution,
            TestProjects = new ObservableCollection<ProjectModel>([new ProjectModel { Name = "Shop.Tests", FullPath = test, IsTestProject = true }]),
        };

        await vm.GenerateCoverage();

        Assert.True(vm.IsFailedTests);
        Assert.Equal("Failed tests (1)", vm.FailedTestsTitle);
        Assert.Contains("1 of 4", vm.FailedTestsText, StringComparison.Ordinal);
        Assert.Equal("Shop.Tests.csproj:7", Assert.Single(vm.FailedTests).PlaceText);
        var file = Assert.Single(vm.ChangedFiles);
        Assert.Equal((1, 2), (file.Covered, file.Measured));
        Assert.Contains("changed since main", vm.ChangesText, StringComparison.Ordinal);
        Assert.Contains("src/New.cs", vm.NotMeasuredText, StringComparison.Ordinal);
        await vm.OpenLinesCommand.ExecuteAsync(Assert.Single(file.Untested));
        await vm.OpenTestCommand.ExecuteAsync(vm.FailedTests[0]);
        Assert.Equal([(code, 4), (test, 7)], opened);

        vm.CloseSolutionCommand.Execute(null);
        Assert.False(vm.HasRun);
        Assert.False(vm.HasFailedTests);
    });

    [Fact]
    public void A_project_for_two_frameworks_says_each_failure_once()
    {
        const string run = "  Failed PriceTests.Adds [9 ms]\n  Error Message:\n   Assert.Equal() Failure\n  Stack Trace:\n     at PriceTests.Adds() in /src/PriceTests.cs:line 7\n\nFailed!  - Failed:     1, Passed:     1, Skipped:     0, Total:     2, Duration: 47 ms - T.dll (net10.0)\n";
        var tests = ReportGeneratorService.ReadTests(run + run, CoverageTool.CoverletCollector);
        Assert.Single(tests.Failures);
        Assert.Equal(2, tests.Failed);
    }

    // ---------------------------------------------------------------- the window

    [Fact]
    public void A_folder_of_logs_can_be_dropped_and_a_text_goes_from_tool_to_tool()
    {
        var store = new HubSettingsStore(Path.Combine(_root.FullName, "settings.json"));
        var shell = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        shell.Host = TestHost.Create(store, shell);
        Write("code/readme.md", "Hi");
        shell.OpenFiles([Path.Combine(_root.FullName, "code")]);
        Assert.Contains("a folder with logs", shell.StatusMessage, StringComparison.Ordinal);

        Write("logs/app-20261223.log", "2026-12-23 10:00:00.000 +00:00 [INF] Started\n");
        shell.OpenFiles([Path.Combine(_root.FullName, "logs")]);
        Assert.Equal("json-logs", shell.SelectedTool?.Id);

        shell.OpenText("stack-trace", "System.Exception: No\n   at Shop.A.Run() in /src/A.cs:line 1");
        Assert.Equal("stack-trace", shell.SelectedTool?.Id);
        Assert.NotEmpty(((DevToolsHub.Repos.UI.ViewModels.StackTraceViewModel)shell.CurrentTool!).Rows);
        shell.CloseTools();
    }

    // ---------------------------------------------------------------- .http files

    private sealed class Sender : IHttpSender
    {
        public Queue<string> Bodies { get; } = new();

        public Task<ReceivedResponse> SendAsync(PreparedRequest request, SendOptions options, CancellationToken ct) => Task.FromResult(new ReceivedResponse
        {
            StatusCode = 200,
            ReasonPhrase = "OK",
            Headers = [new HeaderValue("Content-Type", "application/json")],
            Body = Encoding.UTF8.GetBytes(Bodies.Dequeue()),
        });
    }

    [Fact]
    public async Task The_responses_stay_to_go_back_to_and_to_compare()
    {
        var sender = new Sender();
        using var vm = new HttpFileViewModel(TestHost.Memory(), sender);
        await vm.InitializeAsync();
        await vm.OpenPathAsync(Write("shop.http", "GET https://shop.example/books\n\n###\nGET https://shop.example/authors\n"));
        Assert.False(vm.HasResponsePane);

        foreach (var body in (string[])["""{"stock":1}""", """{"stock":2}"""])
        {
            sender.Bodies.Enqueue(body);
            await vm.SendCommand.ExecuteAsync(null);
        }

        vm.SelectedRequest = vm.Requests[1];
        sender.Bodies.Enqueue("[]");
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal("History (3)", vm.HistoryTitle);
        Assert.Null(vm.CompareWith);

        vm.SelectedHistory = vm.History[1];
        Assert.Contains("\"stock\": 2", vm.ResponseBody, StringComparison.Ordinal);
        Assert.Contains("/books", vm.RequestText, StringComparison.Ordinal);
        Assert.Same(vm.History[2], vm.CompareWith);
        Assert.Empty(vm.CompareAfter);
        vm.ResponseTab = 5;
        Assert.Contains("\"stock\": 1", vm.CompareBefore, StringComparison.Ordinal);
        Assert.Contains("\"stock\": 2", vm.CompareAfter, StringComparison.Ordinal);

        await vm.CloseFileCommand.ExecuteAsync(null);
        Assert.True(vm.HasResponsePane);
        vm.ClearHistoryCommand.Execute(null);
        Assert.False(vm.HasResponsePane);
        Assert.Empty(vm.CompareAfter);
    }

    [Fact]
    public async Task The_history_forgets_the_oldest_and_is_never_written()
    {
        var sender = new Sender();
        var host = TestHost.Memory();
        using var vm = new HttpFileViewModel(host, sender);
        await vm.InitializeAsync();
        await vm.OpenPathAsync(Write("shop.http", "GET https://shop.example/books\n"));
        for (var i = 0; i < HttpFileViewModel.MostHistory + 3; i++)
        {
            sender.Bodies.Enqueue($"answer-{i}");
            await vm.SendCommand.ExecuteAsync(null);
        }

        Assert.Equal(HttpFileViewModel.MostHistory, vm.History.Count);
        Assert.Equal(["shop.http"], _root.EnumerateFiles("*", SearchOption.AllDirectories).Select(f => f.Name));
    }

    // ---------------------------------------------------------------- NuGet packages

    [Theory]
    [InlineData("(, 4.3.1)", "4.3.0", true)]
    [InlineData("(, 4.3.1)", "4.3.1", false)]
    [InlineData("[2.0.0, 2.0.3)", "1.9.0", false)]
    [InlineData("[2.0.0, 2.0.3]", "2.0.3", true)]
    [InlineData("(2.0.0, 2.0.3]", "2.0.0", false)]
    [InlineData("[1.2.3]", "1.2.3", true)]
    [InlineData("[1.2.3]", "1.2.4", false)]
    [InlineData("1.0.0", "3.0.0", true)]
    public void Version_ranges_are_read_as_NuGet_does(string range, string version, bool inside) =>
        Assert.Equal(inside, NuGetVersionRange.TryParse(range)!.Contains(NuGetVersion.Parse(version)));

    [Theory]
    [InlineData("")]
    [InlineData("(,)")]
    [InlineData("[1.0")]
    [InlineData("[a, b]")]
    public void A_range_that_makes_no_sense_is_none(string range) => Assert.Null(NuGetVersionRange.TryParse(range));

    private static KnownVulnerabilities Known(params (string Id, string Range, int Severity)[] items) => KnownVulnerabilities.Merge(
        [("nuget.org", items.Select(i => (i.Id, NuGetVersionRange.TryParse(i.Range)!, new VulnerabilityInfo($"https://example.test/{i.Id}/{i.Range}", i.Severity))))], []);

    [Fact]
    public void The_fixed_version_has_none_of_the_problems()
    {
        var known = Known(("Text", "[1.0.0, 1.2.0)", 1), ("Text", "[1.1.0, 1.4.0)", 3), ("Json", "(, 2.0.0]", 2));
        var (found, fixedIn) = known.Find("text", NuGetVersion.Parse("1.0.0"));
        Assert.Single(found);
        Assert.Equal("1.4.0", fixedIn!.ToString());
        Assert.Empty(known.Find("Text", NuGetVersion.Parse("1.4.0")).Found);
        Assert.Null(known.Find("Json", NuGetVersion.Parse("1.0.0")).FixedIn);
    }

    [Fact]
    public async Task The_list_of_nuget_org_is_asked_for_once_and_whole()
    {
        var handler = new FakeHandler();
        handler.Responses[NuGetClient.NuGetOrgVulnerabilities] = """[{"@name":"base","@id":"https://api.nuget.org/base.json"},{"@name":"update","@id":"https://api.nuget.org/update.json"}]""";
        handler.Responses["https://api.nuget.org/base.json"] = """{"text":[{"url":"https://example.test/1","severity":2,"versions":"(, 1.1.0)"}]}""";
        handler.Responses["https://api.nuget.org/update.json"] = """{"json":[{"url":"https://example.test/2","severity":3,"versions":"[1.0.0, 2.0.0)"}]}""";
        using var client = new NuGetClient(handler);
        FeedSource[] feeds = [new("nuget.org", "https://api.nuget.org/v3/index.json", null)];

        var known = await client.GetVulnerabilitiesAsync(feeds, TestContext.Current.CancellationToken);
        await client.GetVulnerabilitiesAsync(feeds, TestContext.Current.CancellationToken);

        Assert.Equal(["nuget.org"], known.Sources);
        Assert.Equal("High", known.Find("Text", NuGetVersion.Parse("1.0.0")).Found[0].SeverityText);
        Assert.Equal("Critical", known.Find("Json", NuGetVersion.Parse("1.0.0")).Found[0].SeverityText);
        Assert.Equal(3, handler.Requests.Count);

        // Half a list would make packages look clean.
        handler.Responses.Remove("https://api.nuget.org/update.json");
        client.ClearCache();
        known = await client.GetVulnerabilitiesAsync(feeds, TestContext.Current.CancellationToken);
        Assert.Empty(known.Sources);
        Assert.Single(known.Errors);
    }

    private const string ApiAssets = """
        { "version": 3,
          "targets": { "net10.0": {
            "Sql/5.1.0": { "type": "package", "dependencies": { "Identity": "1.7.0", "Text": "1.0.0" } },
            "Identity/1.7.0": { "type": "package", "dependencies": { "Text": "1.0.0" } },
            "Text/1.0.0": { "type": "package" },
            "Shop.Core/1.0.0": { "type": "project", "dependencies": { "Direct": "1.0.0", "Logs": "1.0.0" } },
            "Direct/1.0.0": { "type": "package" },
            "Logs/1.0.0": { "type": "package", "dependencies": { "Deep": "1.0.0" } },
            "Deep/1.0.0": { "type": "package" } } },
          "project": { "frameworks": { "net10.0": { "dependencies": { "Sql": { "target": "Package", "version": "[5.1.0, )" } } } } } }
        """;

    private sealed class Feed(KnownVulnerabilities known) : IPackageSource
    {
        public Task<PackageLookup> GetPackageAsync(string id, IReadOnlyList<FeedSource> feeds, CancellationToken ct = default) =>
            Task.FromResult(new PackageLookup(new DevToolsHub.Packages.Core.Services.PackageInfo(id, [new PackageVersionInfo(NuGetVersion.Parse("5.1.0"), true, null, [])]), []));

        public Task<KnownVulnerabilities> GetVulnerabilitiesAsync(IReadOnlyList<FeedSource> feeds, CancellationToken ct = default) => Task.FromResult(known);

        public void ClearCache()
        {
            // Nothing kept.
        }

        public Task<bool> SignInAsync(FeedSource feed, Action<string> message, CancellationToken ct = default) => Task.FromResult(false);
    }

    private PackagesViewModel Packages(IToolHost host, KnownVulnerabilities known)
    {
        Write("repos/Shop.Api/Shop.Api.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Sql" Version="5.1.0" /></ItemGroup></Project>""");
        Write("repos/Shop.Core/Shop.Core.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Direct" Version="1.0.0" /><PackageReference Include="Logs" Version="1.0.0" /></ItemGroup></Project>""");
        Write("repos/Shop.Api/obj/project.assets.json", ApiAssets);
        return new PackagesViewModel(host, new Feed(known), new NuGetConfigReader(Path.Combine(_root.FullName, "user.config"), _ => null))
        {
            ProjectRoot = Path.Combine(_root.FullName, "repos"),
        };
    }

    [Fact]
    public async Task Vulnerable_packages_inside_others_show_with_who_brings_them()
    {
        using var vm = Packages(TestHost.Memory(), Known(("Text", "(, 1.2.0)", 2), ("Direct", "(, 9.0.0)", 3), ("Deep", "(, 1.0.1)", 1), ("Unused", "(, 9.0.0)", 3)));
        await vm.ScanCommand.ExecuteAsync(null);

        // Direct is in the list by itself: Shop.Core asks for it.
        Assert.Equal(["Deep", "Text"], vm.Packages.Where(p => p.IsInside).Select(p => p.Id));
        Assert.Contains("2 vulnerable inside others", vm.Summary, StringComparison.Ordinal);
        vm.SelectedPackage = vm.Packages.Single(p => p.Id == "Text");
        Assert.True(vm.IsInside);
        Assert.False(vm.CanUpdateSelected);
        Assert.Contains("Fixed in: 1.2.0", vm.DetailSubtitle, StringComparison.Ordinal);
        Assert.Equal(["Sql → Text 1.0.0"], vm.Bringers.Select(b => b.PathText));
        vm.ShowBringerCommand.Execute(vm.Bringers[0]);
        Assert.Equal("Sql", vm.SelectedPackage!.Id);
        Assert.False(vm.IsInside);

        vm.SelectedPackage = vm.Packages.Single(p => p.Id == "Deep");
        Assert.Equal("Logs → Deep 1.0.0", Assert.Single(vm.Bringers).PathText);
        Assert.Equal("Shop.Api", vm.Bringers[0].ProjectsText);

        // Shop.Core was never restored: that is said, not taken as clean.
        Assert.Contains("weren't checked in Shop.Core", vm.InsideNote, StringComparison.Ordinal);
        vm.FilterIndex = (int)PackageFilter.Vulnerable;
        Assert.Equal(2, vm.Packages.Count);
    }

    [Fact]
    public void A_project_outside_the_folder_stays_in_the_path()
    {
        Write("alone/obj/project.assets.json", ApiAssets);
        var project = new DevToolsHub.Packages.Core.Models.ProjectInfo { ProjectPath = Path.Combine(_root.FullName, "alone", "Shop.Api.csproj") };
        var restored = RestoredPackages.Read([project], TestContext.Current.CancellationToken);
        Assert.Equal(["Identity", "Text", "Direct", "Logs", "Deep"], restored.Packages.Select(p => p.Id));
        var deep = restored.Packages[^1];
        Assert.True(deep.FromProject);
        Assert.Equal(["Shop.Core", "Logs", "Deep"], deep.Path);
    }

    [Fact]
    public async Task Feeds_without_a_list_do_not_make_the_packages_clean()
    {
        using var vm = Packages(TestHost.Memory(), KnownVulnerabilities.None);
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Contains("none of your feeds has a list", vm.InsideNote, StringComparison.Ordinal);
    }
}
