using System.Collections.ObjectModel;
using DevToolsHub.Abstractions;
using DevToolsHub.Collector.Core.Models;
using DevToolsHub.Collector.Core.Services;
using DevToolsHub.Collector.UI.ViewModels;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.ViewModels;
using NSubstitute;
using TempDir = DevToolsHub.Tests.DotnetEnv.TempDir;

namespace DevToolsHub.Tests;

/// <summary>Tools that apply a fix, or open the one that does, instead of a command to copy.</summary>
public sealed class HubV140Tests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly PrCheckerTests.FakeCli _cli = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------ settings in an appsettings file

    private static string Added(string? text, params string[] keys)
    {
        var result = SettingsInserter.Add(text, keys);
        Assert.Null(result.Error);
        Assert.Empty(result.Skipped);

        // What goes in is what the file has more, and nothing else changed.
        var before = string.IsNullOrWhiteSpace(text) ? [] : SettingsFlattener.Flatten(text).Entries;
        var after = SettingsFlattener.Flatten(result.Text).Entries;
        Assert.Equal(before, after.Where(e => before.Any(b => b.Key.Equals(e.Key, StringComparison.OrdinalIgnoreCase))));
        Assert.All(keys, k => Assert.Contains(after, e => e.Key.Equals(k, StringComparison.OrdinalIgnoreCase) && e.Value?.Length == 0));
        return result.Text;
    }

    [Fact]
    public void Missing_settings_go_inside_their_sections_and_the_rest_of_the_file_stays()
    {
        const string Text = """
            {
                // The shop
                "Books": {
                    "Db": "#{BooksDb}#", // from the Library
                    "Mail": { "Host": "mail" }
                    // More here
                },
                /* , not a comma */
                "AllowedHosts": "*" // all, for now
            }
            """;
        const string Expected = """
            {
                // The shop
                "Books": {
                    "Db": "#{BooksDb}#", // from the Library
                    "Mail": { "Host": "mail",
                        "From": ""
                    },
                    // More here
                    "ApiKey": "",
                    "Tax": {
                        "Rate": ""
                    }
                },
                /* , not a comma */
                "AllowedHosts": "*", // all, for now
                "Payments": {
                    "Key": ""
                }
            }
            """;
        string[] keys = ["books:ApiKey", "Books:Tax:Rate", "Payments:Key", "Books:Mail:From"];
        Assert.Equal(Expected.ReplaceLineEndings("\n"), Added(Text.ReplaceLineEndings("\n"), keys));
        Assert.Equal(Expected.ReplaceLineEndings("\r\n"), Added(Text.ReplaceLineEndings("\r\n"), keys));
    }

    [Theory]
    [InlineData("{}", "{\n  \"A\": \"\"\n}")]
    [InlineData("{ }\n", "{\n  \"A\": \"\"\n}\n")]
    [InlineData("{ \"B\": 1 }", "{ \"B\": 1,\n  \"A\": \"\"\n}")]
    [InlineData("{\n\t\"B\": 1,\n}\n", "{\n\t\"B\": 1,\n\t\"A\": \"\"\n}\n")]
    [InlineData("{\n  \"B\": 1 // one, two\n}", "{\n  \"B\": 1, // one, two\n  \"A\": \"\"\n}")]
    [InlineData("{\n  \"é\": \"ã\" /* , */ , // x\n}", "{\n  \"é\": \"ã\" /* , */ , // x\n  \"A\": \"\"\n}")]
    [InlineData("{\n  // nothing yet\n}", "{\n  // nothing yet\n  \"A\": \"\"\n}")]
    public void Every_way_a_section_can_end(string before, string after) => Assert.Equal(after, Added(before, "A"));

    [Fact]
    public void A_new_file_a_list_and_a_value_in_the_way()
    {
        Assert.Equal("""{"Shops":[{"Name":"","Url":""},{"Name":""}],"X":{"Y":""}}""",
            string.Concat(Added(null, "Shops:0:Name", "Shops:0:Url", "Shops:1:Name", "X:Y").Where(c => !char.IsWhiteSpace(c))));

        var result = SettingsInserter.Add("""{ "Books": "off", "Shops": [ 1 ], "A": 1 }""", ["Books:Db", "Shops:1", "a", "B"]);
        Assert.Equal(["Books:Db", "Shops:1", "a"], result.Skipped);
        Assert.Equal(["B"], result.Added);
        Assert.NotNull(SettingsInserter.Add("""{ "A": }""", ["B"]).Error);
        Assert.NotNull(SettingsInserter.Add("[]", ["B"]).Error);
    }

    [Fact]
    public async Task The_matrix_writes_what_is_missing_after_showing_it()
    {
        _temp.Write("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web" />""");
        _temp.Write("Shop/Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            var key = builder.Configuration["Books:ApiKey"];
            """);
        _temp.Write("Shop/appsettings.json", """{ "Books": { "Db": "a" } }""");
        const string Production = "{\n  // Production\n  \"Books\": {\n    \"Db\": \"#{BooksDb}#\"\n  }\n}\n";
        var file = _temp.Write("Shop/appsettings.Production.json", Production);
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new SettingsMatrixViewModel(host, () => [], Path.Combine(_temp.Root, "secrets"));
        await vm.StartAsync();
        await vm.CodeReading;
        Assert.Equal("Production", vm.LibraryEnvironment);

        vm.AddMissingCommand.Execute(null);
        Assert.True(vm.IsAdding);
        Assert.Equal(("appsettings.Production.json", Production), (vm.AddingFile, vm.AddingBefore));
        Assert.Equal(Production, await File.ReadAllTextAsync(file, Token));
        vm.CloseAddingCommand.Execute(null);
        await vm.WriteMissingCommand.ExecuteAsync(null);
        Assert.Equal(Production, await File.ReadAllTextAsync(file, Token));

        vm.AddMissingCommand.Execute(null);
        await vm.WriteMissingCommand.ExecuteAsync(null);
        await vm.CodeReading;
        Assert.Equal("{\n  // Production\n  \"Books\": {\n    \"Db\": \"#{BooksDb}#\",\n    \"ApiKey\": \"\"\n  }\n}\n", await File.ReadAllTextAsync(file, Token));
        Assert.False(vm.IsAdding);

        // In the file: an empty value is for the deployment to fill in, and Copy missing still has its name.
        Assert.False(vm.Rows.Single(r => r.Key == "Books:ApiKey").HasProblem);
        await vm.CopyVariablesCommand.ExecuteAsync(SettingsKeyStyle.Dot);
        Assert.Contains("Books.ApiKey=", await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);
        vm.AddMissingCommand.Execute(null);
        Assert.False(vm.IsAdding);

        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(Production, await File.ReadAllTextAsync(file, Token));

        vm.LoadExample();
        vm.AddMissingCommand.Execute(null);
        Assert.False(vm.IsAdding);
    }

    // ------------------------------------------------------------ restore after writing

    [Fact]
    public async Task Restore_runs_on_every_solution_and_says_what_stopped_it()
    {
        _temp.Create("shop/.git");
        var solution = _temp.Write("shop/Shop.slnx", "<Solution />");
        var other = _temp.Write("shop/tools/Tools.sln", string.Empty);
        _temp.Write("shop/Api.slnf");
        using var vm = new RestoreViewModel(TestHost.Memory(), new PackageRestore(_cli));
        await vm.RestoreCommand.ExecuteAsync(null);
        Assert.Empty(_cli.Calls);

        vm.Offer(Path.Combine(_temp.Root, "shop"), "Wrote 2 files.");
        Assert.True(vm.IsOffered);
        Assert.Empty(_cli.Calls); // only when it is pressed
        _cli.Answer = arguments => arguments[1] == other ? (1, $"{other} : error NU1100: Unable to resolve 'Book.Kit (>= 2.0.0)'. [{other}]") : (0, string.Empty);
        await vm.RestoreCommand.ExecuteAsync(null);
        Assert.Equal([$"restore {solution}", $"restore {other}"], _cli.Calls);
        Assert.True(vm.IsProblem);
        Assert.Contains("NU1100 Unable to resolve", vm.Text, StringComparison.Ordinal);
        Assert.Contains("> dotnet restore", vm.Output, StringComparison.Ordinal);

        _cli.Answer = _ => (155, "  A compatible .NET SDK was not found.\n\nRequested SDK version: 11.0.100\nglobal.json file: x\n\nInstalled SDKs:\n10.0.116 [/usr/lib/dotnet/sdk]");
        await vm.RestoreCommand.ExecuteAsync(null);
        Assert.Contains("The .NET SDK 11.0.100 that global.json asks for isn't installed.", vm.Text, StringComparison.Ordinal);

        _cli.Answer = _ => (0, string.Empty);
        await vm.RestoreCommand.ExecuteAsync(null);
        Assert.False(vm.IsProblem || vm.HasOutput);
        Assert.Contains("shop restores", vm.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closing_the_tool_or_undoing_stops_the_restore()
    {
        _temp.Write("shop/Shop.slnx", "<Solution />");
        foreach (var close in new[] { false, true })
        {
            _cli.Block = new TaskCompletionSource();
            var vm = new RestoreViewModel(TestHost.Memory(), new PackageRestore(_cli));
            vm.Offer(Path.Combine(_temp.Root, "shop"), "Saved.");
            var restore = vm.RestoreCommand.ExecuteAsync(null);
            await _cli.Block.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.False(vm.CanRestore);
            if (close)
            {
                vm.Dispose();
            }
            else
            {
                vm.Close();
            }

            await restore.WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.True(vm.CanRestore);
            Assert.Equal(close, vm.IsOffered);
            vm.Dispose();
        }
    }

    [Fact]
    public async Task Central_versions_and_nuget_config_offer_a_restore_until_the_undo()
    {
        _temp.Create("shop/.git");
        _temp.Write("shop/A/A.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Book.Kit" Version="1.0.0" /></ItemGroup></Project>""");
        _temp.Write("shop/nuget.config", """<configuration><packageSources><clear /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /><add key="Books" value="https://feed.example/v3/index.json" /></packageSources></configuration>""");
        var restore = new PackageRestore(_cli);
        using var central = new CentralPackagesViewModel(TestHost.Answering(out _, out _), new FakeDotnet(), restore) { Folder = _temp.Root };
        await central.ScanCommand.ExecuteAsync(null);
        central.Selected = central.Repositories.Single();
        await central.ApplyCommand.ExecuteAsync(null);
        Assert.True(File.Exists(Path.Combine(_temp.Root, "shop", "Directory.Packages.props")));
        Assert.True(central.Restore.IsOffered);
        await central.UndoCommand.ExecuteAsync(null);
        Assert.False(central.Restore.IsOffered);

        using var config = new NuGetConfigViewModel(TestHost.Answering(out _, out _), restore) { Folder = _temp.Root };
        await config.ScanCommand.ExecuteAsync(null);
        config.MakeSaferCommand.Execute(null);
        await config.SaveCommand.ExecuteAsync(null);
        Assert.True(config.Restore.IsOffered);
        await config.Restore.RestoreCommand.ExecuteAsync(null);
        Assert.Single(_cli.Calls);
        await config.UndoCommand.ExecuteAsync(null);
        Assert.False(config.Restore.IsOffered);
    }

    // ------------------------------------------------------------ a coverage package

    [Theory]
    [InlineData(TestRunnerMode.VSTest, "coverlet.collector", "coverlet.msbuild")]
    [InlineData(TestRunnerMode.MicrosoftTestingPlatform, "coverlet.MTP", "Microsoft.Testing.Extensions.CodeCoverage")]
    public async Task A_coverage_package_that_fits_the_runner_is_added_after_asking(TestRunnerMode mode, string first, string second)
    {
        var none = new ProjectModel { Name = "Shop.Tests", IsTestProject = true, FullPath = _temp.Write("Shop.Tests/Shop.Tests.csproj", "<Project />") };
        var other = new ProjectModel { Name = "Api.Tests", IsTestProject = true, FullPath = _temp.Write("Api.Tests/Api.Tests.csproj", "<Project />"),
            CoverageTools = { mode == TestRunnerMode.VSTest ? CoverageTool.CoverletMtp : CoverageTool.CoverletCollector } };
        none.ApplyRunnerMode(mode);
        other.ApplyRunnerMode(mode);
        var adder = Substitute.For<IPackageAdder>();
        adder.AddAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("error: no feed has it");
        var host = TestHost.Answering(out var dialogs, out _, answer: 2);
        var vm = new CollectorViewModel(host, new Collector.FakeSelectionService(), Substitute.For<IReportGeneratorService>(), adder)
        {
            SolutionPath = _temp.Write("Shop.slnx", "<Solution />"),
            RunnerMode = mode,
            TestProjects = new ObservableCollection<ProjectModel>([none, other]),
        };

        // The other runner's package is a choice to make, not one that is missing.
        Assert.False(vm.MissingCoverlet.Single(p => p.Project == other).CanAdd);
        var problem = vm.MissingCoverlet.Single(p => p.Project == none);
        Assert.Equal([first, second], problem.Packages);

        await vm.AddCoveragePackageCommand.ExecuteAsync(problem);
        Assert.Empty(adder.ReceivedCalls());
        dialogs.Answer = 1;
        await vm.AddCoveragePackageCommand.ExecuteAsync(problem);
        await adder.Received(1).AddAsync(none.FullPath, second, Arg.Any<CancellationToken>());
        Assert.Contains("no feed has it", vm.StatusMessage, StringComparison.Ordinal);
        Assert.False(vm.IsBusy);
    }

    // ------------------------------------------------------------ from one tool to another

    [Fact]
    public async Task A_tool_opens_another_and_says_when_it_is_turned_off()
    {
        var store = new HubSettingsStore(Path.Combine(_temp.Root, "settings.json"));
        var shell = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        shell.Host = TestHost.Create(store, shell);
        await shell.OpenAsync(new ToolTarget("pr-check", _temp.Root));
        Assert.IsType<PrCheckViewModel>(shell.CurrentTool);

        await shell.OpenAsync(new ToolTarget("not-a-tool", _temp.Root));
        Assert.IsType<PrCheckViewModel>(shell.CurrentTool);
        shell.CloseTools();
    }

    [Fact]
    public async Task An_upgraded_repository_goes_to_ready_for_a_pr()
    {
        _temp.Create("shop/.git");
        _temp.Write("shop/A/A.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""");
        var host = TestHost.Answering(out _, out var opened);
        using var vm = new DotnetUpgradeViewModel(host, new FakeDotnet(), Substitute.For<DevToolsHub.Packages.Core.Services.IPackageSource>(), TimeProvider.System) { Folder = _temp.Root };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.False(vm.CanCheck);
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.True(vm.CanCheck);
        Assert.Empty(opened.Targets);
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal([new ToolTarget("pr-check", Path.Combine(_temp.Root, "shop"))], opened.Targets);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.False(vm.CanCheck);
    }
}
