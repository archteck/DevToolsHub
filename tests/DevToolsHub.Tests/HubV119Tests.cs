using System.Text.Json.Nodes;
using System.Xml.Linq;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public sealed class HubV119Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("hub119-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string relative, string text = "")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    private const string WebProject = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net8.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <!-- the database -->
            <PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" Version="8.0.4" />
            <PackageReference Include="System.IdentityModel.Tokens.Jwt" Version="8.1.0" />
            <PackageReference Include="Bookstore.Common" Version="1.0.0" />
          </ItemGroup>
        </Project>
        """;

    private void Bookstore()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Write("Bookstore.slnx", "<Solution />");
        Write("src/Api/Api.csproj", WebProject);
        Write("src/Api/appsettings.json", """{ "ConnectionStrings": { "Default": null } }""");
        Write("src/Api/appsettings.Production.json", "{ }");
        Write("src/Api/appsettings.Development.json", "{ }");
        Write("src/Api/Jobs.cs", "// class Old : BackgroundService\nclass Jobs : BackgroundService\n{\n}\n");
        Write("tests/Api.Tests/Api.Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net8.0;netstandard2.0</TargetFrameworks></PropertyGroup>
              <ItemGroup><PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.0.0" /><PackageReference Include="xunit" Version="2.0.0" /></ItemGroup>
            </Project>
            """);
        Write("global.json", """{ "sdk": { "version": "8.0.100" } }""");
    }

    // ------------------------------------------------------------ Azure Pipelines

    private static PipelineOptions Full => new()
    {
        BuildTarget = "My Shop.slnx",
        Branches = ["main", "release/*"],
        IgnoreDocs = true,
        PullRequests = true,
        SdkFromGlobalJson = true,
        SignInToFeeds = true,
        CachePackages = true,
        Test = true,
        Coverage = CoverageKind.PlatformCodeCoverage,
        PublishProject = "src/Api/Api.csproj",
        AppSettingsFiles = ["appsettings.json", "appsettings.Production.json"],
        VariableGroups = ["Build"],
        Environments =
        [
            new("Staging") { Target = DeployTarget.IisWebsite, TargetName = "Shop: staging", VariableGroup = "Shop-Staging", FillAppSettings = true },
            new("Production") { Target = DeployTarget.WindowsService, TargetName = "Shop's jobs", Folder = @"D:\Apps\Jobs", Branch = "main", FillAppSettings = true },
            new("Cloud") { Target = DeployTarget.AzureAppServiceLinux, TargetName = "shop", ServiceConnection = "azure" },
            new("Other"),
        ],
    };

    [Fact]
    public void A_full_pipeline_is_valid_yaml_with_a_stage_for_each_environment()
    {
        var root = Yaml.Parse(AzurePipelines.Write(Full))!.AsObject();
        Assert.Equal(["Build", "Deploy_Staging", "Deploy_Production", "Deploy_Cloud", "Deploy_Other"], root["stages"]!.AsArray().Select(s => (string)s!["stage"]!));
        Assert.Equal("Build", (string)root["stages"]![1]!["dependsOn"]!);
        Assert.Equal("Deploy_Staging", (string)root["stages"]![2]!["dependsOn"]!);
        Assert.Equal("Shop-Staging", (string)root["stages"]![1]!["variables"]![0]!["group"]!);

        var build = root["stages"]![0]!["jobs"]![0]!["steps"]!.AsArray();
        Assert.Contains(build, s => (string?)s!["script"] == "dotnet restore \"My Shop.slnx\" --locked-mode");
        var test = build.Single(s => (string?)s!["displayName"] == "Test")!;
        Assert.Equal("--configuration $(buildConfiguration) --no-build --coverage --coverage-output-format cobertura", (string)test["inputs"]!["arguments"]!);
        Assert.Equal("$(Pipeline.Workspace)/.nuget/packages", (string)test["env"]!["NUGET_PACKAGES"]!);

        JsonArray Steps(int stage) => root["stages"]![stage]!["jobs"]![0]!["strategy"]!["runOnce"]!["deploy"]!["steps"]!.AsArray();
        Assert.Equal("**/appsettings.json", ((string)Steps(1)[0]!["inputs"]!["jsonTargetFiles"]!).Trim());
        Assert.Equal("**/appsettings.json\n**/appsettings.Production.json", ((string)Steps(2)[0]!["inputs"]!["jsonTargetFiles"]!).Trim());
        Assert.Equal("Shop: staging", (string)Steps(1)[1]!["inputs"]!["WebSiteName"]!);
        Assert.Contains("Stop-Service -Name 'Shop''s jobs'", (string)Steps(2)[1]!["powershell"]!, StringComparison.Ordinal);
        Assert.Contains("refs/heads/main", (string)root["stages"]![2]!["condition"]!, StringComparison.Ordinal);
        Assert.Equal("VirtualMachine", (string)root["stages"]![1]!["jobs"]![0]!["environment"]!["resourceType"]!);
        Assert.Empty(AzurePipelines.Missing(Full));
    }

    [Fact]
    public void Without_environments_the_pipeline_has_only_steps()
    {
        var text = AzurePipelines.Write(new PipelineOptions { BuildTarget = "a.slnx", Branches = [], Agent = "My pool", AgentIsPool = true });
        var root = Yaml.Parse(text)!.AsObject();
        Assert.False(root.ContainsKey("stages"));
        Assert.Equal("none", (string)root["trigger"]!);
        Assert.Equal("My pool", (string)root["pool"]!["name"]!);
        Assert.Equal(3, root["steps"]!.AsArray().Count);
        Assert.Equal("11.x", (string)root["steps"]![0]!["inputs"]!["version"]!);
    }

    [Theory]
    [InlineData("main", "main")]
    [InlineData("*", "'*'")]
    [InlineData("a: b", "'a: b'")]
    [InlineData("it's # not", "'it''s # not'")]
    [InlineData("8.0", "'8.0'")]
    [InlineData("true", "'true'")]
    [InlineData("", "''")]
    [InlineData("$(Var)/x", "$(Var)/x")]
    public void Yaml_values_are_quoted_when_they_need_it(string value, string expected) => Assert.Equal(expected, AzurePipelines.Scalar(value));

    [Fact]
    public void Missing_names_are_listed()
    {
        var missing = AzurePipelines.Missing(Full with { PublishProject = "", Environments = [new("A") { Target = DeployTarget.WindowsService }, new("A")] });
        Assert.Contains(missing, m => m.StartsWith("Pick the project to publish", StringComparison.Ordinal));
        Assert.Contains("A: write the name of the Windows service.", missing);
        Assert.Contains("A: write the folder of the service on the server.", missing);
        Assert.Contains("Two environments are called A.", missing);
    }

    [Fact]
    public void The_repository_gives_the_first_options()
    {
        Bookstore();
        Write("deploy/pipelines/release.yml", "stages:\n- stage: A\n");
        Write("docker-compose.yml", "services:\n");
        var repository = AzurePipelines.Analyse(_root, TestContext.Current.CancellationToken);
        Assert.Equal(["Bookstore.slnx", "src/Api/Api.csproj", "tests/Api.Tests/Api.Tests.csproj"], repository.BuildTargets);
        Assert.Equal(["appsettings.json", "appsettings.Production.json"], Assert.Single(repository.Publishable).AppSettingsFiles);
        Assert.Equal(CoverageKind.CodeCoverage, repository.Coverage);
        Assert.Equal("8.0.100", repository.GlobalJsonSdk);
        Assert.Equal(["deploy/pipelines/release.yml"], repository.PipelineFiles);
    }

    [Fact]
    public void A_pipeline_is_told_in_words()
    {
        var own = AzurePipelineReader.Read(AzurePipelines.Write(Full));
        Assert.Null(own.Error);
        Assert.Empty(own.Warnings);
        Assert.Contains("Runs on a push to main or release/*; changes only in docs or **/*.md don't count.", own.Facts);
        Assert.Contains("Library variable groups: Build, Shop-Staging.", own.Facts);
        Assert.Contains("Environments: Staging, Production, Cloud, Other.", own.Facts);

        var old = AzurePipelineReader.Read("""
            pool:
              vmImage: windows-2019
            variables:
              dbPassword: hunter2222
              apiToken: $(fromLibrary)
            schedules:
            - cron: "0 3 * * *"
            steps:
            - ${{ if eq(variables['x'], 'y') }}:
              - task: PublishBuildArtifacts@1
            """);
        Assert.Null(old.Error);
        Assert.StartsWith("Runs on every push", old.Facts[0], StringComparison.Ordinal);
        Assert.Equal(3, old.Warnings.Count);
        Assert.DoesNotContain(old.Warnings, w => w.Contains("hunter2222", StringComparison.Ordinal) || w.Contains("apiToken", StringComparison.Ordinal));
        Assert.NotNull(AzurePipelineReader.Read("- just\n- a list").Error);
    }

    [Fact]
    public async Task The_pipelines_tool_writes_saves_and_undoes()
    {
        Bookstore();
        var vm = new AzurePipelinesViewModel(TestHost.Memory()) { Folder = _root };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.True(vm.IsFromOptions);
        Assert.False(vm.IsDirty);
        Assert.Contains("useGlobalJson: true", vm.Text, StringComparison.Ordinal);
        vm.Branches = "develop";
        vm.AddEnvironmentCommand.Execute(null);
        Assert.Contains("- develop", vm.Text, StringComparison.Ordinal);
        Assert.Contains("write the name of the IIS website", vm.WarningsText, StringComparison.Ordinal);
        vm.Environments[0].TargetName = "Shop";
        Assert.False(vm.HasWarnings);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(vm.Text, Read("azure-pipelines.yml"));
        Assert.False(vm.IsDirty);

        // A saved file is read, and by hand it is no longer written from the options.
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.False(vm.IsFromOptions);
        vm.Text += "# mine\n";
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.DoesNotContain("# mine", Read("azure-pipelines.yml"), StringComparison.Ordinal);
        Assert.DoesNotContain("# mine", vm.Text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ nuget.config

    private const string Config = """
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <!-- ours -->
          <packageSources>
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
            <add key="Book Feed" value="https://pkgs.dev.azure.com/bookstore/_packaging/books/nuget/v3/index.json" />
          </packageSources>
          <packageSourceCredentials>
            <Book_x0020_Feed>
              <add key="Username" value="any" />
              <add key="ClearTextPassword" value="hunter2222" />
            </Book_x0020_Feed>
          </packageSourceCredentials>
        </configuration>
        """;

    private static readonly string[] s_packages = ["Bookstore.Common", "Serilog"];

    [Fact]
    public void Two_sources_without_a_mapping_and_a_readable_password_are_problems()
    {
        var file = NuGetConfigFile.Parse(Config);
        Assert.Equal(["nuget.org", "Book Feed"], file.Sources.Select(s => s.Name));
        Assert.True(file.Sources[1].IsAzureArtifacts);
        var findings = NuGetConfigFile.Check(file.Sources, file.ClearsSources, s_packages);
        Assert.Equal(2, findings.Count(f => f.IsProblem));
        Assert.DoesNotContain(findings, f => f.Text.Contains("hunter2222", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_what_was_edited_changes_in_the_file()
    {
        var file = NuGetConfigFile.Parse(Config);
        Assert.Equal(Config, file.With(file.Sources, file.ClearsSources));

        var after = file.With([file.Sources[0] with { Patterns = ["*"], MinPublishAgeHours = 72 }, file.Sources[1] with { Name = "Books", Patterns = ["Bookstore.*"] }], clear: true);
        Assert.Contains("<!-- ours -->", after, StringComparison.Ordinal);
        Assert.Contains("  <packageSources>\n    <clear />\n    <add key=\"nuget.org\"", after.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("minPublishAgeHours=\"72\"", after, StringComparison.Ordinal);
        Assert.Contains("<Books>", after, StringComparison.Ordinal);
        var again = NuGetConfigFile.Parse(after);
        Assert.True(again.ClearsSources);
        Assert.Equal(SourceCredentials.ClearText, again.Sources[1].Credentials);
        Assert.Equal(["Bookstore.*"], again.Sources[1].Patterns);
        Assert.Equal(["Books"], NuGetConfigFile.OriginOf("bookstore.common", again.Sources).Sources);
        Assert.Equal(["nuget.org"], NuGetConfigFile.OriginOf("Serilog", again.Sources).Sources);

        // Taking the source out takes its login and its mapping too.
        var without = again.With([again.Sources[0]], clear: true);
        Assert.DoesNotContain("Books", without, StringComparison.Ordinal);
        Assert.DoesNotContain("packageSourceCredentials", without, StringComparison.Ordinal);
        XDocument.Parse(without);
    }

    [Fact]
    public void Disabling_a_source_round_trips()
    {
        var file = NuGetConfigFile.Parse(NuGetConfigFile.NewFile);
        var off = NuGetConfigFile.Parse(file.With([file.Sources[0] with { IsDisabled = true }], clear: true));
        Assert.True(off.Sources[0].IsDisabled);
        Assert.Contains(NuGetConfigFile.Check(off.Sources, true, s_packages), f => f.IsProblem && f.Text.Contains("restore fails", StringComparison.Ordinal));
        Assert.Equal(NuGetConfigFile.NewFile, off.With([off.Sources[0] with { IsDisabled = false }], clear: true));
    }

    [Fact]
    public void The_mapping_agrees_with_the_packages_tool()
    {
        // Two readers of the same rules: the one that edits, and the one that asks the feeds.
        const string text = """
            <configuration><packageSources><clear/><add key="a" value="https://a/index.json"/><add key="b" value="https://b/index.json"/></packageSources>
            <packageSourceMapping><packageSource key="a"><package pattern="*"/><package pattern="Book.Exact"/></packageSource><packageSource key="b"><package pattern="Book.*"/></packageSource></packageSourceMapping></configuration>
            """;
        Write("nuget.config", text);
        var feeds = new NuGetConfigReader(Path.Combine(_root, "none")).ForDirectory(_root);
        var sources = NuGetConfigFile.Parse(text).Sources;
        Assert.All(["Book.Exact", "Book.Other", "Else"], id => Assert.Equal(feeds.For(id).Select(f => f.Name), NuGetConfigFile.OriginOf(id, sources).Sources));
    }

    [Fact]
    public async Task The_nuget_config_tool_makes_a_file_safer()
    {
        Bookstore();
        Write("nuget.config", Config);
        var vm = new NuGetConfigViewModel(TestHost.Memory()) { Folder = _root };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        Assert.Equal(vm.Before, vm.After);
        vm.MakeSaferCommand.Execute(null);
        vm.Sources[1].Patterns = "Bookstore.*";
        Assert.All(vm.Origins, o => Assert.Equal("good", o.StateClass));
        Assert.Equal("Book Feed", vm.Origins.Single(o => o.Id == "Bookstore.Common").SourceText);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Contains("<package pattern=\"Bookstore.*\" />", Read("nuget.config"), StringComparison.Ordinal);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(Config, Read("nuget.config"));
        Assert.False(vm.IsDirty);
    }

    // ------------------------------------------------------------ .NET upgrade

    [Fact]
    public void An_upgrade_changes_every_place_the_version_is_in()
    {
        Bookstore();
        Write(".config/dotnet-tools.json", """{ "version": 1, "tools": { "dotnet-ef": { "version": "8.0.4", "commands": ["dotnet-ef"] } } }""");
        Write("azure-pipelines.yml", "steps:\n- task: UseDotNet@2\n  inputs:\n    version: '8.x'\n- task: Other@1\n  inputs:\n    version: 8.x\n- script: ls bin/Release/net8.0\n");
        Write(".github/workflows/ci.yml", "      - uses: actions/setup-dotnet@v5\n        with:\n          dotnet-version: 8.0.x\n");
        Write("Dockerfile", "FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build\nFROM mcr.microsoft.com/dotnet/aspnet:8.0-bookworm-slim\n");
        var repository = DotnetUpgrade.Scan(_root, TestContext.Current.CancellationToken);
        Assert.Equal(8, repository.Current);
        var plan = DotnetUpgrade.Plan(repository, new UpgradeOptions(11) { SdkVersion = "11.0.101" });
        string After(string name) => plan.Changes.Single(c => c.Path.EndsWith(name, StringComparison.Ordinal)).After;

        Assert.Equal(WebProject.Replace("net8.0", "net11.0", StringComparison.Ordinal).Replace("8.0.4", "11.0.0", StringComparison.Ordinal), After("Api.csproj"));
        Assert.Contains("<TargetFrameworks>net11.0;net8.0;netstandard2.0<", After("Api.Tests.csproj"), StringComparison.Ordinal);
        Assert.Contains("11.0.101", After("global.json"), StringComparison.Ordinal);
        Assert.Contains("\"dotnet-ef\": { \"version\": \"11.0.0\"", After("dotnet-tools.json"), StringComparison.Ordinal);
        Assert.Equal("steps:\n- task: UseDotNet@2\n  inputs:\n    version: '11.x'\n- task: Other@1\n  inputs:\n    version: 8.x\n- script: ls bin/Release/net8.0\n", After("azure-pipelines.yml"));
        Assert.Contains("dotnet-version: 11.0.x", After("ci.yml"), StringComparison.Ordinal);
        Assert.StartsWith("FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build\nFROM mcr.microsoft.com/dotnet/aspnet:8.0-bookworm-slim", After("Dockerfile"), StringComparison.Ordinal);

        Assert.Contains(plan.Tasks, t => t.Title.StartsWith("Older frameworks named", StringComparison.Ordinal) && t.Spots.Any(s => s.Line == 8));
        Assert.Contains(plan.Tasks, t => t.Title == "Docker images of a named distribution");
        Assert.Contains(plan.Tasks, t => t.Title == "EF Core assumes SQL Server 2022");
        Assert.Contains(plan.Tasks, t => t.Title == "null in appsettings stays null");
        Assert.Equal(2, Assert.Single(plan.Tasks, t => t.Title.StartsWith("BackgroundService runs", StringComparison.Ordinal)).Spots.Single().Line);
        Assert.DoesNotContain(plan.Tasks, t => t.Title.StartsWith("BinaryFormatter", StringComparison.Ordinal));
        Assert.Contains("- [ ] `src/Api/Api.csproj`: TargetFramework net8.0 → net11.0", DotnetUpgrade.ToMarkdown(repository, new UpgradeOptions(11), plan), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("net8.0", true, "net11.0")]
    [InlineData("net8.0-windows", true, "net11.0-windows")]
    [InlineData("net8.0;net10.0", true, "net11.0;net8.0;net10.0")]
    [InlineData("net8.0;net10.0;netstandard2.0", false, "net11.0;netstandard2.0")]
    [InlineData("net48", true, "net48")]
    [InlineData("net11.0", true, "net11.0")]
    [InlineData("netcoreapp3.1", true, "net11.0")]
    [InlineData("$(Common)", true, "$(Common)")]
    public void Frameworks_move_and_keep_what_isnt_theirs(string from, bool keep, string to) =>
        Assert.Equal(to, DotnetUpgrade.Framework(from, new UpgradeOptions(11) { KeepOlderFrameworks = keep }));

    [Fact]
    public void Every_note_has_something_to_look_for_and_a_page()
    {
        Assert.All(DotnetUpgradeNotes.All, n =>
        {
            Assert.True(n.Packages.Count > 0 || n.Code is not null || n.ContainersOnly, n.Title);
            Assert.StartsWith("https://learn.microsoft.com/", n.Url, StringComparison.Ordinal);
        });
        Assert.Equal(DotnetUpgradeNotes.All.Count, DotnetUpgradeNotes.All.Select(n => n.Title).Distinct().Count());
    }

    private sealed class Feeds : IPackageSource
    {
        private static readonly string[] s_versions = ["8.0.4", "11.0.0", "11.0.1", "12.0.0-preview.1", "11.0.2-rc.1"];

        public Task<PackageLookup> GetPackageAsync(string id, IReadOnlyList<FeedSource> feeds, CancellationToken ct = default) =>
            Task.FromResult(new PackageLookup(new global::DevToolsHub.Packages.Core.Services.PackageInfo(id, [.. s_versions
                .Select(v => new PackageVersionInfo(NuGetVersion.Parse(v), true, null, []))]), []));

        public void ClearCache()
        {
        }

        public Task<bool> SignInAsync(FeedSource feed, Action<string> message, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class NoDotnet : IDotnetCli
    {
        public Task<DotnetResult?> RunAsync(string folder, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default) => Task.FromResult<DotnetResult?>(null);
    }

    [Fact]
    public async Task The_upgrade_tool_uses_the_newest_versions_and_leaves_out_what_is_unticked()
    {
        Bookstore();
        using var vm = new DotnetUpgradeViewModel(TestHost.Memory(), new NoDotnet(), new Feeds(), TimeProvider.System) { Folder = _root };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal("net11.0", vm.Target);
        await vm.FindVersionsCommand.ExecuteAsync(null);
        Assert.Contains("Version=\"11.0.1\"", vm.Changes.Single(c => c.Name.EndsWith("Api.csproj", StringComparison.Ordinal)).Change.After, StringComparison.Ordinal);
        Assert.False(vm.Steps.Single(s => s.Area == UpgradeArea.Containers).IsNeeded);
        vm.Steps.Single(s => s.Area == UpgradeArea.Sdk).IsChecked = false;
        Assert.DoesNotContain(vm.Changes, c => c.Name == "global.json");
        vm.Target = "net8.0";
        Assert.Empty(vm.Changes);
        Assert.Empty(vm.Tasks);
    }
}
