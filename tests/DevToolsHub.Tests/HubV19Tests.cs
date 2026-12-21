using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.UI.ViewModels;
using DevToolsHub.ViewModels;
using ArchTeck.AppKit.Updates;

namespace DevToolsHub.Tests;

public sealed class HubV19Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v19").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---------------------------------------------------------------- tools turned off

    [Fact]
    public void A_tool_turned_off_leaves_every_list_and_is_let_go()
    {
        var store = new HubSettingsStore(Path.Combine(_dir, "settings.json"));
        var vm = NewShell(store);
        var all = vm.Tools.Count;
        vm.OpenToolCommand.Execute(vm.Tools.First(t => t.Id == "appsettings"));
        Assert.True(vm.HasCurrentTool);

        vm.GoSettingsCommand.Execute(null);
        Assert.True(vm.IsSettings);
        Assert.False(vm.HasCurrentTool);
        var toggle = vm.SettingsGroups.SelectMany(g => g.Tools).First(t => t.Tool.Id == "appsettings");
        toggle.IsEnabled = false;

        Assert.Equal(all - 1, vm.Tools.Count);
        Assert.DoesNotContain(vm.Tools, t => t.Id == "appsettings");
        Assert.DoesNotContain(vm.HomeGroups.SelectMany(g => g.Tools), t => t.Id == "appsettings");
        Assert.DoesNotContain(vm.RecentTools, t => t.Id == "appsettings");
        Assert.Contains("appsettings", store.LoadShell().DisabledTools);
        Assert.Null(store.LoadShell().LastToolId);

        // Paste anything no longer sends JSON to it.
        vm.OpenText("""{ "ConnectionStrings": { "Default": "Server=." } }""");
        Assert.NotEqual("appsettings", vm.SelectedTool?.Id);

        // A new start keeps it off; turning it on brings it back.
        var again = NewShell(store);
        Assert.Equal(all - 1, again.Tools.Count);
        again.SettingsGroups.SelectMany(g => g.Tools).First(t => t.Tool.Id == "appsettings").IsEnabled = true;
        Assert.Equal(all, again.Tools.Count);
        Assert.Empty(store.LoadShell().DisabledTools);
    }

    [Fact]
    public void A_whole_group_turns_off_and_its_home_card_goes()
    {
        var store = new HubSettingsStore(Path.Combine(_dir, "settings.json"));
        var vm = NewShell(store);
        var text = vm.SettingsGroups.First(g => g.Title == "Text");
        vm.DisableGroupCommand.Execute(text);
        Assert.DoesNotContain(vm.HomeGroups, g => g.Title == "Text");
        Assert.DoesNotContain(vm.Entries.OfType<GroupHeaderViewModel>(), h => h.Title == "Text");
        Assert.Contains("of", vm.EnabledSummary, StringComparison.Ordinal);
        vm.EnableGroupCommand.Execute(text);
        Assert.Contains(vm.HomeGroups, g => g.Title == "Text");
    }

    // ---------------------------------------------------------------- appsettings: fewer things at once

    [Fact]
    public void Appsettings_shows_copy_one_by_one_and_the_environment_box_only_when_asked()
    {
        var vm = new AppSettingsViewModel(TestHost.Memory()) { BaseJson = """{ "A": { "B": 1 } }""" };
        Assert.False(vm.ShowEnvironmentEditor);
        Assert.False(vm.CanStartCopyOneByOne);

        vm.ShowGrid = true;
        Assert.True(vm.CanStartCopyOneByOne);
        vm.StartCopyOneByOneCommand.Execute(null);
        Assert.True(vm.CopyMode);
        Assert.False(vm.CanStartCopyOneByOne);

        // Back to text ends the copying (and lets go of the keys).
        vm.ShowText = true;
        Assert.False(vm.CopyMode);

        vm.OverrideJson = """{ "A": { "B": 2 } }""";
        Assert.True(vm.ShowEnvironmentEditor);
        vm.OverrideJson = string.Empty;
        Assert.True(vm.ShowEnvironmentEditor);
        vm.ClearOverrideCommand.Execute(null);
        Assert.False(vm.ShowEnvironmentEditor);
    }

    [Fact]
    public async Task Appsettings_pastes_the_environment_file()
    {
        var host = TestHost.Memory();
        await host.Clipboard.SetTextAsync("""{ "A": { "B": 2 } }""");
        var vm = new AppSettingsViewModel(host) { BaseJson = """{ "A": { "B": 1, "C": 3 } }""", OnlyChanges = true };
        await vm.PasteOverrideCommand.ExecuteAsync(null);
        Assert.True(vm.HasOverride);
        Assert.Contains("A:B=2", vm.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("A:C", vm.Output, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- .sln to .slnx

    private const string Sln = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        # Visual Studio Version 17
        VisualStudioVersion = 17.0.31903.59
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "src", "src", "{FAB57F13-2CA2-3757-C26F-EE9B007B2062}"
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Bookstore.Api", "src\Bookstore.Api\Bookstore.Api.csproj", "{A0EEA48A-66D6-4E33-ABC1-5A270E300D04}"
        EndProject
        Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Bookstore.Tests", "tests\Bookstore.Tests\Bookstore.Tests.csproj", "{44BBB26A-E69C-4C0B-9FF8-C472F2EF78ED}"
        EndProject
        Global
        	GlobalSection(SolutionConfigurationPlatforms) = preSolution
        		Debug|Any CPU = Debug|Any CPU
        		Debug|x64 = Debug|x64
        		Release|Any CPU = Release|Any CPU
        		Release|x64 = Release|x64
        	EndGlobalSection
        	GlobalSection(ProjectConfigurationPlatforms) = postSolution
        		{A0EEA48A-66D6-4E33-ABC1-5A270E300D04}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
        	EndGlobalSection
        EndGlobal
        """;

    [Fact]
    public void Sln_is_read_without_loading_it()
    {
        var summary = SolutionFiles.Parse("Bookstore.sln", Sln);
        Assert.Equal(["src/Bookstore.Api/Bookstore.Api.csproj", "tests/Bookstore.Tests/Bookstore.Tests.csproj"], summary.Projects);
        Assert.Equal(["src"], summary.Folders);
        Assert.Equal(["Debug", "Release"], summary.Configurations);
        Assert.Equal(["Any CPU", "x64"], summary.Platforms);
        Assert.Equal("17.0.31903.59", summary.VisualStudioVersion);
        Assert.Equal("Bookstore.slnx", summary.SlnxPath);
    }

    [Fact]
    public async Task Sln_tool_lists_and_converts_with_the_sdk()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "bookstore")).FullName;
        await File.WriteAllTextAsync(Path.Combine(repo, "Bookstore.sln"), Sln, TestContext.Current.CancellationToken);
        var migrator = new FakeMigrator();
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_dir);
        var vm = new SolutionConvertViewModel(host, migrator);
        await vm.StartAsync();
        var row = Assert.Single(vm.Solutions);
        Assert.False(row.HasSlnx);
        Assert.Equal("2 projects · 1 folder", row.CountsText);

        vm.Selected = row;
        await vm.ConvertCommand.ExecuteAsync(row);
        Assert.Equal(Path.Combine(repo, "Bookstore.sln"), Assert.Single(migrator.Calls));
        Assert.True(row.HasSlnx);
        Assert.Contains("<Solution>", vm.SlnxText, StringComparison.Ordinal);
        Assert.Contains("0 without", vm.Summary, StringComparison.Ordinal);

        // Converting again asks first; the test dialogs say no.
        await vm.ConvertCommand.ExecuteAsync(row);
        Assert.Single(migrator.Calls);
    }

    [Fact]
    public async Task Sln_conversion_failures_are_explained()
    {
        var sln = Path.Combine(_dir, "Old.sln");
        await File.WriteAllTextAsync(sln, Sln, TestContext.Current.CancellationToken);
        var (ok, message) = await SolutionConverter.ConvertAsync(new FakeMigrator(missing: true), sln, TestContext.Current.CancellationToken);
        Assert.False(ok);
        Assert.Contains("9.0.200", message, StringComparison.Ordinal);
        (ok, message) = await SolutionConverter.ConvertAsync(new FakeMigrator(fails: true), sln, TestContext.Current.CancellationToken);
        Assert.False(ok);
        Assert.Contains("9.0.200", message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- central package management

    [Fact]
    public void Versions_compare_like_nuget()
    {
        Assert.Equal("1.10.0", CentralPackages.Highest(["1.9.2", "1.10.0", "1.2"]));
        Assert.Equal("2.0.0", CentralPackages.Highest(["2.0.0-preview.3", "2.0.0", "1.0.0"]));
        Assert.Equal("1.0.0", CentralPackages.Highest(["$(Version)", "1.0.0"]));
    }

    [Fact]
    public async Task Central_packages_moves_versions_and_shared_properties()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "bookstore")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        var api = Write(repo, "src/Bookstore.Api/Bookstore.Api.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">

              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <UserSecretsId>abc</UserSecretsId>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="Microsoft.EntityFrameworkCore" Version="10.0.1" />
                <PackageReference Include="Microsoft.Extensions.Http" Version="9.0.0" />
              </ItemGroup>

            </Project>

            """);
        var tests = Write(repo, "tests/Bookstore.Tests/Bookstore.Tests.csproj", """
            <?xml version="1.0" encoding="utf-8"?>
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.Extensions.Http">
                  <Version>10.0.1</Version>
                </PackageReference>
                <PackageReference Include="xunit.v3" Version="3.0.0" />
              </ItemGroup>
            </Project>
            """.ReplaceLineEndings("\r\n"));

        var analysis = CentralPackages.Analyse(repo, TestContext.Current.CancellationToken);
        Assert.Equal(2, analysis.Projects.Count);
        Assert.Equal(["Microsoft.EntityFrameworkCore", "Microsoft.Extensions.Http", "xunit.v3"], analysis.Packages.Select(p => p.Id));
        var http = analysis.Packages.Single(p => p.Id == "Microsoft.Extensions.Http");
        Assert.Equal("10.0.1", http.Version);
        Assert.True(http.HasConflict);
        Assert.Equal(["TargetFramework", "Nullable"], analysis.CommonProperties.Select(p => p.Name));

        var changes = CentralPackages.Plan(analysis, ["TargetFramework", "Nullable"], keepOwnVersions: true);
        await CentralPackages.ApplyAsync(changes, TestContext.Current.CancellationToken);

        var apiText = await File.ReadAllTextAsync(api, TestContext.Current.CancellationToken);
        Assert.Equal("""
            <Project Sdk="Microsoft.NET.Sdk.Web">

              <PropertyGroup>
                <UserSecretsId>abc</UserSecretsId>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="Microsoft.EntityFrameworkCore" />
                <PackageReference Include="Microsoft.Extensions.Http" VersionOverride="9.0.0" />
              </ItemGroup>

            </Project>

            """, apiText);

        var testsText = await File.ReadAllTextAsync(tests, TestContext.Current.CancellationToken);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <ItemGroup>", testsText, StringComparison.Ordinal);
        Assert.Contains("<PackageReference Include=\"Microsoft.Extensions.Http\">\r\n    </PackageReference>", testsText, StringComparison.Ordinal);
        Assert.DoesNotContain("PropertyGroup", testsText, StringComparison.Ordinal);

        var packages = await File.ReadAllTextAsync(Path.Combine(repo, "Directory.Packages.props"), TestContext.Current.CancellationToken);
        Assert.Contains("<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>", packages, StringComparison.Ordinal);
        Assert.Contains("<PackageVersion Include=\"Microsoft.Extensions.Http\" Version=\"10.0.1\" />", packages, StringComparison.Ordinal);
        Assert.Contains("<PackageVersion Include=\"xunit.v3\" Version=\"3.0.0\" />", packages, StringComparison.Ordinal);
        var build = await File.ReadAllTextAsync(Path.Combine(repo, "Directory.Build.props"), TestContext.Current.CancellationToken);
        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", build, StringComparison.Ordinal);

        // Done: a second look finds nothing left to move.
        var after = CentralPackages.Analyse(repo, TestContext.Current.CancellationToken);
        Assert.All(after.Packages, p => Assert.True(p.AlreadyCentral));
        Assert.Empty(CentralPackages.Plan(after, [], keepOwnVersions: false));
    }

    [Fact]
    public async Task Central_packages_adds_to_existing_props_files()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "shop")).FullName;
        Write(repo, "Directory.Packages.props", """
            <Project>
              <ItemGroup>
                <PackageVersion Include="Microsoft.Data.SqlClient" Version="6.0.0" />
              </ItemGroup>
            </Project>
            """);
        Write(repo, "Directory.Build.props", """
            <Project>
              <PropertyGroup>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        Write(repo, "A/A.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><Nullable>enable</Nullable><LangVersion>latest</LangVersion></PropertyGroup><ItemGroup><PackageReference Include="Microsoft.Data.SqlClient" Version="5.2.0" /><PackageReference Include="Azure.Identity" Version="1.13.0" /></ItemGroup></Project>""");
        Write(repo, "B/B.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><Nullable>enable</Nullable><LangVersion>latest</LangVersion></PropertyGroup></Project>""");

        var analysis = CentralPackages.Analyse(repo, TestContext.Current.CancellationToken);
        Assert.Equal("6.0.0", analysis.Packages.Single(p => p.Id == "Microsoft.Data.SqlClient").Version);
        var changes = CentralPackages.Plan(analysis, ["Nullable", "LangVersion"], keepOwnVersions: false);
        var packages = changes.Single(c => c.Path.EndsWith("Directory.Packages.props", StringComparison.Ordinal)).After;
        Assert.Equal("""
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Microsoft.Data.SqlClient" Version="6.0.0" />
                <PackageVersion Include="Azure.Identity" Version="1.13.0" />
              </ItemGroup>
            </Project>
            """, packages);
        var build = changes.Single(c => c.Path.EndsWith("Directory.Build.props", StringComparison.Ordinal)).After;
        Assert.Contains("    <Nullable>enable</Nullable>\n    <LangVersion>latest</LangVersion>\n  </PropertyGroup>", build, StringComparison.Ordinal);
        Assert.DoesNotContain("VersionOverride", changes.Single(c => c.Path.EndsWith("A.csproj", StringComparison.Ordinal)).After, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Central_packages_tool_shows_the_plan_and_writes_nothing_until_asked()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "bookstore")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        var project = Write(repo, "Api/Api.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Microsoft.Extensions.Http" Version="10.0.1" /></ItemGroup></Project>""");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_dir);
        var vm = new CentralPackagesViewModel(host, new FakeDotnet());
        await vm.StartAsync();
        var row = Assert.Single(vm.Repositories);
        Assert.Equal("1 version to move", row.StateText);
        Assert.Same(row, vm.Selected);
        Assert.Equal(2, vm.Changes.Count);
        Assert.Contains("PackageReference", vm.PreviewText, StringComparison.Ordinal);

        // The test dialogs say no: nothing is written.
        await vm.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("Version=", await File.ReadAllTextAsync(project, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(repo, "Directory.Packages.props")));
    }

    [Fact]
    public void New_tools_are_in_the_catalog()
    {
        Assert.Contains(ModuleCatalog.All, m => m.Id == "sln-to-slnx" && m.Group == ToolGroup.DotnetProject);
        Assert.Contains(ModuleCatalog.All, m => m.Id == "central-packages" && m.Group == ToolGroup.DotnetProject);
        Assert.Equal(ModuleCatalog.All.Count, ModuleCatalog.All.Select(m => m.Id).Distinct().Count());
    }

    private static string Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static MainWindowViewModel NewShell(HubSettingsStore store)
    {
        var vm = new MainWindowViewModel(ModuleCatalog.All, store, new NoUpdates());
        vm.Host = TestHost.Create(store, vm);
        return vm;
    }

    private sealed class FakeMigrator(bool missing = false, bool fails = false) : ISolutionMigrator
    {
        public List<string> Calls { get; } = [];

        public async Task<DotnetResult?> MigrateAsync(string slnPath, CancellationToken cancellationToken = default)
        {
            Calls.Add(slnPath);
            if (missing)
            {
                return null;
            }

            if (fails)
            {
                return new DotnetResult(1, string.Empty, "Unrecognized command or argument 'migrate'.");
            }

            await File.WriteAllTextAsync(Path.ChangeExtension(slnPath, ".slnx"), "<Solution>\n</Solution>\n", cancellationToken);
            return new DotnetResult(0, ".slnx file generated.", string.Empty);
        }
    }

    private sealed class NoUpdates : IUpdateService
    {
        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default) => Task.FromResult<ReleaseInfo?>(null);

        public bool IsUpdateAvailable(Version latest) => false;

        public Task<string> DownloadAssetAsync(string url, IProgress<double>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();

        public string ExtractToNewFolder(string zipPath, string? versionLabel = null) => throw new NotSupportedException();

        public bool StartUpdaterAndExit(string extractedDir) => false;
    }
}
