using DevToolsHub.HttpFile.Core.Services.OpenApi;
using DevToolsHub.HttpFile.UI.ViewModels;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;
using DevToolsHub.ViewModels;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NSubstitute;

namespace DevToolsHub.Tests;

/// <summary>1.43.0: findings marked as fine, what a branch changes, and a whole published folder.</summary>
public sealed class HubV143Tests : IDisposable
{
    private const string Web = """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""";
    private const string Start = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthorization();\nvar app = builder.Build();\n";

    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(30);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("devtoolshub-v143");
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

    private string At(string name) => Path.Combine(_root.FullName, name);

    private string Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
        return At(name);
    }

    private async Task Git(string repository, params string[] arguments)
    {
        var result = await _git.RunAsync(At(repository), ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", "-c", "protocol.file.allow=always", .. arguments], s_wait, TestContext.Current.CancellationToken);
        Assert.True(result!.Success, result.Error);
    }

    private async Task CommitAsync(string repository)
    {
        await Git(repository, "add", "-A");
        await Git(repository, "commit", "-q", "-m", "Work");
    }

    // ---------------------------------------------------------------- marked as fine

    [Fact]
    public async Task A_secret_marked_as_fine_leaves_the_list_until_its_value_changes()
    {
        Directory.CreateDirectory(At("Shop/.git"));
        var file = Write("Shop/appsettings.json", """{ "Smtp": { "Password": "mail-secret-99" }, "Api": { "ApiKey": "key-of-the-shop" } }""");
        var settings = At("settings.json");
        var host = TestHost.Create(settings);
        host.Workspace.SetFolder(_root.FullName);
        var vm = new SecretScanViewModel(host, new TrackedFiles(_git));
        await vm.StartAsync();
        Assert.Equal(2, vm.Findings.Count);

        var password = vm.Findings.Single(f => f.Name == "Password");
        Assert.True(password.CanMark);
        vm.MarkFineCommand.Execute(new List<object> { password });
        Assert.Equal("ApiKey", Assert.Single(vm.Findings).Name);
        Assert.Same(vm.Findings[0], vm.Selected);
        Assert.Contains("1 possible secret in", vm.Summary, StringComparison.Ordinal);
        Assert.Contains("1 marked as fine", vm.Summary, StringComparison.Ordinal);
        Assert.False(vm.IsAllFine);
        vm.MarkFineCommand.Execute(new List<object> { vm.Findings[0] });
        Assert.True(vm.IsAllFine);
        Assert.Null(vm.Selected);

        // Nothing of the values is kept.
        var kept = await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("mail", kept, StringComparison.Ordinal);
        Assert.DoesNotContain("mai", kept, StringComparison.Ordinal);

        // Another line and another day: still fine. Another value: shows again.
        await File.WriteAllTextAsync(file, "{\n\n \"Smtp\": { \"Password\": \"mail-secret-99\" },\n \"Api\": { \"ApiKey\": \"another-key-now\" } }", TestContext.Current.CancellationToken);
        var next = new SecretScanViewModel(TestHost.Create(settings), new TrackedFiles(_git)) { Folder = _root.FullName };
        await next.StartAsync();
        Assert.Equal("ApiKey", Assert.Single(next.Findings).Name);

        next.ShowFine = true;
        var fine = Assert.Single(next.Findings);
        Assert.Equal("Password", fine.Name);
        Assert.StartsWith("You marked it as fine on ", fine.FineText, StringComparison.Ordinal);
        next.LookAgainCommand.Execute(new List<object> { fine });
        Assert.False(next.ShowFine);
        Assert.Equal(2, next.Findings.Count);
    }

    [Fact]
    public async Task Ready_for_a_pr_leaves_out_what_is_fine_and_says_so()
    {
        Directory.CreateDirectory(At("Shop/.git"));
        Write("Shop/appsettings.json", """{ "Smtp": { "Password": "mail-secret-99" } }""");
        var git = Substitute.For<IGitRunner>();
        var request = new PrCheckRequest(At("Shop"), null, "Release", new HashSet<PrCheckKind> { PrCheckKind.Secrets });
        var checker = new PrChecker(git, Substitute.For<DevToolsHub.DotnetEnv.Core.Services.IDotnetCli>());
        var report = await checker.RunAsync(request, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(PrCheckState.Failed, report.Results.Single(r => r.Kind == PrCheckKind.Secrets).State);

        report = await checker.RunAsync(request with { IsFine = f => f.Name == "Password" }, cancellationToken: TestContext.Current.CancellationToken);
        var secrets = report.Results.Single(r => r.Kind == PrCheckKind.Secrets);
        Assert.Equal(PrCheckState.Passed, secrets.State);
        Assert.EndsWith("1 marked as fine in Forgotten secrets.", secrets.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_endpoint_and_a_service_can_be_fine_and_the_protected_ones_have_nothing_to_mark()
    {
        Write("Shop/Shop.csproj", Web);
        Write("Shop/Program.cs", Start + "app.MapGet(\"/open\", (IClock c) => 1);\napp.MapGet(\"/ping\", () => 1);\napp.MapGet(\"/mine\", () => 1).RequireAuthorization();");
        Write("Shop/Clock.cs", "public interface IClock { }");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_root.FullName);
        using var map = new EndpointMapViewModel(host, _git, () => []);
        await map.StartAsync();
        Assert.False(map.Endpoints.Single(e => e.Route == "/mine").CanMark);
        map.MarkFineCommand.Execute(map.Endpoints.Where(e => e.Route is "/ping" or "/mine").Cast<object>().ToList());
        Assert.Equal(["/open", "/mine"], map.Endpoints.Select(e => e.Route));
        Assert.Contains("1 with no authorization defined", map.Summary, StringComparison.Ordinal);
        Assert.Contains("· 1 marked as fine", map.Summary, StringComparison.Ordinal);

        using var services = new InjectionCheckViewModel(host, () => []);
        await services.StartAsync();
        var clock = services.Services.Single(s => s.Name == "IClock");
        services.MarkFineCommand.Execute(new List<object> { clock });
        Assert.DoesNotContain(services.Services, s => s.Name == "IClock");
        Assert.Contains("0 services not registered", services.Summary, StringComparison.Ordinal);

        // Now it asks for less than what was looked at.
        Write("Shop/Program.cs", Start + "app.MapGet(\"/ping\", () => 1).RequireAuthorization(\"nowhere\");");
        await map.ScanCommand.ExecuteAsync(null);
        Assert.Equal("/ping", Assert.Single(map.Endpoints).Route);
        Assert.False(map.HasFine);
    }

    // ---------------------------------------------------------------- since main

    [Fact]
    public async Task The_endpoint_map_shows_what_a_branch_changes()
    {
        Write("Shop/src/Shop/Shop.csproj", Web);
        Write("Shop/src/Shop/Program.cs", Start + """
            app.MapGet("/same", () => 1).RequireAuthorization();
            app.MapGet("/opened", () => 1).RequireAuthorization();
            app.MapGet("/gone", () => 1).RequireAuthorization();
            app.MapGet("/role", () => 1).RequireAuthorization(p => p.RequireRole("admin"));
            """);
        Write("Same/Same.csproj", Web);
        Write("Same/Program.cs", Start + "app.MapGet(\"/quiet\", () => 1);");
        Write("Loose/Loose.csproj", Web);
        Write("Loose/Program.cs", Start + "app.MapGet(\"/loose\", () => 1);");
        foreach (var repository in new[] { "Shop", "Same" })
        {
            await Git(repository, "init", "-q", "-b", "main");
            await CommitAsync(repository);
        }

        await Git("Shop", "switch", "-q", "-c", "work");
        Write("Shop/src/Shop/Program.cs", "// moved down\n" + Start + """
            app.MapGet("/same", () => 1).RequireAuthorization();
            app.MapGet("/opened", () => 1);
            app.MapGet("/role", () => 1).RequireAuthorization(p => p.RequireRole("staff"));
            """);
        await CommitAsync("Shop");
        Write("Shop/src/Shop/More.cs", "[ApiController, Route(\"more\"), Authorize] public class MoreController : ControllerBase { [HttpGet] public int Get() => 1; }");
        Write("Shop/src/Shop/Program.cs", (await File.ReadAllTextAsync(At("Shop/src/Shop/Program.cs"), TestContext.Current.CancellationToken)) + "\napp.MapControllers();");
        var before = Temporary();

        await SingleThread.RunAsync(async () =>
        {
            var host = TestHost.Memory();
            host.Workspace.SetFolder(_root.FullName);
            using var vm = new EndpointMapViewModel(host, _git, () => []);
            await vm.StartAsync();
            Assert.Contains(vm.Endpoints, e => e.Route == "/quiet");
            vm.SinceMain = true;
            await vm.ScanCommand.ExecutionTask!;

            Assert.Equal(["/opened Was protected", "/more New", "/gone Removed", "/role Asks for something else"], vm.Endpoints.Select(e => $"{e.Route} {e.ChangeText}"));
            Assert.Equal("Since main: 1 less protected · 1 new · 1 removed · 1 that ask for something else.", vm.Summary);
            Assert.Contains(vm.Notices, n => n.Contains("1 app isn't in a git repository", StringComparison.Ordinal));
            var gone = vm.Endpoints[2];
            Assert.False(gone.IsThere || gone.CanMark);
            Assert.Equal("Shop/src/Shop/Program.cs:6", gone.Place);
            Assert.StartsWith("Protected:", vm.Endpoints[0].BeforeText, StringComparison.Ordinal);

            vm.SinceMain = false;
            Assert.Contains(vm.Endpoints, e => e.Route == "/quiet");
            Assert.DoesNotContain(vm.Endpoints, e => e.Route == "/gone");
            Assert.All(vm.Endpoints, e => Assert.Equal(string.Empty, e.ChangeText));
        });

        // The repository is as it was, and the old code is gone from the temporary folder.
        Assert.Equal(before, Temporary());
        var status = await _git.RunAsync(At("Shop"), ["status", "--porcelain"], s_wait, TestContext.Current.CancellationToken);
        Assert.Equal(" M src/Shop/Program.cs\n?? src/Shop/More.cs\n", status!.Output);

        static string[] Temporary() => Directory.GetDirectories(Path.GetTempPath(), "DevToolsHub-main-*");
    }

    [Fact]
    public async Task The_old_code_keeps_the_places_and_brings_the_submodules()
    {
        Write("lib/Rules.cs", "class Rules { }");
        await Git("lib", "init", "-q", "-b", "main");
        await CommitAsync("lib");
        Write("app/src/A b/Ação.cs", "class Before { }");
        Write("app/src/old.CS", "class Old { }");
        Write("app/logo.png", "x");
        await Git("app", "init", "-q", "-b", "main");
        await Git("app", "submodule", "add", "-q", At("lib"), "lib");
        await CommitAsync("app");
        Write("app/src/A b/Ação.cs", "class After { }");
        var token = TestContext.Current.CancellationToken;

        // A folder inside the repository stands for the same folder.
        string there;
        using (var main = await CodeAtMain.ReadAsync(_git, At("app/src"), token))
        {
            there = main.Folder;
            Assert.Equal(["main"], main.Bases);
            Assert.Empty(main.Notices);
            Assert.Equal("class Before { }", await File.ReadAllTextAsync(Path.Combine(there, "A b", "Ação.cs"), token));
            Assert.True(File.Exists(Path.Combine(there, "old.CS")));
            Assert.True(File.Exists(Path.Combine(there, "..", "lib", "Rules.cs")));
            Assert.False(File.Exists(Path.Combine(there, "..", "logo.png")));
        }

        Assert.False(Directory.Exists(there));

        // Left out of what git exports: said, not taken for removed code.
        Write("app/.gitattributes", "*.CS export-ignore\nsrc/old.CS export-ignore\n");
        await CommitAsync("app");
        Write("app/src/new.cs", "class New { }");
        using var partial = await CodeAtMain.ReadAsync(_git, At("app"), token);
        Assert.Empty(partial.Changed);
        Assert.Contains(".gitattributes leaves", Assert.Single(partial.Notices), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("main:openapi.json", "main", "openapi.json")]
    [InlineData("origin/main:docs/v 1.yaml", "origin/main", "docs/v 1.yaml")]
    [InlineData("v1.2.0:openapi.json", "v1.2.0", "openapi.json")]
    [InlineData(@"C:\docs\openapi.json", null, null)]
    [InlineData("C:openapi.json", null, null)]
    [InlineData("https://localhost:5001/openapi/v1.json", null, null)]
    [InlineData("--output=x:openapi.json", null, null)]
    [InlineData("docs/openapi.json", null, null)]
    public void A_file_in_git_is_told_from_a_path_and_an_address(string text, string? version, string? path)
    {
        var file = FileInGit.TryParse(text);
        Assert.Equal(version, file?.Version);
        Assert.Equal(path, file?.Path);
    }

    [Fact]
    public async Task Compare_apis_takes_the_version_of_main()
    {
        static string Api(string paths) => $$"""{ "openapi": "3.0.1", "info": { "title": "Bookstore", "version": "1" }, "paths": { {{paths}} } }""";
        const string Books = """ "/books": { "get": { "responses": { "200": { "description": "ok" } } } } """;
        const string Authors = """ "/authors": { "get": { "responses": { "200": { "description": "ok" } } } } """;
        var file = Write("Shop/docs/openapi.json", Api(Books + "," + Authors));
        await Git("Shop", "init", "-q", "-b", "main");
        await CommitAsync("Shop");
        await Git("Shop", "switch", "-q", "-c", "work");
        await File.WriteAllTextAsync(file, Api(Books), TestContext.Current.CancellationToken);

        using var vm = new OpenApiCompareViewModel(TestHost.Memory(), _git);
        await vm.UseMainCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        vm.NewSource = file;
        await vm.UseMainCommand.ExecuteAsync(null);
        Assert.Equal("main:docs/openapi.json", vm.OldSource);
        Assert.Equal("Operation removed", Assert.Single(vm.Changes).What);
        Assert.Equal(OpenApiImpact.Breaks, vm.Changes[0].Impact);
        Assert.Equal("Bookstore 1 (main)  →  Bookstore 1", vm.Title);

        vm.OldSource = "nowhere:docs/openapi.json";
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Contains("no branch, tag or commit called nowhere", vm.Summary, StringComparison.Ordinal);
        vm.OldSource = "main:docs/other.json";
        await vm.CompareCommand.ExecuteAsync(null);
        Assert.Contains("docs/other.json isn't in git in main", vm.Summary, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- a published folder

    private string Build(string name, string version, Platform platform = Platform.AnyCpu, bool debug = false, string company = "Bookstore", params string[] uses)
    {
        var references = uses.Select(u => (MetadataReference)MetadataReference.CreateFromFile(At(u))).Append(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var calls = string.Concat(uses.Select((u, i) => $"public {Path.GetFileNameWithoutExtension(u)} F{i};"));
        var made = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText($"[assembly: System.Reflection.AssemblyVersion(\"{version}\")] [assembly: System.Reflection.AssemblyCompany(\"{company}\")] public class {name} {{ {calls} }}")], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: debug ? OptimizationLevel.Debug : OptimizationLevel.Release, platform: platform));
        using var stream = new MemoryStream();
        var result = made.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        Directory.CreateDirectory(At("site"));
        File.WriteAllBytes(At("site/" + name + ".dll"), stream.ToArray());
        return "site/" + name + ".dll";
    }

    [Fact]
    public async Task A_published_folder_shows_what_does_not_fit()
    {
        Build("Prices", "2.0.0.0");
        Build("Shop", "1.0.0.0", debug: true, uses: "site/Prices.dll");
        Build("Prices", "1.5.0.0", company: "Microsoft Corporation");
        Build("Mail", "1.0.0.0", Platform.X64);
        Build("Stock", "1.0.0.0", Platform.X64);
        Build("Legacy", "1.0.0.0", Platform.X86);
        Build("Quiet", "1.0.0.0", company: "Microsoft Corporation");
        Write("site/native.dll", "MZ");
        Write("site/web.config", "<configuration />");
        Directory.CreateDirectory(At("site/sub"));
        File.Copy(At("site/Prices.dll"), At("site/sub/Prices.dll"));

        var folder = AssemblyFolder.Read(At("site"), TestContext.Current.CancellationToken);
        Assert.Equal(1, folder.Native);
        Assert.Equal(["Legacy.dll", "Prices.dll", "Shop.dll"], folder.Files.Where(f => f.HasProblems).Select(f => f.RelativePath));
        Assert.StartsWith("It is x86, next to others that are x64", folder.Files[0].Problems[0], StringComparison.Ordinal);
        Assert.StartsWith("It is version 1.5.0.0, and Shop asks for 2.0.0.0:", folder.Files[1].Problems[0], StringComparison.Ordinal);
        Assert.StartsWith("It is a Debug build", folder.Files[2].Problems[0], StringComparison.Ordinal);

        var store = new HubSettingsStore(At("settings.json"));
        var shell = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        shell.Host = TestHost.Create(store, shell);
        shell.OpenFiles([At("site")]);
        Assert.Equal("assembly-info", shell.SelectedTool?.Id);
        shell.CloseTools();

        using var vm = new AssemblyInfoViewModel(TestHost.Memory());
        await vm.LoadFolderAsync(At("site"));
        Assert.True(vm.IsFolder);
        Assert.Equal("7 assemblies · 3 to look at · 1 native file left out", vm.FolderText);
        Assert.DoesNotContain(vm.Files, f => f.Report.Name == "Quiet");
        Assert.Contains(vm.Files, f => f.RelativePath == "Prices.dll");
        Assert.Equal("Legacy", vm.Report?.Name);
        vm.HideMicrosoft = false;
        vm.FileFilter = "debug";
        Assert.Equal("Shop.dll", Assert.Single(vm.Files).RelativePath);
        Assert.Null(vm.Report);
        vm.Load(At("site/Shop.dll"));
        Assert.True(vm.ShowsFile);
        Assert.Equal("Shop", vm.Report?.Name);

        Directory.CreateDirectory(At("empty"));
        await vm.LoadFolderAsync(At("empty"));
        Assert.False(vm.IsFolder);
        Assert.Contains("no .NET assembly", vm.Error, StringComparison.Ordinal);
    }
}
