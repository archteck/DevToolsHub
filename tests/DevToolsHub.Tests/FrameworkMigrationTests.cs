using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Tests;

public sealed class FrameworkMigrationTests : IDisposable
{
    private const string WebGuids = "{349C5851-65DF-11DA-9384-00065B846F21};{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}";

    private readonly string _root = Directory.CreateTempSubdirectory("hub-fx-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string relative, string text = "")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Old(string framework, string output, string items, string? guids = null) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
          <PropertyGroup>
            <OutputType>{output}</OutputType>
            <TargetFrameworkVersion>{framework}</TargetFrameworkVersion>
            <ProjectTypeGuids>{guids}</ProjectTypeGuids>
          </PropertyGroup>
          <ItemGroup>{items}</ItemGroup>
        </Project>
        """;

    private void Solution(string path, params string[] projects) =>
        Write(path, "Microsoft Visual Studio Solution File, Format Version 12.00\r\n" + string.Concat(projects.Select(p =>
            $"Project(\"{{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}}\") = \"{Path.GetFileNameWithoutExtension(p)}\", \"{p}\", \"{{{Guid.NewGuid()}}}\"\r\nEndProject\r\n")));

    /// <summary>A site, a service and a console app that share libraries.</summary>
    private void Bookstore()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Solution("Bookstore.sln", @"Web\Web.csproj", @"Jobs\Jobs.csproj", @"Data\Data.csproj", @"Core\Core.csproj", @"Core.Tests\Core.Tests.csproj", @"New\New.csproj", @"Db\Db.sqlproj");
        Write("Core/Core.csproj", Old("v4.7.2", "Library", """<Compile Include="Price.cs" /><Reference Include="System.Web" />"""));
        Write("Core/Price.cs", "// var bad = AppDomain.CreateDomain(\"x\");\nclass Price { }\n");
        Write("Core/Forgotten.cs", "class Forgotten { object x = new BinaryFormatter(); }\n");
        Write("Core.Tests/Core.Tests.csproj", Old("v4.7.2", "Library", """<Compile Include="PriceTests.cs" /><ProjectReference Include="..\Core\Core.csproj" />"""));
        Write("Core.Tests/packages.config", """<packages><package id="NUnit" version="3.0.0" targetFramework="net472" /></packages>""");
        Write("Data/Data.csproj", Old("v4.5.2", "Library", """
            <Compile Include="*.cs" /><ProjectReference Include="..\Core\Core.csproj" />
            <Reference Include="Reports.Old"><HintPath>..\lib\Reports.Old.dll</HintPath></Reference>
            <Reference Include="Books.Legacy, Version=1.0.0.0"><HintPath>..\packages\Books.Legacy.1.0.0\lib\net45\Books.Legacy.dll</HintPath></Reference>
            """));
        Write("Data/packages.config", """
            <packages><package id="EntityFramework" version="6.4.4" /><package id="Books.Legacy" version="1.0.0" /><package id="Books.Current" version="2.0.0" /><package id="Books.Unknown" version="3.0.0" /></packages>
            """);
        Write("packages/Books.Legacy.1.0.0/lib/net45/Books.Legacy.dll");
        Write("packages/Books.Current.2.0.0/lib/net45/Books.Current.dll");
        Write("packages/Books.Current.2.0.0/lib/netstandard2.0/Books.Current.dll");
        Write("Data/Store.cs", "using System.Data.SqlClient;\nclass Store { string c = ConfigurationManager.ConnectionStrings[\"x\"].Name; }\n");
        Write("Web/Web.csproj", Old("v4.8", "Library", """
            <Compile Include="Global.asax.cs" /><Compile Include="Controllers\HomeController.cs" />
            <ProjectReference Include="..\Data\Data.csproj" /><Reference Include="System.Web" /><Reference Include="System.EnterpriseServices" />
            """, WebGuids));
        Write("Web/packages.config", """<packages><package id="Microsoft.AspNet.Mvc" version="5.2.9" /></packages>""");
        Write("Web/Global.asax", "<%@ Application %>");
        Write("Web/Global.asax.cs", "class App : System.Web.HttpApplication { }");
        Write("Web/Controllers/HomeController.cs", "using System.Web.Mvc;\nclass HomeController : Controller\n{\n    object X() => HttpContext.Current.User;\n}\n");
        Write("Web/Old/Report.aspx", "<%@ Page %>");
        Write("Web/web.config", """
            <configuration>
              <!-- <machineKey /> -->
              <system.web><authentication mode="Forms" /></system.web>
              <system.serviceModel>
                <client><endpoint address="http://books.test" /></client>
              </system.serviceModel>
            </configuration>
            """);
        Write("Web/Web.Release.config", "<configuration />");
        Write("Web/Views/web.config", "<configuration />");
        Write("Jobs/Jobs.csproj", Old("v4.8", "Exe", """<Compile Include="Worker.cs" /><Reference Include="Core"><HintPath>..\Core\bin\Debug\Core.dll</HintPath></Reference>"""));
        Write("Jobs/Worker.cs", "class Worker : ServiceBase { }");
        Write("New/New.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""");
    }

    private MigrationSolution Scan() => Assert.Single(FrameworkMigration.Scan(_root, Path.Combine(_root, "none"), TestContext.Current.CancellationToken));

    [Fact]
    public void Projects_come_after_what_they_reference_and_the_easy_ones_first()
    {
        Bookstore();
        var solution = Scan();
        Assert.Equal(["Core", "Core.Tests", "Data", "Jobs", "Web"], solution.Projects.Select(p => p.Name));
        Assert.Equal([MigrationKind.Library, MigrationKind.Tests, MigrationKind.Library, MigrationKind.WindowsService, MigrationKind.Web], solution.Projects.Select(p => p.Kind));
        Assert.Equal([MigrationLevel.Convert, MigrationLevel.Convert, MigrationLevel.Change, MigrationLevel.Change, MigrationLevel.Rewrite], solution.Projects.Select(p => p.Level));
        Assert.Equal("New", Assert.Single(solution.Modern).Name);
        Assert.Equal("Db/Db.sqlproj", Assert.Single(solution.NotRead));
        Assert.Equal("it doesn't depend on any other .NET Framework project, only its project and configuration files change and Core.Tests, Data and Jobs wait for it", FrameworkMigration.WhyFirst(solution));
    }

    [Fact]
    public void Findings_point_at_the_code_and_leave_out_comments_and_unused_references()
    {
        Bookstore();
        var projects = Scan().Projects.ToDictionary(p => p.Name);
        string[] Titles(string name) => [.. projects[name].Findings.Select(f => f.Title)];
        MigrationFinding Finding(string name, string title) => projects[name].Findings.Single(f => f.Title == title);

        // Price.cs only has it in a comment, and Forgotten.cs isn't compiled.
        Assert.Equal(["Old project format"], Titles("Core"));

        Assert.Equal(["Web Forms pages", "ASP.NET MVC", "Global.asax", "HttpContext.Current", "Forms authentication and Membership", "Calls to WCF and SOAP services",
            "Settings in web.config", "Configuration transforms", "packages.config", "Old project format"], Titles("Web"));
        Assert.Equal(4, Assert.Single(Finding("Web", "HttpContext.Current").Spots).Line);
        Assert.Equal(5, Assert.Single(Finding("Web", "Calls to WCF and SOAP services").Spots).Line);
        Assert.Single(Finding("Web", "Settings in web.config").Spots);
        Assert.Equal(["1 .aspx file"], Finding("Web", "Web Forms pages").Because);

        Assert.Contains("An old .NET Framework", Titles("Data"));
        Assert.Equal(["EntityFramework 6.4.4"], Finding("Data", "Entity Framework 6").Because);
        Assert.Equal(["Books.Legacy 1.0.0"], Finding("Data", "Packages only for .NET Framework").Because);
        Assert.Equal(["Reports.Old (../lib/Reports.Old.dll)"], Finding("Data", "DLLs referenced by file").Because);
        Assert.Equal(["Windows service", "Old project format"], Titles("Jobs"));
    }

    [Fact]
    public void What_others_still_use_is_built_for_both()
    {
        Bookstore();
        var projects = Scan().Projects.ToDictionary(p => p.Name);
        Assert.Equal("net472;net11.0", FrameworkMigration.TargetFor(projects["Core"], 11));
        Assert.Equal("net472;net11.0", FrameworkMigration.TargetFor(projects["Core.Tests"], 11));
        Assert.Equal("net48;net11.0", FrameworkMigration.TargetFor(projects["Data"], 11));
        Assert.Equal("net11.0", FrameworkMigration.TargetFor(projects["Jobs"], 11));
        Assert.Equal("net11.0", FrameworkMigration.TargetFor(projects["Web"], 11));
        Assert.StartsWith("Go to .NET Framework 4.8", FrameworkMigration.StepsFor(projects["Data"], 11)[0], StringComparison.Ordinal);
        Assert.Contains("new ASP.NET Core project", FrameworkMigration.StepsFor(projects["Web"], 11)[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Visual_Basic_slnx_and_projects_without_a_solution_are_read_too()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Write("Shop.slnx", """<Solution><Folder Name="/src/"><Project Path="Shop/Shop.vbproj" /></Folder></Solution>""");
        Write("Shop/Shop.vbproj", Old("v4.8", "Library", """<Compile Include="Cart.vb" />""", WebGuids));
        Write("Shop/Cart.vb", "Imports System.Web.Mvc\n' Dim f = New BinaryFormatter()\nPublic Class Clock\n    Implements IHttpModule\nEnd Class\n");
        Write("Tool/Tool.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net48</TargetFramework><UseWPF>true</UseWPF></PropertyGroup></Project>""");

        var found = FrameworkMigration.Scan(_root, Path.Combine(_root, "none"), TestContext.Current.CancellationToken);
        Assert.Equal([false, true], found.Select(s => s.IsLoose));
        Assert.Equal(["A web project in Visual Basic", "ASP.NET MVC", "HTTP modules and handlers", "Old project format"], found[0].First.Findings.OrderByDescending(f => f.Level).Select(f => f.Title));
        Assert.Equal(MigrationKind.Desktop, found[1].First.Kind);
        Assert.Equal("net11.0-windows", FrameworkMigration.TargetFor(found[1].First, 11));
        Assert.Empty(found[1].First.Findings);
    }

    [Theory]
    [InlineData("net48", "net48")]
    [InlineData("v4.7.2", "net472")]
    [InlineData("net462;net481", "net481")]
    [InlineData("netstandard2.0;net48", "net48")]
    [InlineData("net48;net8.0", null)]
    [InlineData("netstandard2.0", null)]
    [InlineData("net10.0", null)]
    [InlineData("netcoreapp3.1", null)]
    public void Only_projects_that_run_nowhere_else_are_on_the_framework(string frameworks, string? expected)
    {
        Write("A.csproj", $"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>{frameworks}</TargetFrameworks></PropertyGroup></Project>""");
        Assert.Equal(expected, FrameworkMigration.FrameworkOf(ProjectInventory.Read(Path.Combine(_root, "A.csproj"))));
    }

    [Fact]
    public void Projects_that_reference_each_other_still_get_an_order()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Write("A/A.csproj", Old("v4.8", "Library", """<ProjectReference Include="..\B\B.csproj" />"""));
        Write("B/B.csproj", Old("v4.8", "Library", """<Reference Include="A"><HintPath>..\A\bin\Release\A.dll</HintPath></Reference>"""));
        Assert.Equal(2, Scan().Projects.Count);
    }

    [Fact]
    public void Every_note_has_something_to_look_for_and_a_page()
    {
        Assert.All(FrameworkMigrationNotes.All, n =>
        {
            Assert.True(n.References.Count + n.Packages.Count + n.Files.Count > 0 || n.Code is not null || n.Config is not null, n.Title);
            Assert.True(n.Url.StartsWith("https://learn.microsoft.com/", StringComparison.Ordinal) || n.Url.StartsWith("https://devblogs.microsoft.com/", StringComparison.Ordinal), n.Url);
        });
        Assert.Equal(FrameworkMigrationNotes.All.Count, FrameworkMigrationNotes.All.Select(n => n.Title).Distinct().Count());
    }

    [Theory]
    [InlineData("Text encodings of Windows", "Encoding.GetEncoding(1252)", true)]
    [InlineData("Text encodings of Windows", "Encoding.GetEncoding(\"windows-1252\")", true)]
    [InlineData("Text encodings of Windows", "Encoding.GetEncoding(65001)", false)]
    [InlineData("Thread.Abort", "workerThread.Abort();", true)]
    [InlineData("Thread.Abort", "request.Abort();", false)]
    [InlineData("Session", "Session[\"cart\"] = cart;", true)]
    [InlineData("WCF services", "[ServiceBehavior(InstanceContextMode = InstanceContextMode.Single)]", true)]
    [InlineData("Calls to WCF and SOAP services", "class BooksClient : System.ServiceModel.ClientBase<IBooks>, IBooks", true)]
    [InlineData("HTTP modules and handlers", "public class Images : IHttpHandler, IRequiresSessionState", true)]
    [InlineData("Windows features that are packages now", "Registry.LocalMachine.OpenSubKey(key)", true)]
    public void Code_that_matters_is_told_from_code_that_only_looks_alike(string title, string code, bool expected) =>
        Assert.Equal(expected, FrameworkMigrationNotes.All.Single(n => n.Title == title).Code!.IsMatch(code));

    [Fact]
    public async Task The_tool_shows_the_order_and_copies_the_plan_without_touching_a_file()
    {
        Bookstore();
        var before = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);
        var host = TestHost.Memory();
        using var vm = new FrameworkMigrationViewModel(host) { Folder = _root };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal("5 projects on .NET Framework: 2 only to convert, 2 with code to change, 1 with parts to rewrite.", vm.Summary);
        Assert.Equal("Start with Core", vm.StartText);
        Assert.StartsWith("It doesn't depend", vm.WhyText, StringComparison.Ordinal);
        Assert.Equal("Core", vm.SelectedProject?.Name);
        vm.SelectedProject = vm.Projects[^1];
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal("Web", vm.SelectedProject?.Name);

        var plan = FrameworkMigration.ToMarkdown(vm.Selected!.Solution, 11);
        Assert.Contains("## 5. Web (net48 → net11.0)", plan, StringComparison.Ordinal);
        Assert.Contains("  - `Web/Controllers/HomeController.cs:4`", plan, StringComparison.Ordinal);
        Assert.Equal(before, Directory.GetFiles(_root, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText));
    }
}
