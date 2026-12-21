using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.ViewModels;
using ArchTeck.AppKit.Updates;

namespace DevToolsHub.Tests;

public sealed class HubV114Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v114").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---------------------------------------------------------------- central packages: properties and frameworks

    [Fact]
    public async Task Projects_on_different_frameworks_move_to_the_one_picked()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "shop")).FullName;
        var api = Write(repo, "Api/Api.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>""");
        var lib = Write(repo, "Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>""");

        var analysis = CentralPackages.Analyse(repo, TestContext.Current.CancellationToken);
        var framework = analysis.CommonProperties.Single(p => p.Name == "TargetFramework");
        Assert.True(framework.Differs);
        Assert.False(framework.MoveByDefault);
        Assert.Equal(["net8.0", "net10.0"], framework.Values);
        Assert.Equal("net10.0", framework.Value);
        Assert.True(analysis.CommonProperties.Single(p => p.Name == "Nullable").MoveByDefault);

        // Neither: the user types net11.0.
        var changes = CentralPackages.Plan(analysis, [new PropertyChoice("TargetFramework", "net11.0", Move: true)], keepOwnVersions: false);
        await CentralPackages.ApplyAsync(changes, TestContext.Current.CancellationToken);

        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", await File.ReadAllTextAsync(Path.Combine(repo, "Directory.Build.props"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.DoesNotContain("TargetFramework", await File.ReadAllTextAsync(api, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("<Nullable>enable</Nullable>", await File.ReadAllTextAsync(lib, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_framework_already_in_directory_build_props_can_move_up()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "central")).FullName;
        Write(repo, "Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n");
        var app = Write(repo, "App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>""");

        var analysis = CentralPackages.Analyse(repo, TestContext.Current.CancellationToken);
        var framework = analysis.CommonProperties.Single(p => p.Name == "TargetFramework");
        Assert.True(framework.IsInBuildProps);
        Assert.False(framework.MoveByDefault);

        var changes = CentralPackages.Plan(analysis, [new PropertyChoice("TargetFramework", "net11.0", Move: false)], keepOwnVersions: false);
        var props = Assert.Single(changes);
        Assert.Equal("<Project>\n  <PropertyGroup>\n    <TargetFramework>net11.0</TargetFramework>\n    <Nullable>enable</Nullable>\n  </PropertyGroup>\n</Project>\n", props.After);
        await CentralPackages.ApplyAsync(changes, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("TargetFramework", await File.ReadAllTextAsync(app, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public void One_project_can_take_a_new_framework_in_place()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "single")).FullName;
        var app = Write(repo, "App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");

        var analysis = CentralPackages.Analyse(repo, TestContext.Current.CancellationToken);
        var row = Assert.Single(analysis.CommonProperties);
        Assert.False(row.MoveByDefault);
        var change = Assert.Single(CentralPackages.Plan(analysis, [new PropertyChoice("TargetFramework", "net11.0", Move: false)], keepOwnVersions: false));
        Assert.Equal(app, change.Path);
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", change.After, StringComparison.Ordinal);
    }

    [Fact]
    public void Property_rows_only_change_files_once_a_value_is_picked()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "rows")).FullName;
        Write(repo, "A/A.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""");
        Write(repo, "B/B.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>""");
        var row = new CommonPropertyViewModel(CentralPackages.Analyse(repo, TestContext.Current.CancellationToken).CommonProperties.Single(), () => { });

        Assert.Null(row.Choice);
        Assert.Contains("net11.0", row.Options);
        Assert.Contains("net8.0 (A)", row.FoundText, StringComparison.Ordinal);
        row.Value = "net11.0";
        Assert.Equal(new PropertyChoice("TargetFramework", "net11.0", Move: false), row.Choice);
        Assert.Equal("→ net11.0 in each project", row.EffectText);
        row.IsChecked = true;
        Assert.Equal(new PropertyChoice("TargetFramework", "net11.0", Move: true), row.Choice);
    }

    [Theory]
    [InlineData("net8.0", "8.0.100")]
    [InlineData("net11.0-windows", "11.0.100")]
    [InlineData("net8.0;net10.0", "10.0.100")]
    [InlineData("netstandard2.0", null)]
    [InlineData("net48", null)]
    public void The_sdk_follows_the_framework(string framework, string? sdk) => Assert.Equal(sdk, CentralPackages.SdkFor(framework));

    [Fact]
    public void Global_json_is_written_or_changed_keeping_its_other_values()
    {
        var created = CentralPackages.GlobalJson(null, new GlobalJsonChoice("11.0.100", "latestFeature", AllowPrerelease: false, MicrosoftTestingPlatform: true));
        Assert.Equal("""
            {
              "sdk": {
                "version": "11.0.100",
                "rollForward": "latestFeature",
                "allowPrerelease": false
              },
              "test": {
                "runner": "Microsoft.Testing.Platform"
              }
            }

            """.ReplaceLineEndings("\n"), created);

        const string Existing = "{\r\n    // pinned\r\n    \"sdk\": { \"version\": \"8.0.100\", \"paths\": [\".dotnet\"] },\r\n    \"msbuild-sdks\": { \"My.Sdk\": \"1.0.0\" }\r\n}\r\n";
        Assert.Equal("8.0.100", CentralPackages.GlobalJsonSdk(Existing));
        var changed = CentralPackages.GlobalJson(Existing, new GlobalJsonChoice("11.0.100", "latestMajor", AllowPrerelease: true, MicrosoftTestingPlatform: false));
        Assert.Equal("11.0.100", CentralPackages.GlobalJsonSdk(changed));
        Assert.Contains("\"paths\"", changed, StringComparison.Ordinal);
        Assert.Contains("\"msbuild-sdks\"", changed, StringComparison.Ordinal);
        Assert.Contains("\"rollForward\": \"latestMajor\"", changed, StringComparison.Ordinal);
        Assert.Contains("\r\n    \"sdk\"", changed, StringComparison.Ordinal);
        Assert.DoesNotContain("\"test\"", changed, StringComparison.Ordinal);
    }

    [Fact]
    public void The_plan_writes_global_json_at_the_root()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "sdk")).FullName;
        Write(repo, "App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""");
        var analysis = CentralPackages.Analyse(repo, TestContext.Current.CancellationToken);
        Assert.False(analysis.HasGlobalJson);

        var change = Assert.Single(CentralPackages.Plan(analysis, [], keepOwnVersions: false, new GlobalJsonChoice("11.0.100", "latestFeature", false, false)));
        Assert.True(change.IsNew);
        Assert.Equal(Path.Combine(repo, "global.json"), change.Path);
    }

    [Fact]
    public async Task The_tool_suggests_the_sdk_of_the_framework_picked()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_dir, "ws", "repo")).FullName;
        Write(repo, "App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""");
        var vm = new CentralPackagesViewModel(TestHost.Memory(), new FakeDotnet());
        vm.Folder = Path.Combine(_dir, "ws");
        await vm.ScanCommand.ExecuteAsync(null);
        vm.Selected = vm.Repositories.Single();

        Assert.Equal("8.0.100", vm.SdkVersion);
        Assert.Equal("Create global.json", vm.GlobalJsonTitle);
        vm.Properties.Single(p => p.Name == "TargetFramework").Value = "net11.0";
        Assert.Equal("11.0.100", vm.SdkVersion);
        Assert.Contains("NuGet packages", vm.PlanSummary, StringComparison.Ordinal);
        vm.WriteGlobalJson = true;
        Assert.Contains(vm.Changes, c => c.Name == "global.json");
    }

    // ---------------------------------------------------------------- .editorconfig: going down a profile, scores

    [Fact]
    public void Switching_down_takes_out_what_the_lighter_profile_does_not_have()
    {
        var hardened = EditorConfigProfiles.All.Single(p => p.Id == "hardened").Text;
        var essentials = EditorConfigProfiles.All.Single(p => p.Id == "essentials");
        var doc = EditorConfigDocument.Parse(hardened + "\n[*.cs]\n# mine\nmy_team_option = 1\n");

        // Adding the basics to a hardened file changes nothing: that is why a switch is needed.
        Assert.DoesNotContain(EditorConfigProfiles.Preview(doc, essentials.Text, overwrite: true), c => c.Kind != EditorConfigChangeKind.Kept);

        var changes = EditorConfigProfiles.SwitchTo(doc, essentials.Text, keepOwnKeys: true);
        Assert.Contains(changes, c => c.Kind == EditorConfigChangeKind.Removed && c.Key.StartsWith("dotnet_diagnostic.CA", StringComparison.Ordinal));
        var text = doc.ToString();
        Assert.DoesNotContain("dotnet_diagnostic.CA2100", text, StringComparison.Ordinal);
        Assert.DoesNotContain("csharp_style_namespace_declarations", text, StringComparison.Ordinal);
        Assert.Contains("my_team_option = 1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n\n", text, StringComparison.Ordinal);

        // What is left is the basics plus the file's own key.
        var expected = EditorConfigDocument.Parse(essentials.Text);
        Assert.Equal(expected.Sections.Sum(s => expected.Properties(s.Index).Count) + 1, doc.Sections.Sum(s => doc.Properties(s.Index).Count));

        var again = EditorConfigDocument.Parse(text);
        EditorConfigProfiles.SwitchTo(again, essentials.Text, keepOwnKeys: false);
        Assert.DoesNotContain("my_team_option", again.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("# mine", again.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_a_key_takes_its_comment_but_not_its_neighbours()
    {
        var doc = EditorConfigDocument.Parse("[*.cs]\n# ---- Group\n# First\na = 1\n# Second\nb = 2\n\n[*.md]\nc = 3\n");
        var a = doc.Properties(1).Single(p => p.Key == "a");
        doc.RemoveLine(a.LineNumber);
        Assert.Equal("[*.cs]\n# ---- Group\n# Second\nb = 2\n\n[*.md]\nc = 3\n", doc.ToString());
        doc.RemoveLine(doc.Properties(1).Single().LineNumber);
        Assert.Equal("[*.cs]\n\n[*.md]\nc = 3\n", doc.ToString());
        doc.RemoveSection(1);
        doc.TidyBlankLines();
        Assert.Equal("[*.md]\nc = 3\n", doc.ToString());
    }

    [Fact]
    public void Scores_rise_with_the_profiles()
    {
        int Scale(string id, string scale) => EditorConfigScoring.Score(EditorConfigProfiles.All.Single(p => p.Id == id).Text).Single(s => s.Scale == scale).Percent;

        Assert.Equal(EditorConfigScoring.Scales, EditorConfigScoring.Score(string.Empty).Select(s => s.Scale));
        Assert.Equal(100, Scale("essentials", "Editor basics"));
        Assert.Equal(0, EditorConfigScoring.Score(string.Empty).Single(s => s.Scale == "Editor basics").Percent);
        Assert.True(Scale("modern", "Code style") > Scale("essentials", "Code style"));
        Assert.True(Scale("hardened", "Security") > Scale("modern", "Security"));
        Assert.True(Scale("strict", "Security") > Scale("hardened", "Security"));
        Assert.Equal(100, Scale("strict", "Security"));
        Assert.True(Scale("strict", "Reliability") >= Scale("hardened", "Reliability"));

        var overall = EditorConfigScoring.Overall(EditorConfigScoring.Score(EditorConfigProfiles.All.Single(p => p.Id == "strict").Text));
        Assert.True(overall > EditorConfigScoring.Overall(EditorConfigScoring.Score(EditorConfigProfiles.All.Single(p => p.Id == "essentials").Text)));

        var security = EditorConfigScoring.Score("[*.cs]\ndotnet_analyzer_diagnostic.category-Security.severity = suggestion\n").Single(s => s.Scale == "Security");
        Assert.Equal(50, security.Percent);
        Assert.Equal("D", security.Grade);
        var one = EditorConfigScoring.Score("[*.cs]\ndotnet_analyzer_diagnostic.category-Security.severity = error\ndotnet_diagnostic.CA2100.severity = none\n").Single(s => s.Scale == "Security");
        Assert.StartsWith("CA2100", Assert.Single(one.Missing), StringComparison.Ordinal);

        // A folder's own section (tests) doesn't count.
        Assert.Equal(0, EditorConfigScoring.Score("[tests/**.cs]\ndotnet_analyzer_diagnostic.category-Security.severity = error\n").Single(s => s.Scale == "Security").Percent);
    }

    // ---------------------------------------------------------------- shell: closing a tool, workspace

    [Fact]
    public async Task A_closed_tool_is_let_go_and_the_home_page_shows()
    {
        var store = new HubSettingsStore(Path.Combine(_dir, "settings.json"));
        var vm = new MainWindowViewModel(ModuleCatalog.All, store, new NoUpdates());
        vm.Host = TestHost.Create(store, vm);
        vm.OpenToolCommand.Execute(vm.Tools.First(t => t.Id == "git-repos"));
        var first = vm.CurrentTool;
        Assert.True(vm.HasCurrentTool);

        await vm.CloseToolCommand.ExecuteAsync(null);
        Assert.True(vm.IsHome);
        Assert.False(vm.HasCurrentTool);
        Assert.Null(store.LoadShell().LastToolId);
        Assert.Contains("Closed", vm.StatusMessage, StringComparison.Ordinal);

        vm.OpenToolCommand.Execute(vm.Tools.First(t => t.Id == "git-repos"));
        Assert.NotSame(first, vm.CurrentTool);
    }

    [Fact]
    public void A_closed_tools_workspace_handlers_are_let_go()
    {
        var workspace = new Workspace();
        var scoped = new ScopedWorkspace(workspace);
        var calls = 0;
        scoped.FolderChanged += (_, _) => calls++;
        scoped.SetFolder(_dir);
        Assert.Equal(_dir, workspace.Folder);
        Assert.Equal(1, calls);

        scoped.Dispose();
        workspace.SetFolder(Path.GetTempPath());
        Assert.Equal(1, calls);
    }

    private static string Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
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
