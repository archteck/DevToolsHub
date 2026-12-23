using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public sealed class HubV115Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v115").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---------------------------------------------------------------- central packages: ManagePackageVersionsCentrally

    [Fact]
    public async Task The_central_switch_moves_out_of_directory_build_props_and_the_projects()
    {
        Write("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n");
        Write("A/A.csproj", Project("<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>", """<PackageReference Include="Dapper" Version="2.1.0" />"""));
        Write("B/B.csproj", Project("<ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>", string.Empty));

        var changes = CentralPackages.Plan(CentralPackages.Analyse(_dir, TestContext.Current.CancellationToken), [], keepOwnVersions: false);

        Assert.Equal("<Project>\n  <PropertyGroup>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n", After(changes, "Directory.Build.props"));
        Assert.Contains("<ManagePackageVersionsCentrally>true<", After(changes, "Directory.Packages.props"), StringComparison.Ordinal);
        Assert.DoesNotContain("ManagePackageVersionsCentrally", After(changes, "A.csproj"), StringComparison.Ordinal);
        Assert.DoesNotContain(changes, c => c.Path.EndsWith("B.csproj", StringComparison.Ordinal)); // opts out: stays

        // Written, there is nothing left to do.
        await CentralPackages.ApplyAsync(changes, TestContext.Current.CancellationToken);
        Assert.Empty(CentralPackages.Plan(CentralPackages.Analyse(_dir, TestContext.Current.CancellationToken), [], keepOwnVersions: false));
    }

    [Fact]
    public void A_switch_set_in_both_files_stays_only_in_directory_packages_props()
    {
        Write("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");
        Write("Directory.Packages.props", "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");
        Write("A/A.csproj", Project("<OutputType>Exe</OutputType>", string.Empty));

        var analysis = CentralPackages.Analyse(_dir, TestContext.Current.CancellationToken);
        Assert.Equal("<Project>\n</Project>\n", Assert.Single(CentralPackages.Plan(analysis, [], keepOwnVersions: false)).After);

        // A property that moves in at the same time gets a group of its own.
        var after = After(CentralPackages.Plan(analysis, [new PropertyChoice("LangVersion", "latest", Move: true)], keepOwnVersions: false), "Directory.Build.props");
        Assert.Contains("<LangVersion>latest</LangVersion>", after, StringComparison.Ordinal);
        Assert.DoesNotContain("ManagePackageVersionsCentrally", after, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_directory_packages_props_to_write_the_switch_stays()
    {
        Write("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");
        Write("A/A.csproj", Project("<OutputType>Exe</OutputType>", string.Empty));
        Assert.Empty(CentralPackages.Plan(CentralPackages.Analyse(_dir, TestContext.Current.CancellationToken), [], keepOwnVersions: false));
    }

    // ---------------------------------------------------------------- global.json

    private const string WithRunner = "{\n  \"sdk\": { \"version\": \"10.0.100\" },\n  \"test\": { \"runner\": \"Microsoft.Testing.Platform\" }\n}\n";

    [Fact]
    public void Global_json_starts_from_the_values_of_the_file()
    {
        Assert.Equal(new GlobalJsonChoice("11.0.101", "latestMajor", false, false),
            CentralPackages.ReadGlobalJson("""{ "sdk": { "version": "11.0.101", "rollForward": "LatestMajor", "allowPrerelease": false } }"""));

        // Not in the file: what .NET does without them.
        Assert.Equal(new GlobalJsonChoice("10.0.100", "latestPatch", true, true), CentralPackages.ReadGlobalJson(WithRunner));

        // No version, no file, or not JSON: the values of a new file.
        var fresh = new GlobalJsonChoice(string.Empty, "latestFeature", false, false);
        Assert.Equal(fresh, CentralPackages.ReadGlobalJson(null));
        Assert.Equal(fresh, CentralPackages.ReadGlobalJson("{ oops"));
        Assert.Equal(fresh, CentralPackages.ReadGlobalJson("""{ "sdk": { "version": 10 }, "test": [] }"""));
    }

    [Fact]
    public void Unticking_the_testing_platform_takes_the_runner_out()
    {
        var current = CentralPackages.ReadGlobalJson(WithRunner);
        Assert.Equal(WithRunner, CentralPackages.GlobalJson(WithRunner, current)); // nothing to change: not even its layout

        var off = CentralPackages.GlobalJson(WithRunner, current with { MicrosoftTestingPlatform = false });
        Assert.DoesNotContain("\"test\"", off, StringComparison.Ordinal);
        Assert.DoesNotContain("rollForward", off, StringComparison.Ordinal);
        Assert.Contains("\"runner\": \"Microsoft.Testing.Platform\"", CentralPackages.GlobalJson(off, current), StringComparison.Ordinal);

        const string Other = """{ "sdk": { "version": "10.0.100" }, "test": { "runner": "Microsoft.Testing.Platform", "other": 1 } }""";
        var kept = CentralPackages.GlobalJson(Other, current with { MicrosoftTestingPlatform = false });
        Assert.Contains("\"other\": 1", kept, StringComparison.Ordinal);
        Assert.DoesNotContain("runner", kept, StringComparison.Ordinal);
    }

    [Fact]
    public void Installed_sdks_come_first_and_missing_frameworks_keep_a_suggestion()
    {
        var installed = CentralPackages.ParseSdkList("9.0.305 [C:\\Program Files\\dotnet\\sdk]\r\n10.0.99 [/x]\r\n10.0.116 [/x]\r\n11.0.100-rc.1 [/x]\r\nnoise\r\n");
        Assert.Equal(["11.0.100-rc.1", "10.0.116", "10.0.99", "9.0.305"], installed);
        Assert.Equal("10.0.116", CentralPackages.BestSdkFor("net10.0", installed));
        Assert.Equal("11.0.100", CentralPackages.BestSdkFor("net11.0", installed)); // only a preview is installed
        Assert.Null(CentralPackages.BestSdkFor("net48", installed));

        var offered = CentralPackages.SdkSuggestions("8.0.400", installed);
        Assert.Equal(["11.0.100", "11.0.100-rc.1", "10.0.116", "10.0.99", "9.0.305", "8.0.400", "8.0.100"], offered.Select(s => s.Version));
        Assert.Equal(["8.0.400"], offered.Where(s => s.IsInGlobalJson).Select(s => s.Version));
        Assert.False(offered[0].IsInstalled);
        Assert.Empty(CentralPackages.ParseSdkList(null));
    }

    [Fact]
    public async Task The_tool_shows_the_files_values_the_installed_sdks_and_a_diff()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "repo", ".git"));
        Write("repo/global.json", WithRunner);
        Write("repo/App/App.csproj", Project("<TargetFramework>net10.0</TargetFramework>", """<PackageReference Include="Dapper" Version="2.1.0" />"""));
        var vm = new CentralPackagesViewModel(TestHost.Memory(), new FakeDotnet { SdkList = "9.0.305 [/x]\n10.0.116 [/x]\n" }) { Folder = _dir };
        await vm.ScanCommand.ExecuteAsync(null);
        vm.Selected = vm.Repositories.Single();

        Assert.True(vm.UseTestingPlatform);
        Assert.True(vm.AllowPrerelease);
        Assert.Equal("latestPatch", vm.RollForward);
        Assert.Equal("10.0.100", vm.SdkVersion);
        Assert.Equal("installed · fits net10.0", vm.SdkSuggestions.Single(s => s.Version == "10.0.116").Note);
        Assert.Equal("in global.json · not installed here", vm.SdkSuggestions.Single(s => s.Version == "10.0.100").Note);

        vm.WriteGlobalJson = true;
        Assert.DoesNotContain(vm.Changes, c => c.Name == "global.json");
        vm.UseTestingPlatform = false;
        Assert.Contains(vm.Changes, c => c.Name == "global.json");

        var project = vm.Changes.Single(c => c.Name.EndsWith("App.csproj", StringComparison.Ordinal));
        Assert.Equal("+1 −1", project.CountsText);
        vm.SelectedChange = project;
        Assert.Equal([DiffKind.Removed, DiffKind.Added], vm.PreviewLines.Where(l => l.Kind != DiffKind.Same).Select(l => l.Kind));

        var packages = vm.Changes.Single(c => c.Change.IsNew);
        Assert.All(packages.ChangedLines, l => Assert.Equal(DiffKind.Added, l.Kind));
        Assert.Equal($"+{packages.Change.After.TrimEnd().Split('\n').Length}", packages.CountsText);
    }

    // ---------------------------------------------------------------- .editorconfig

    [Fact]
    public void Every_rule_has_an_example() =>
        Assert.Empty(EditorConfigRules.All.Where(r => string.IsNullOrWhiteSpace(r.ExampleFor(null))).Select(r => r.Key));

    [Fact]
    public void Every_example_belongs_to_a_rule()
    {
        var known = EditorConfigRules.All
            .Select(r => EditorConfigRules.DiagnosticIdOf(r.Key) ?? r.Key.Replace("dotnet_code_quality.", string.Empty, StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(EditorConfigExamples.Ids, id => Assert.Contains(id, known));
    }

    [Fact]
    public void Every_symbol_group_of_the_profiles_has_its_accessibilities()
    {
        foreach (var profile in EditorConfigProfiles.All)
        {
            Assert.Empty(GroupsWithoutAccessibilities(EditorConfigDocument.Parse(profile.Text)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Adding_or_switching_to_a_profile_completes_the_groups_of_the_file(bool switchTo)
    {
        var modern = EditorConfigProfiles.All.Single(p => p.Id == "modern").Text;
        var doc = EditorConfigDocument.Parse("root = true\n\n[*.{cs,vb}]\ndotnet_naming_symbols.constant_fields.applicable_kinds = field\ndotnet_naming_symbols.constant_fields.required_modifiers = const\n");

        var changes = switchTo ? EditorConfigProfiles.SwitchTo(doc, modern, keepOwnKeys: true) : EditorConfigProfiles.Merge(doc, modern, overwrite: false);

        Assert.Empty(GroupsWithoutAccessibilities(doc));
        var added = Assert.Single(changes, c => c.Key == "dotnet_naming_symbols.constant_fields.applicable_accessibilities");
        Assert.Equal(EditorConfigChangeKind.Added, added.Kind);
        Assert.Contains("dotnet_naming_symbols.constant_fields.applicable_accessibilities = *\n", doc.ToString(), StringComparison.Ordinal);

        // Once complete, there is nothing left to change.
        Assert.DoesNotContain(EditorConfigProfiles.Preview(doc, modern, overwrite: false), c => c.Kind != EditorConfigChangeKind.Kept);
    }

    private static IEnumerable<string> GroupsWithoutAccessibilities(EditorConfigDocument doc)
    {
        var keys = doc.Sections.SelectMany(s => doc.Properties(s.Index)).Select(p => p.Key).Where(k => k.StartsWith("dotnet_naming_symbols.", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        return keys.Select(k => k[..k.LastIndexOf('.')]).Distinct().Where(g => !keys.Contains(g + ".applicable_accessibilities"));
    }

    private static string Project(string property, string item) =>
        $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    {property}\n  </PropertyGroup>\n  <ItemGroup>\n    {item}\n  </ItemGroup>\n</Project>\n";

    private static string After(IEnumerable<FileChange> changes, string name) => changes.Single(c => c.Path.EndsWith(name, StringComparison.Ordinal)).After;

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
