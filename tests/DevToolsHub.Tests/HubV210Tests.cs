using DevToolsHub.Abstractions;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.Tests.Packages;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

/// <summary>Settings that work here only because the user secrets have them, and never got to an appsettings file.</summary>
public sealed class HubV210Tests : IDisposable
{
    private const string Value = "correct-horse-99";
    private const string Start = "var builder = WebApplication.CreateBuilder(args);\nvar config = builder.Configuration;\n";

    private readonly TempDir _temp = new();
    private readonly FakeGit _git = new();

    public HubV210Tests() => _temp.Create("shop/.git");

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Secrets => Path.Combine(_temp.Root, "secrets");

    private string At(string path) => Path.Combine(_temp.Root, path.Replace('/', Path.DirectorySeparatorChar));

    private string WriteApi(string program, string settings, string secrets, string project = "<UserSecretsId>books-1</UserSecretsId>")
    {
        _temp.Write("shop/Api/Program.cs", Start + program);
        _temp.Write("shop/Api/appsettings.json", settings);
        _temp.Write("secrets/books-1/secrets.json", secrets);
        return _temp.Write("shop/Api/Api.csproj", $"""<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework>{project}</PropertyGroup></Project>""");
    }

    private List<string>? Forgotten(string project) =>
        ProjectUserSecrets.Check(project, Secrets, Token)?.Forgotten.Select(f => f.Key + (f.IsSure ? string.Empty : " ?")).ToList();

    private async Task<PrCheckResult> CheckAsync()
    {
        var request = new PrCheckRequest(At("shop"), null, "Debug", new HashSet<PrCheckKind> { PrCheckKind.UserSecrets }) { SecretsRoot = Secrets };
        return Assert.Single((await new PrChecker(_git, new PrCheckerTests.FakeCli()).RunAsync(request, cancellationToken: Token)).Results);
    }

    // ------------------------------------------------------------ what counts as forgotten

    [Fact]
    public void Only_what_the_code_reads_and_no_file_has_is_forgotten()
    {
        var project = WriteApi("""
            var a = config["Books:ApiKey"];
            var b = config["Books:Empty"];
            var c = config["Books:PerEnvironment"];
            var d = config["Books:Tax"] ?? "0";
            """, """{ "Books": { "Empty": "" } }""", $$"""
            { "Books:ApiKey": "{{Value}}", "Books": { "Empty": "x", "PerEnvironment": "x", "Tax": "1", "Nobody": "x" }, "Kestrel:Certificates:Development:Password": "x" }
            """);
        _temp.Write("shop/Api/appsettings.Production.json", """{ "Books": { "PerEnvironment": "" } }""");
        Assert.Equal(["Books:ApiKey", "Books:Tax ?"], Forgotten(project));
    }

    [Theory]
    [InlineData("""{ "Mail": {} }""", "Mail:Host", true)]
    [InlineData("""{ "Mail": { "host": "" } }""", "Mail:Host", false)]
    [InlineData("""{ "Mail": { "Host": { "Name": "" } } }""", "Mail:Host", false)]
    [InlineData("""{ "Tags": [ "a" ] }""", "Tags:1", false)]
    [InlineData("""{ "Tags": [] }""", "Tags:0", false)]
    [InlineData("""{ "Shops": [ { "Name": "a" } ] }""", "Shops:1:Name", false)]
    [InlineData("""{ }""", "Tags:0", true)]
    public void A_list_or_section_of_the_file_is_not_new_to_it(string file, string key, bool isNew) =>
        Assert.Equal(isNew, SettingsMatrix.NotInFiles([key], SettingsFlattener.Flatten(file).Entries.Select(e => e.Key)).Count == 1);

    [Fact]
    public void Other_sources_of_settings_are_not_blamed()
    {
        const string Secret = """{ "Books:ApiKey": "x" }""";
        _temp.Write("shop/Api/stores.json", """{ "Books": { "ApiKey": "" } }""");
        Assert.Equal([], Forgotten(WriteApi("config.AddJsonFile(\"stores.json\"); var a = config[\"Books:ApiKey\"];", "{ }", Secret)));
        Assert.Equal(["Books:ApiKey ?"], Forgotten(WriteApi("config.AddAzureKeyVault(uri, credential); var a = config[\"Books:ApiKey\"];", "{ }", Secret)));
    }

    [Fact]
    public void The_id_may_come_from_the_props_and_nothing_to_compare_is_told_apart()
    {
        _temp.Write("shop/Directory.Build.props", "<Project><PropertyGroup><UserSecretsId>books-1</UserSecretsId></PropertyGroup></Project>");
        var project = WriteApi("var a = config[\"Books:ApiKey\"];", "{ }", """{ "Books:ApiKey": "x" }""", project: "");
        Assert.Equal(["Books:ApiKey"], Forgotten(project));
        Assert.Null(ProjectUserSecrets.Check(project, null, Token));

        _temp.Write("secrets/books-1/secrets.json", "{ ");
        Assert.NotNull(ProjectUserSecrets.Check(project, Secrets, Token)!.Error);
        File.Delete(At("shop/Api/appsettings.json"));
        Assert.Null(ProjectUserSecrets.Check(project, Secrets, Token));
    }

    // ------------------------------------------------------------ Ready for a PR

    [Fact]
    public async Task The_pull_request_check_names_the_setting_and_never_its_value()
    {
        Assert.Equal(PrCheckState.Passed, (await CheckAsync()).State);

        WriteApi("var a = config[\"Books:ApiKey\"] ?? throw new InvalidOperationException();\nvar b = config[\"Books:Tax\"] ?? \"0\";", "{ }",
            $$"""{ "Books": { "ApiKey": "{{Value}}", "Tax": "{{Value}}" } }""");
        var result = await CheckAsync();
        Assert.Equal((PrCheckState.Failed, "2 settings the code reads are only in your user secrets."), (result.State, result.Summary));
        Assert.Equal([("Books:ApiKey", false, 3), ("Books:Tax", true, 4)], result.Findings.Select(f => (f.Title, f.IsWarning, f.Line!.Value)));
        Assert.All(result.Findings, f => Assert.Equal(At("shop/Api/appsettings.json"), f.SettingsFile));
        Assert.DoesNotContain(Value, string.Join(' ', result.Findings) + result.Output, StringComparison.Ordinal);

        // An empty value is enough; the one with a default only warns.
        _temp.Write("shop/Api/appsettings.json", """{ "Books": { "ApiKey": "" } }""");
        Assert.Equal(PrCheckState.Warnings, (await CheckAsync()).State);
        _temp.Write("shop/Api/appsettings.json", """{ "Books": { "ApiKey": "", "Tax": "" } }""");
        Assert.Equal(PrCheckState.Passed, (await CheckAsync()).State);

        _temp.Write("shop/Api/appsettings.json", "{ ");
        Assert.Equal(PrCheckState.NotRun, (await CheckAsync()).State);
    }

    [Fact]
    public Task A_finding_opens_the_settings_matrix_at_the_setting() => SingleThread.RunAsync(async () =>
    {
        WriteApi("var a = config[\"Books:ApiKey\"];", "{ }", """{ "Books:ApiKey": "x" }""");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new PrCheckViewModel(host, new PrChecker(_git, new PrCheckerTests.FakeCli()), () => [], Secrets);
        await vm.StartAsync();
        await vm.Loading;
        foreach (var check in vm.Checks)
        {
            check.IsSelected = check.Kind == PrCheckKind.UserSecrets;
        }

        await vm.RunCommand.ExecuteAsync(null);
        Assert.StartsWith("To fix before the pull request: settings left in user secrets.", vm.Verdict, StringComparison.Ordinal);
        var finding = Assert.Single(vm.Selected.Findings);
        Assert.True(finding.CanAddSetting);

        using var matrix = new SettingsMatrixViewModel(host, () => [], Secrets);
        await matrix.StartAsync();
        await matrix.ShowAsync(new ToolTarget("settings-matrix", At("shop"), finding.Finding.SettingsFile, finding.Title));
        await matrix.CodeReading;
        Assert.Equal("Books:ApiKey", Assert.Single(matrix.Rows).Key);
        Assert.True(matrix.HasForgotten);
    });

    // ------------------------------------------------------------ Settings matrix

    [Fact]
    public async Task The_matrix_shows_the_user_secrets_and_adds_the_forgotten_ones_empty()
    {
        WriteApi("var a = config[\"Books:ApiKey\"];", "{\n  \"Books\": {\n    \"Db\": \"a\"\n  }\n}\n", $$"""{ "Books:ApiKey": "{{Value}}", "Books:Db": "mine-{{Value}}", "Left:Over": "z-{{Value}}" }""");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new SettingsMatrixViewModel(host, () => [], Secrets);
        await vm.StartAsync();
        await vm.CodeReading;

        // No environment files: the column is there all the same.
        Assert.Equal(["User secrets", "Base"], vm.Columns);
        string[] Cells(string key) => [.. vm.Rows.Single(r => r.Key == key).Cells.Select(c => c.Text)];
        Assert.Equal(["only here · ••••", "not in the files"], Cells("Books:ApiKey"));
        Assert.Equal(["••••", "a"], Cells("Books:Db"));
        Assert.Equal(["••••", "–"], Cells("Left:Over"));
        Assert.False(vm.Rows.Single(r => r.Key == "Left:Over").HasProblem);
        Assert.Contains("Books:ApiKey", vm.ForgottenText, StringComparison.Ordinal);
        await vm.CopyCsvCommand.ExecuteAsync(null);
        Assert.DoesNotContain(Value, await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);
        vm.ShowSecrets = true;
        Assert.Equal(["only here · " + Value, "not in the files"], Cells("Books:ApiKey"));

        vm.AddForgottenCommand.Execute(null);
        Assert.True(vm.IsAdding);
        await vm.WriteMissingCommand.ExecuteAsync(null);
        Assert.Equal("{\n  \"Books\": {\n    \"Db\": \"a\",\n    \"ApiKey\": \"\"\n  }\n}\n", await File.ReadAllTextAsync(At("shop/Api/appsettings.json"), Token));
        Assert.False(vm.HasForgotten);
        Assert.False(vm.Rows.Single(r => r.Key == "Books:ApiKey").HasProblem);
        Assert.Equal([Value, "empty"], Cells("Books:ApiKey"));

        await vm.UndoCommand.ExecuteAsync(null);
        Assert.True(vm.HasForgotten);
    }

    [Fact]
    public void An_empty_value_is_a_gap_only_next_to_a_library_that_lacks_it()
    {
        SettingsMatrixResult Build(params SettingsLibrary[] libraries) => SettingsMatrix.Build([new("Books:ApiKey", "")], [new("Production", [])], libraries,
            [new("Books:ApiKey", SettingNeed.Required)], userSecrets: [new("Books:ApiKey", "x")], isRead: _ => true);
        Assert.Equal([SettingCellState.Set, SettingCellState.Empty, SettingCellState.UserSecret], Build().Rows[0].Cells.Select(c => c.State));
        Assert.False(Build().Rows[0].HasProblem || Build().Rows[0].Differs);

        var lacking = Build(new SettingsLibrary("Production", [new("Typo", "1")]));
        Assert.Equal(["Base", "Production", "Production Library", "User secrets"], lacking.Columns);
        Assert.Equal(SettingCellState.NeedsValue, lacking.Rows[0].Cells[1].State);
        Assert.All(lacking.Rows, r => Assert.Equal(4, r.Cells.Count));
    }

    [Fact]
    public async Task The_solution_page_says_it_too()
    {
        WriteApi("var a = config[\"Books:Tax\"] ?? \"0\";", "{ }", $$"""{ "Books:Tax": "{{Value}}" }""");
        var solution = _temp.Write("shop/Shop.slnx", """<Solution><Project Path="Api/Api.csproj" /></Solution>""");
        SolutionCheckResult? result = null;
        await new SolutionReader(_git, secretsRoot: Secrets).ReadAsync(SolutionProjects.Read(solution), new HashSet<SolutionCheck> { SolutionCheck.Settings }, r => result = r, Token);
        var finding = Assert.Single(result!.Findings);
        Assert.Equal(("Books:Tax", "Api · only in your user secrets"), (finding.Title, finding.Detail));
        Assert.DoesNotContain(Value, finding.Why, StringComparison.Ordinal);
    }
}
