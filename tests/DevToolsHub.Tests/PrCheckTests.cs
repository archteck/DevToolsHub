using DevToolsHub.Abstractions;
using DevToolsHub.DotnetEnv.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Tests.Packages;
using DotnetStream = DevToolsHub.DotnetEnv.Core.Services.IDotnetCli;

namespace DevToolsHub.Tests;

/// <summary>What the dotnet commands of the check write, as SDK 10 writes it.</summary>
public sealed class PrCheckOutputTests
{
    [Fact]
    public void Build_messages_are_read_once_with_their_place()
    {
        var messages = PrCheckOutput.Messages(
        [
            "  Determining projects to restore...",
            @"C:\src\Shop\Price.cs(6,11): warning CS0219: The variable 'unused' is assigned but its value is never used [C:\src\Shop\Shop.csproj::TargetFramework=net10.0]",
            "/src/Shop/X.cs(1,19): error CS0029: Cannot implicitly convert type 'string' to 'int' [/src/Shop/Shop.csproj]",
            "Build FAILED.",
            "/src/Shop/X.cs(1,19): error CS0029: Cannot implicitly convert type 'string' to 'int' [/src/Shop/Shop.csproj]",
            "/src/Shop/Shop.csproj : error NU1903: Warning As Error: Package 'Newtonsoft.Json' 12.0.1 has a known high severity vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr [/src/Shop.slnx]",
            "MSBUILD : error MSB1009: Project file does not exist.",
            "    1 Error(s)",
        ]);

        Assert.Equal(
        [
            new BuildMessage(@"C:\src\Shop\Price.cs", 6, false, "CS0219", "The variable 'unused' is assigned but its value is never used"),
            new BuildMessage("/src/Shop/X.cs", 1, true, "CS0029", "Cannot implicitly convert type 'string' to 'int'"),
            new BuildMessage("/src/Shop/Shop.csproj", null, true, "NU1903", "Warning As Error: Package 'Newtonsoft.Json' 12.0.1 has a known high severity vulnerability, https://github.com/advisories/GHSA-5crp-9r3c-p9vr"),
            new BuildMessage(null, null, true, "MSB1009", "Project file does not exist."),
        ], messages);
    }

    [Fact]
    public void VSTest_failures_and_totals_of_every_project()
    {
        var run = PrCheckOutput.Tests("""
            Starting test execution, please wait...
            [xUnit.net 00:00:01.04]     Shop.PriceTests.Fails [FAIL]
              Failed Shop.PriceTests.Fails(a: 1) [27 ms]
              Error Message:
               Assert.Equal() Failure: Values differ
            Expected: 4
            Actual:   3
              Stack Trace:
                 at Xunit.Assert.Equal(Int32 a, Int32 b)
               at Shop.PriceTests.Fails(Int32 a) in C:\src\Shop.Tests\PriceTests.cs:line 10
               at System.Reflection.MethodBaseInvoker.InvokeWithNoArgs(Object obj, BindingFlags invokeAttr)
              Failed Shop.PriceTests.Slow [< 1 ms]
              Error Message:
               System.TimeoutException : Too slow
              Skipped Shop.PriceTests.Later [1 ms]

            Failed!  - Failed:     2, Passed:     1, Skipped:     1, Total:     4, Duration: 72 ms - Shop.Tests.dll (net10.0)
            Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12, Duration: 9 ms - Api.Tests.dll (net10.0)
            """.ReplaceLineEndings("\n").Split('\n'), testingPlatform: false);

        Assert.Equal((13, 2, 1), (run.Passed, run.Failed, run.Skipped));
        Assert.Equal(
        [
            new FailedTest("Shop.PriceTests.Fails(a: 1)", "Assert.Equal() Failure: Values differ\nExpected: 4\nActual:   3", @"C:\src\Shop.Tests\PriceTests.cs", 10),
            new FailedTest("Shop.PriceTests.Slow", "System.TimeoutException : Too slow", null, null),
        ], run.Failures);
    }

    [Fact]
    public void Testing_platform_failures_and_totals()
    {
        var run = PrCheckOutput.Tests("""
            Running tests from /src/Shop.Tests.dll (net10.0|x64)
            failed to connect to the test server (attempt 1)
            failed Shop.PriceTests.Fails (1s 019ms)
              Assert.Equal() Failure: Values differ
            Expected: 4
            Actual:   3
              from /src/Shop.Tests.dll (net10.0|x64)
              Assert.Equal() Failure: Values differ
              Expected: 4
              Actual:   3
                at Shop.PriceTests.Fails() in /src/PriceTests.cs:10
            skipped Shop.PriceTests.Later (0ms)
              later
            /src/Shop.Tests.dll (net10.0|x64) failed with 1 error(s) (328ms)
            Exit code: 2

            Test run summary: Failed!
              total: 3
              failed: 1
              succeeded: 1
              skipped: 1
              duration: 508ms
            """.ReplaceLineEndings("\n").Split('\n'), testingPlatform: true);

        Assert.Equal((1, 1, 1), (run.Passed, run.Failed, run.Skipped));
        Assert.Equal([new FailedTest("Shop.PriceTests.Fails", "Assert.Equal() Failure: Values differ\nExpected: 4\nActual:   3", "/src/PriceTests.cs", 10)], run.Failures);
    }

    [Fact]
    public void Vulnerable_packages_show_once_with_their_projects()
    {
        var report = PrCheckOutput.Vulnerabilities(PrCheckerTests.VulnerableJson)!;

        Assert.Equal(["https://api.nuget.org/v3/index.json"], report.Sources);
        Assert.Empty(report.Problems);
        Assert.Collection(report.Packages,
            p =>
            {
                Assert.Equal(("Old.Yaml", "1.0.0", "Critical", true), (p.Id, p.Version, p.Severity, p.IsTransitive));
                Assert.Equal(["Shop.csproj"], p.Projects);
            },
            p =>
            {
                Assert.Equal(("Newtonsoft.Json", "12.0.1", "High", false), (p.Id, p.Version, p.Severity, p.IsTransitive));
                Assert.Equal(["Shop.csproj", "Shop.Tests.csproj"], p.Projects);
                Assert.Equal(["https://github.com/advisories/GHSA-5crp-9r3c-p9vr"], p.Advisories);
            });
        Assert.Null(PrCheckOutput.Vulnerabilities("error: Unrecognized option '--format'"));
        Assert.Null(PrCheckOutput.Vulnerabilities("{ not json }"));
    }
}

public sealed class PrCheckerTests : IDisposable
{
    internal const string VulnerableJson = """
        {
          "version": 1,
          "sources": ["https://api.nuget.org/v3/index.json"],
          "projects": [
            { "path": "C:/src/Shop/Shop.csproj", "frameworks": [ { "framework": "net10.0",
                "topLevelPackages": [ { "id": "Newtonsoft.Json", "resolvedVersion": "12.0.1", "vulnerabilities": [ { "severity": "High", "advisoryurl": "https://github.com/advisories/GHSA-5crp-9r3c-p9vr" } ] } ],
                "transitivePackages": [ { "id": "Old.Yaml", "resolvedVersion": "1.0.0", "vulnerabilities": [ { "severity": "Critical", "advisoryurl": "https://github.com/advisories/GHSA-x" } ] } ] } ] },
            { "path": "C:/src/Shop.Tests/Shop.Tests.csproj", "frameworks": [ { "framework": "net10.0",
                "transitivePackages": [ { "id": "Newtonsoft.Json", "resolvedVersion": "12.0.1", "vulnerabilities": [ { "severity": "High", "advisoryurl": "https://github.com/advisories/GHSA-5crp-9r3c-p9vr" } ] } ] } ] },
            { "path": "C:/src/Clean/Clean.csproj" }
          ]
        }
        """;

    private const string NoneVulnerable = """{ "sources": ["https://api.nuget.org/v3/index.json"], "projects": [ { "path": "/src/Shop.csproj" } ] }""";

    private readonly TempDir _temp = new();
    private readonly FakeGit _git = new();
    private readonly FakeCli _cli = new();
    private readonly string _repo;
    private readonly string _solution;

    public PrCheckerTests()
    {
        _temp.Create("shop/.git");
        _repo = Path.Combine(_temp.Root, "shop");
        _solution = _temp.Write("shop/Shop.slnx", "<Solution />");
        _temp.Write("shop/tests/Shop.Tests/Shop.Tests.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="xunit.v3" Version="3.2.0" /></ItemGroup></Project>""");
        _cli.Answer = arguments => arguments[0] switch
        {
            "test" => (0, "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 9 ms - Shop.Tests.dll (net10.0)"),
            "list" => (0, NoneVulnerable),
            _ => (0, string.Empty),
        };
    }

    public void Dispose() => _temp.Dispose();

    private Task<PrCheckReport> RunAsync(params PrCheckKind[] checks) =>
        new PrChecker(_git, _cli).RunAsync(new PrCheckRequest(_repo, _solution, "Release", (checks.Length > 0 ? checks : Enum.GetValues<PrCheckKind>()).ToHashSet()),
            cancellationToken: TestContext.Current.CancellationToken);

    private static PrCheckResult Of(PrCheckReport report, PrCheckKind kind) => report.Results.Single(r => r.Kind == kind);

    [Fact]
    public async Task A_clean_repository_is_ready_and_no_command_writes_to_the_code()
    {
        var report = await RunAsync();

        Assert.True(PrChecker.IsReady(report.Results));
        Assert.All(report.Results, r => Assert.Equal(PrCheckState.Passed, r.State));
        Assert.Equal(Enum.GetValues<PrCheckKind>(), report.Results.Select(r => r.Kind));
        Assert.Equal("3 tests passed.", Of(report, PrCheckKind.Tests).Summary);
        Assert.Equal(
        [
            $"restore {_solution} -p:RestoreLockedMode=true",
            $"build {_solution} --no-restore --no-incremental -c Release",
            $"test {_solution} --no-build -c Release",
            $"format {_solution} --verify-no-changes --no-restore",
            $"list {_solution} package --vulnerable --include-transitive --format json",
        ], _cli.Calls);
        Assert.All(_git.Calls, c => Assert.Matches("^(status|ls-files) ", c.Command));
        Assert.Empty(report.ChangedFiles);
    }

    [Fact]
    public async Task A_broken_build_leaves_the_tests_unchecked()
    {
        _cli.Answer = arguments => arguments[0] == "build"
            ? (1, "/src/Shop/X.cs(1,19): error CS0029: Cannot convert [/src/Shop/Shop.csproj]\n/src/Shop/Y.cs(2,1): warning CS0219: Unused [/src/Shop/Shop.csproj]")
            : (0, NoneVulnerable);
        var report = await RunAsync();

        var build = Of(report, PrCheckKind.Build);
        Assert.Equal((PrCheckState.Failed, "1 error."), (build.State, build.Summary));
        Assert.Equal([("CS0029", false), ("CS0219", true)], build.Findings.Select(f => (f.Title, f.IsWarning)));
        Assert.Equal(PrCheckState.NotRun, Of(report, PrCheckKind.Tests).State);
        Assert.DoesNotContain(_cli.Calls, c => c.StartsWith("test", StringComparison.Ordinal));
        Assert.Equal(PrCheckState.Passed, Of(report, PrCheckKind.Format).State);
        Assert.False(PrChecker.IsReady(report.Results));
    }

    [Fact]
    public async Task A_failed_restore_still_checks_the_packages()
    {
        _cli.Answer = arguments => arguments[0] == "restore"
            ? (1, "/src/Shop/Shop.csproj : error NU1903: Warning As Error: Package 'Newtonsoft.Json' 12.0.1 has a known high severity vulnerability, https://x [/src/Shop.slnx]")
            : (0, VulnerableJson);
        var report = await RunAsync();

        Assert.Equal("NU1903", Assert.Single(Of(report, PrCheckKind.Build).Findings).Title);
        Assert.Equal(PrCheckState.NotRun, Of(report, PrCheckKind.Tests).State);
        Assert.Equal(PrCheckState.NotRun, Of(report, PrCheckKind.Format).State);
        Assert.Equal((PrCheckState.Failed, 2), (Of(report, PrCheckKind.Packages).State, Of(report, PrCheckKind.Packages).Findings.Count));
        Assert.Equal(2, _cli.Calls.Count);
    }

    [Fact]
    public async Task What_could_not_be_checked_never_counts_as_ready()
    {
        // No dotnet, no solution, no tests, a feed without an answer: none of them says the code is fine.
        _cli.Answer = _ => (-1, "dotnet was not found. Install .NET or add it to PATH.");
        var report = await RunAsync(PrCheckKind.Build, PrCheckKind.Tests);
        Assert.All(report.Results, r => Assert.Equal((PrCheckState.NotRun, "dotnet was not found. Install .NET or add it to PATH."), (r.State, r.Summary)));
        Assert.False(PrChecker.IsReady(report.Results));

        _cli.Answer = arguments => arguments[0] == "list"
            ? (1, """{ "problems": [ { "level": "error", "text": "No assets file was found." } ], "projects": [ { "path": "/src/Shop.csproj" } ] }""")
            : (0, "No test is available in Shop.Tests.dll.");
        report = await RunAsync(PrCheckKind.Tests, PrCheckKind.Packages);
        Assert.All(report.Results, r => Assert.Equal(PrCheckState.NotRun, r.State));
        Assert.Contains($"test {_solution} --no-restore -c Release", _cli.Calls);

        report = await new PrChecker(_git, _cli).RunAsync(new PrCheckRequest(_repo, null, "Debug", new HashSet<PrCheckKind> { PrCheckKind.Build }), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(PrCheckState.NotRun, Assert.Single(report.Results).State);
        Assert.False(PrChecker.IsReady([]));
    }

    [Fact]
    public async Task Feeds_without_nuget_org_are_told_from_no_vulnerabilities()
    {
        _cli.Answer = _ => (0, """{ "sources": ["https://pkgs.company.test/index.json"], "projects": [ { "path": "/src/Shop.csproj" } ] }""");
        Assert.Equal(PrCheckState.Warnings, Of(await RunAsync(PrCheckKind.Packages), PrCheckKind.Packages).State);
    }

    [Fact]
    public async Task Formatting_shows_one_row_for_each_file()
    {
        _cli.Answer = arguments => arguments[0] == "format"
            ? (2, """
                /src/Shop/Price.cs(4,29): error WHITESPACE: Fix whitespace formatting. Delete 1 characters. [/src/Shop/Shop.csproj]
                /src/Shop/Price.cs(2,1): error WHITESPACE: Fix whitespace formatting. Insert '\n'. [/src/Shop/Shop.csproj]
                /src/Shop/Order.cs(7,1): error IDE0055: Fix formatting [/src/Shop/Shop.csproj]
                """)
            : (0, string.Empty);
        var format = Of(await RunAsync(PrCheckKind.Format), PrCheckKind.Format);
        Assert.Equal("2 files to format.", format.Summary);
        Assert.Equal([("Price.cs", 2, "2 places: spaces and line breaks"), ("Order.cs", 7, "1 place: IDE0055 Fix formatting")],
            format.Findings.Select(f => (f.Title, f.Line!.Value, f.Detail)));

        // Failing without naming a file isn't about the formatting.
        _cli.Answer = arguments => arguments[0] == "format" ? (1, "Unhandled exception: no MSBuild") : (0, string.Empty);
        Assert.Equal(PrCheckState.NotRun, Of(await RunAsync(PrCheckKind.Format), PrCheckKind.Format).State);
    }

    [Fact]
    public async Task Tests_on_the_testing_platform_get_its_arguments()
    {
        _temp.Write("shop/global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");
        await RunAsync(PrCheckKind.Tests);
        Assert.Contains($"test --solution {_solution} --no-restore -c Release", _cli.Calls);
    }

    [Fact]
    public async Task Secrets_count_only_in_files_that_go_in_the_pull_request()
    {
        const string settings = """{ "ApiKey": "abcdef123456" }""";
        _temp.Write("shop/appsettings.json", settings);
        _temp.Write("shop/appsettings.New.json", settings);
        _temp.Write("shop/appsettings.Local.json", settings);
        _git.Answer = (_, arguments) => new GitResult(0, arguments.Contains("--others") ? "appsettings.New.json\0" : arguments[0] == "ls-files" ? "appsettings.json\0" : string.Empty, string.Empty);

        var secrets = Of(await RunAsync(PrCheckKind.Secrets), PrCheckKind.Secrets);
        Assert.Equal(["appsettings.json", "appsettings.New.json"], secrets.Findings.Select(f => Path.GetFileName(f.File)).Order());
        Assert.Contains("1 more in files git ignores", secrets.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(secrets.Findings, f => f.Detail.Contains("abcdef123456", StringComparison.Ordinal));
        Assert.Empty(_cli.Calls);

        // Without git's answer they all count.
        _git.Answer = (_, _) => null;
        Assert.Equal(3, Of(await RunAsync(PrCheckKind.Secrets), PrCheckKind.Secrets).Findings.Count);
    }

    [Fact]
    public async Task Files_a_test_writes_are_told()
    {
        _temp.Write("shop/notes.txt", "mine");
        _temp.Write("shop/snapshot.txt", "old");
        _git.Answer = (_, arguments) => new GitResult(0, arguments.Contains("-z") ? " M notes.txt\0 M snapshot.txt\0" : string.Empty, string.Empty);
        _cli.Answer = arguments =>
        {
            if (arguments[0] == "test")
            {
                _temp.Write("shop/snapshot.txt", "written again");
            }

            return (0, string.Empty);
        };
        Assert.Equal(["snapshot.txt"], (await RunAsync(PrCheckKind.Tests)).ChangedFiles);
    }

    [Fact]
    public void Solutions_come_before_projects_and_the_nearest_first()
    {
        _temp.Write("shop/Shop.sln", string.Empty);
        _temp.Write("shop/external/Kit/Kit.sln", string.Empty);
        _temp.Write("shop/Api.slnf", string.Empty);
        Assert.Equal(["Shop.slnx", "Kit.sln", "Api.slnf"], PrChecker.Targets(_repo, TestContext.Current.CancellationToken).Select(Path.GetFileName));

        _temp.Write("lib/Lib.csproj", "<Project />");
        Assert.Equal(["Lib.csproj"], PrChecker.Targets(Path.Combine(_temp.Root, "lib"), TestContext.Current.CancellationToken).Select(Path.GetFileName));
    }

    // ------------------------------------------------------------ the tool

    private async Task<(PrCheckViewModel Vm, Services.ToolHost Host)> OpenAsync()
    {
        var host = TestHost.Create(Path.Combine(_temp.Root, "settings.json"));
        host.Workspace.SetFolder(_temp.Root);
        var vm = new PrCheckViewModel(host, new PrChecker(_git, _cli), () => []);
        await vm.StartAsync();
        await vm.Loading;
        return (vm, host);
    }

    [Fact]
    public async Task One_press_gives_the_verdict_and_the_list_to_fix()
    {
        var (vm, host) = await OpenAsync();
        Assert.Empty(_cli.Calls); // opening the tool runs nothing
        Assert.Equal(("shop", "Shop.slnx"), (vm.Repository?.Name, vm.Target?.Name));

        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal(("Ready for the pull request.", "good"), (vm.Verdict, vm.VerdictClass));
        Assert.True(vm.CanRun);

        _cli.Answer = arguments => arguments[0] == "format" ? (2, $"{Path.Combine(_repo, "Price.cs")}(4,29): error WHITESPACE: Fix. [x.csproj]") : (0, NoneVulnerable);
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal("To fix before the pull request: formatting. Not checked: tests.", vm.Verdict);
        Assert.Equal(PrCheckKind.Format, vm.Selected.Kind);
        Assert.Equal("Price.cs:4", Assert.Single(vm.Selected.Findings).Place);
        Assert.True(vm.CanFixFormat);

        await vm.CopyReportCommand.ExecuteAsync(null);
        Assert.Contains("- Price.cs:4 Price.cs: 1 place", await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);
    }

    private const string Messy = "class Price\n{\n        int Value;\n}\n";
    private const string Tidy = "class Price\n{\n    int Value;\n}\n";

    /// <summary>A repository with a file to format; dotnet format writes it when it is told to.</summary>
    private async Task<(PrCheckViewModel Vm, TestHost.Answers Dialogs, TestHost.OpenedTools Opened, string File)> UnformattedAsync(Action<string>? fix = null)
    {
        var file = _temp.Write("shop/Price.cs", Messy);
        _cli.Answer = arguments =>
        {
            if (arguments[0] != "format")
            {
                return arguments[0] switch { "test" => (0, "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 9 ms - Shop.Tests.dll (net10.0)"), "list" => (0, NoneVulnerable), _ => (0, string.Empty) };
            }

            if (!arguments.Contains("--verify-no-changes"))
            {
                (fix ?? (f => File.WriteAllText(f, Tidy)))(file);
                return (0, "Formatted 1 of 2 files.");
            }

            return File.ReadAllText(file) == Tidy ? (0, string.Empty) : (2, $"{file}(3,1): error WHITESPACE: Fix. [x.csproj]");
        };
        var host = TestHost.Answering(out var dialogs, out var opened);
        host.Workspace.SetFolder(_temp.Root);
        var vm = new PrCheckViewModel(host, new PrChecker(_git, _cli), () => []);
        await vm.StartAsync();
        await vm.Loading;
        await vm.RunCommand.ExecuteAsync(null);
        return (vm, dialogs, opened, file);
    }

    [Fact]
    public async Task The_formatting_is_fixed_after_asking_and_only_it_is_checked_again()
    {
        var (vm, dialogs, _, file) = await UnformattedAsync();
        Assert.True(vm.CanFixFormat);
        _git.Answer = (_, arguments) => new GitResult(0, arguments.Contains("-z") ? " M Price.cs\0" : string.Empty, string.Empty);
        dialogs.Answer = 1;
        _cli.Calls.Clear();
        await vm.FixFormatCommand.ExecuteAsync(null);
        Assert.Empty(_cli.Calls);
        Assert.Contains("Format 1 file?", Assert.Single(dialogs.Asked), StringComparison.Ordinal);
        Assert.Contains("It has changes that aren't committed", dialogs.Asked[0], StringComparison.Ordinal);
        Assert.Equal(Messy, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));

        dialogs.Answer = 0;
        await vm.FixFormatCommand.ExecuteAsync(null);
        Assert.Equal([$"format {_solution} --no-restore --verbosity normal", $"restore {_solution} -p:RestoreLockedMode=true", $"format {_solution} --verify-no-changes --no-restore"], _cli.Calls);
        Assert.Equal(Tidy, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal(PrCheckState.Passed, vm.Checks.Single(c => c.Kind == PrCheckKind.Format).State);
        Assert.Contains("Formatted 1 of 2 files.", vm.Checks.Single(c => c.Kind == PrCheckKind.Format).Output, StringComparison.Ordinal);
        Assert.Equal([PrCheckKind.Build, PrCheckKind.Tests], vm.Checks.Where(c => c.IsStale).Select(c => c.Kind));
        Assert.Equal(("Nothing to fix, but build, tests ran on the code from before: press Check once more.", "warn"), (vm.Verdict, vm.VerdictClass));
        Assert.False(vm.CanFixFormat);
        Assert.True(vm.CanUndoFormat);

        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(Messy, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.True(vm.CanFixFormat);
        Assert.DoesNotContain(vm.Checks, c => c.IsStale);
        Assert.Equal("To fix before the pull request: formatting.", vm.Verdict);

        await vm.FixFormatCommand.ExecuteAsync(null);
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal("Ready for the pull request.", vm.Verdict);
    }

    [Fact]
    public async Task What_has_no_automatic_fix_stays_in_the_list()
    {
        var (vm, _, _, _) = await UnformattedAsync(_ => { });
        await vm.FixFormatCommand.ExecuteAsync(null);
        Assert.False(vm.CanFixFormat);
        Assert.True(vm.ShowsFormat);
        Assert.Contains("no automatic fix", vm.FormatHint, StringComparison.Ordinal);
        Assert.Single(vm.Selected.Findings);
        Assert.False(vm.CanUndo);
        Assert.DoesNotContain(vm.Checks, c => c.IsStale);
    }

    [Fact]
    public async Task Stopping_the_formatting_keeps_an_undo_for_what_it_wrote()
    {
        var (vm, _, _, file) = await UnformattedAsync();
        var block = _cli.Block = new TaskCompletionSource();
        var fix = vm.FixFormatCommand.ExecuteAsync(null);
        await block.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(file, Tidy, TestContext.Current.CancellationToken);
        vm.StopCommand.Execute(null);
        await fix.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(vm.CanRun);
        Assert.True(vm.CanUndoFormat);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(Messy, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Findings_open_the_tool_that_fixes_them()
    {
        var project = _temp.Write("shop/src/Api/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
        var settings = _temp.Write("shop/src/Api/appsettings.json", """{ "Payments": { "ApiKey": "correct-horse-99-battery" } }""");
        var before = await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken);
        _git.Answer = (_, arguments) => new GitResult(0, arguments[0] == "ls-files" ? "src/Api/appsettings.json\0" : string.Empty, string.Empty);
        var (vm, _, opened, _) = await UnformattedAsync();
        _cli.Answer = arguments => arguments[0] == "list" ? (0, VulnerableJson) : (0, string.Empty);
        await vm.RunCommand.ExecuteAsync(null);

        var packages = vm.Checks.Single(c => c.Kind == PrCheckKind.Packages).Findings;
        Assert.Contains(packages, f => f.Finding.PackageId is null && f.Detail.Contains("update the package that brings it", StringComparison.Ordinal));
        await vm.UpdatePackageCommand.ExecuteAsync(packages.Single(f => f.Finding.PackageId is not null));
        var secret = Assert.Single(vm.Checks.Single(c => c.Kind == PrCheckKind.Secrets).Findings);
        await vm.OpenSecretsCommand.ExecuteAsync(secret);

        Assert.Equal([new Abstractions.ToolTarget("nuget-packages", _repo, "Newtonsoft.Json"), new Abstractions.ToolTarget("user-secrets", _repo, project)], opened.Targets);
        Assert.Equal(before, await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_check_left_out_is_remembered_and_said()
    {
        var (vm, host) = await OpenAsync();
        vm.Checks.Single(c => c.Kind == PrCheckKind.Tests).IsSelected = false;
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal("Nothing to fix. You left out: tests.", vm.Verdict);

        var again = new PrCheckViewModel(host, new PrChecker(_git, _cli), () => []);
        Assert.Equal([PrCheckKind.Tests], again.Checks.Where(c => !c.IsSelected).Select(c => c.Kind));
    }

    [Fact]
    public async Task Stop_and_closing_end_the_command_in_progress()
    {
        foreach (var close in new[] { false, true })
        {
            var (vm, _) = await OpenAsync();
            _cli.Block = new TaskCompletionSource();
            var run = vm.RunCommand.ExecuteAsync(null);
            await _cli.Block.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(vm.CanRun);
            if (close)
            {
                vm.Dispose();
            }
            else
            {
                vm.StopCommand.Execute(null);
            }

            await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.StartsWith("Stopped", vm.Verdict, StringComparison.Ordinal);
            Assert.DoesNotContain(vm.Checks, c => c.State == PrCheckState.Running);
            Assert.True(vm.CanRun);
        }
    }

    internal sealed class FakeCli : DotnetStream
    {
        public List<string> Calls { get; } = [];

        public Func<IReadOnlyList<string>, (int ExitCode, string Output)> Answer { get; set; } = _ => (0, string.Empty);

        /// <summary>When set, a command says it started and only ends when it is cancelled.</summary>
        public TaskCompletionSource? Block { get; set; }

        public string DotnetPath => "dotnet";

        public Task<CliResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default) => throw new NotSupportedException();

        public async Task<int> StreamAsync(string? workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout, Action<string, bool> onLine, CancellationToken ct = default)
        {
            Calls.Add(string.Join(' ', arguments));
            if (Block is not null)
            {
                Block.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            var (exitCode, output) = Answer(arguments);
            foreach (var line in output.ReplaceLineEndings("\n").Split('\n'))
            {
                onLine(line, false);
            }

            return exitCode;
        }
    }
}
