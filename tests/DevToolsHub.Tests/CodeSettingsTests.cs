using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Tests.Packages;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

/// <summary>The settings the code reads, next to the files: what the code doesn't settle is never called missing or unused.</summary>
public sealed class CodeSettingsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private const string WebProject = """
        <Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net11.0</TargetFramework><UserSecretsId>books-1</UserSecretsId></PropertyGroup></Project>
        """;

    private const string Start = "var builder = WebApplication.CreateBuilder(args);\nvar services = builder.Services;\nvar config = builder.Configuration;\n";

    private CodeSettings Scan(string program, params (string Path, string Text)[] files)
    {
        if (!files.Any(f => f.Path == "Shop/Shop.csproj"))
        {
            _temp.Write("Shop/Shop.csproj", WebProject);
        }

        _temp.Write("Shop/Program.cs", program);
        foreach (var (path, text) in files)
        {
            _temp.Write(path, text);
        }

        return CodeSettings.Scan(Path.Combine(_temp.Root, "Shop", "Shop.csproj"), TestContext.Current.CancellationToken)!;
    }

    private static List<string> List(CodeSettings code) => [.. code.Settings.Select(s => $"{s.Key} {s.Need}")];

    // ------------------------------------------------------------ what is read

    [Fact]
    public void Values_say_what_happens_without_them()
    {
        var code = Scan(Start + """
            var a = config["A:Plain"];
            var b = builder.Configuration["A:Default"] ?? "x";
            var c = config["A:Throws"] ?? throw new InvalidOperationException();
            var d = config.GetValue<int>("A:Number");
            var e = config.GetValue("A:Given", 5);
            var f = config.GetValue<int?>("A:Nullable");
            var g = config.GetValue<bool>("A:Flag");
            var h = config["A:Checked"];
            if (string.IsNullOrEmpty(h)) { return; }
            ArgumentException.ThrowIfNullOrEmpty(config["A:Guarded"]);
            var db = config.GetConnectionString("Books") ?? throw new InvalidOperationException();
            config["A:Written"] = "x";
            services.AddDbContext<Db>(o => o.UseSqlServer("Name=Orders"));
            """);

        Assert.Equal(
        [
            "A:Checked Unknown", "A:Default Optional", "A:Flag Optional", "A:Given Optional", "A:Guarded Required", "A:Nullable Optional", "A:Number Expected",
            "A:Plain Expected", "A:Throws Required", "ConnectionStrings:Books Required", "ConnectionStrings:Orders Expected",
        ], List(code));
        Assert.Equal(SettingUse.Unknown, code.Of("A:Written").Use);
        Assert.Equal(4, Assert.Single(code.Reads, r => r.Key == "A:Plain").Line);
    }

    [Fact]
    public void Generic_and_typeless_GetValue_with_a_default_are_optional()
    {
        var code = Scan(Start + """var x = config.GetValue<string>("A", "x"); var y = config.GetValue(typeof(int), "B"); var z = config.GetValue("C", 5);""");
        Assert.Equal(["A Optional", "B Expected", "C Optional"], List(code));
    }

    [Fact]
    public void Sections_are_followed_through_variables_methods_fields_and_injection()
    {
        var code = Scan(Start + """
            var store = config.GetSection("Store");
            var url = store["Url"];
            services.AddBooks(config.GetSection("Books"));
            services.AddOrders(config);
            _ = new Mailer(config.GetSection("Mail"));
            var cache = store.GetSection("Cache").GetValue<int>("Minutes");
            """,
            ("Shop/Setup.cs", """
            public static class Setup
            {
                private const string Section = "Orders";
                public static void AddBooks(this IServiceCollection services, IConfiguration books) { var size = books.GetValue<int>("PageSize"); }
                public static void AddOrders(this IServiceCollection services, IConfiguration configuration) { var limit = configuration[$"{Section}:Limit"]; }
            }
            public class Mailer
            {
                private readonly IConfigurationSection _mail;
                public Mailer(IConfigurationSection mail) { _mail = mail; }
                public string? Host => _mail["Host"];
            }
            public class Reader(IConfiguration configuration) { public string? Get() => configuration["Injected"]; }
            public class Old
            {
                private readonly IConfiguration _configuration;
                public Old(IConfiguration configuration) => _configuration = configuration;
                public string? Get() => this._configuration.GetSection("Old").GetSection("Deep").Value;
            }
            """));

        Assert.Equal(["Books:PageSize Expected", "Injected Expected", "Mail:Host Expected", "Old:Deep Expected", "Orders:Limit Expected", "Store:Cache:Minutes Expected", "Store:Url Expected"], List(code));
    }

    [Fact]
    public void A_method_that_gets_the_key_is_followed_to_its_calls()
    {
        var code = Scan(Start + "app.MapGet(\"/\", (Settings s) => s.Get(\"Known\"));", ("Shop/Settings.cs", """
            public class Settings(IConfiguration configuration)
            {
                public string? Get(string key) => configuration["Shop:" + key];
                public string? Url() => Get("Url");
                public string? Other(Dictionary<string, string> d) => d.Get("NotASetting");
            }
            """));

        Assert.Contains("Shop:Url Expected", List(code));
        Assert.Contains("Shop:Known Expected", List(code));
        Assert.DoesNotContain(code.Settings, s => s.Key == "Shop:NotASetting");
    }

    [Fact]
    public void Startup_classes_base_classes_and_static_holders_are_followed()
    {
        var code = Scan("""
            var configuration = new ConfigurationBuilder().AddJsonFile("appsettings.json").AddJsonFile("stores.json").Build();
            AppConfig.Current = configuration;
            var name = configuration["Local"];
            Show(configuration.GetSection("Inner"));
            void Show(IConfiguration section) => Console.WriteLine(section["Name"]);
            var old = System.Configuration.ConfigurationManager.AppSettings["Legacy"];
            """,
            ("Shop/Startup.cs", """
            public class Startup
            {
                public Startup(IConfiguration configuration) { Configuration = configuration; }
                public IConfiguration Configuration { get; }
                private IConfiguration Books => Configuration.GetSection("Books");
                public void ConfigureServices(IServiceCollection services)
                {
                    var size = Books["Size"];
                    services.Configure<Tree>(Configuration.GetSection("Tree"));
                    services.AddSingleton(new Client(Configuration.GetSection("Client")));
                }
            }
            public class Tree { public Tree? Left { get; set; } public int Value { get; set; } }
            public static class AppConfig { public static IConfiguration Current { get; set; } = null!; }
            public class Uses { public string? Get() => AppConfig.Current["Static"]; }
            public abstract class ClientBase(IConfiguration settings) { protected IConfiguration Settings => settings; }
            public class Client(IConfiguration mine) : ClientBase(mine) { public string? Url => mine["Url"]; }
            """));

        Assert.Equal(["Books:Size Expected", "Client:Url Expected", "Inner:Name Expected", "Local Expected", "Static Expected", "Tree:Left Unknown", "Tree:Value Expected"], List(code));
        Assert.Contains(code.Notices, n => n.Contains("stores.json", StringComparison.Ordinal));
        Assert.DoesNotContain(code.Notices, n => n.Contains("appsettings.json", StringComparison.Ordinal));
        Assert.Equal(SettingUse.Unknown, code.Of("Legacy").Use);
        Assert.Equal(SettingUse.NotFound, code.Of("Nowhere").Use);
    }

    private const string BookOptions = """
        public class BookOptions
        {
            public const string SectionName = "Books";
            public string Currency { get; set; } = "EUR";
            public string ApiKey { get; set; } = string.Empty;
            [Required] public string Owner { get; set; } = null!;
            public int PageSize { get; init; }
            public string? Note { get; set; }
            public StoreOptions Store { get; set; } = new();
            public StoreOptions? Backup { get; set; }
            public List<string> Tags { get; set; } = [];
            [ConfigurationKeyName("base-url")] public Uri BaseUrl { get; set; } = null!;
            public Level Level { get; set; }
            public string Computed => ApiKey + Owner;
            public static string Shared { get; set; } = "";
            internal string Hidden { get; set; } = "";
        }
        public class StoreOptions { public string Name { get; set; } = ""; }
        public enum Level { Low, High }
        """;

    [Theory]
    [InlineData("services.Configure<BookOptions>(config.GetSection(BookOptions.SectionName));")]
    [InlineData("services.AddOptions<BookOptions>().Bind(config.GetSection(\"Books\")).ValidateDataAnnotations();")]
    [InlineData("services.AddOptions<BookOptions>().BindConfiguration(BookOptions.SectionName);")]
    [InlineData("var o = config.GetSection(\"Books\").Get<BookOptions>();")]
    [InlineData("var o = new BookOptions(); config.GetSection(\"Books\").Bind(o);")]
    [InlineData("var o = new BookOptions(); config.Bind(\"Books\", o);")]
    [InlineData("services.Configure<BookOptions>(o => config.GetSection(\"Books\").Bind(o));")]
    [InlineData("services.AddOptions<BookOptions>().Configure<IConfiguration>((o, c) => c.GetSection(\"Books\").Bind(o));")]
    [InlineData("services.AddChecked<BookOptions>(config, \"Books\");")]
    public void Every_way_to_bind_a_class_reads_its_properties(string bind)
    {
        var code = Scan(Start + bind, ("Shop/BookOptions.cs", BookOptions), ("Shop/Setup.cs", !bind.Contains("AddChecked", StringComparison.Ordinal) ? "" : """
            public static class Setup
            {
                public static void AddChecked<T>(this IServiceCollection services, IConfiguration configuration, string section) where T : class =>
                    services.AddOptions<T>().Bind(configuration.GetSection(section)).ValidateOnStart();
            }
            """));

        Assert.Equal(
        [
            "Books:ApiKey Expected", "Books:Backup:Name Optional", "Books:base-url Expected", "Books:Currency Optional", "Books:Level Expected", "Books:Note Optional",
            "Books:Owner Required", "Books:PageSize Expected", "Books:Store:Name Expected", "Books:Tags Optional",
        ], List(code));
        Assert.Equal(SettingUse.Read, code.Of("Books:Tags:0").Use);
        Assert.Equal(SettingUse.Read, code.Of("books:pagesize").Use);
        // A typo, though the code has the name of the section.
        Assert.Equal(SettingUse.NotFound, code.Of("Books:PageSizes").Use);
    }

    [Fact]
    public void A_record_needs_every_parameter_without_a_default()
    {
        var code = Scan(Start + "var o = config.GetSection(\"Mail\").Get<MailOptions>();", ("Shop/Mail.cs", "public record MailOptions(string Host, int Port = 25);"));
        Assert.Equal(["Mail:Host Required", "Mail:Port Optional"], List(code));
    }

    [Fact]
    public void Options_set_in_the_code_may_not_need_a_value()
    {
        var code = Scan(Start + "services.Configure<MailOptions>(config.GetSection(\"Mail\")); services.PostConfigure<MailOptions>(o => o.Host = \"x\");",
            ("Shop/Mail.cs", "public class MailOptions { public string Host { get; set; } = \"\"; public string User { get; set; } = \"\"; }"));
        Assert.Equal(["Mail:Host Unknown", "Mail:User Expected"], List(code));
    }

    [Fact]
    public void Options_nobody_gives_a_section_are_noted()
    {
        var code = Scan(Start, ("Shop/Mail.cs", "public class MailOptions { public string Host { get; set; } = \"\"; }\npublic class Mailer(IOptions<MailOptions> options);"));
        Assert.Contains(code.Notices, n => n.StartsWith("Mail.cs:2 asks for the options MailOptions", StringComparison.Ordinal));
    }

    [Fact]
    public void Referenced_projects_and_razor_files_are_read()
    {
        var code = Scan(Start,
            ("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup></Project>"""),
            ("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk" />"""),
            ("Lib/Sender.cs", "public class Sender(IConfiguration c) { string? X => c[\"Lib:Key\"]; }"),
            ("Shop/_Imports.razor", "@inject IConfiguration Config"),
            ("Shop/Home.razor", "<h1>@Config[\"Site:Title\"]</h1>"),
            ("Other/Other.csproj", """<Project Sdk="Microsoft.NET.Sdk" />"""),
            ("Other/Far.cs", "public class Far(IConfiguration c) { string? X => c[\"Other:Key\"]; }"));
        Assert.Equal(["Lib:Key Expected", "Site:Title Unknown"], List(code));
        Assert.Equal(SettingUse.NotFound, code.Of("Other:Key").Use);
    }

    // ------------------------------------------------------------ what isn't known

    [Theory]
    [InlineData("var x = config[args[0]];", "Any:Thing", SettingUse.Unknown)]
    [InlineData("var x = config[$\"Stores:{args[0]}:Url\"];", "Stores:Lisbon:Url", SettingUse.Unknown)]
    [InlineData("var x = config[$\"Stores:{args[0]}:Url\"];", "Any:Thing", SettingUse.NotFound)]
    [InlineData("services.AddThirdParty(config);", "Any:Thing", SettingUse.Unknown)]
    [InlineData("services.AddThirdParty(config.GetSection(\"Third\"));", "Third:Thing", SettingUse.Read)]
    [InlineData("services.AddThirdParty(config.GetSection(\"Third\"));", "Any:Thing", SettingUse.NotFound)]
    [InlineData("services.Configure<PackageOptions>(config.GetSection(\"Third\"));", "Third:Thing", SettingUse.Read)]
    [InlineData("foreach (var s in config.GetSection(\"Third\").GetChildren()) { }", "Third:Thing", SettingUse.Read)]
    [InlineData("builder.Host.UseSerilog((c, l) => l.ReadFrom.Configuration(c.Configuration));", "Serilog:MinimumLevel", SettingUse.Read)]
    [InlineData("builder.Host.UseSerilog((c, l) => l.ReadFrom.Configuration(c.Configuration));", "Any:Thing", SettingUse.NotFound)]
    [InlineData("var x = Environment.GetEnvironmentVariable(\"Any__Thing\");", "Any:Thing", SettingUse.Unknown)]
    [InlineData("#if DEBUG\nvar x = config[\"Any:Thing\"];\n#endif", "Any:Thing", SettingUse.Unknown)]
    [InlineData("services.AddSingleton<IConfiguration>(config);", "Any:Thing", SettingUse.NotFound)]
    [InlineData("", "Logging:LogLevel:Default", SettingUse.DotNet)]
    [InlineData("", "AllowedHosts", SettingUse.DotNet)]
    [InlineData("", "$schema", SettingUse.DotNet)]
    public void What_the_code_does_not_settle_is_not_called_unused(string line, string key, SettingUse use) => Assert.Equal(use, Scan(Start + line).Of(key).Use);

    [Fact]
    public void Another_property_called_Configuration_is_not_the_settings()
    {
        var code = Scan(Start + "var build = new Build(); Console.WriteLine(build.Configuration); foreach (var b in All()) { Send(b.Configuration); } var x = builder.Configuration[\"A\"]; // \"Name=Comment\"",
            ("Shop/Build.cs", "public class Build { public string Configuration { get; set; } = \"Release\"; }"));
        Assert.Equal(["A Expected"], List(code));
        Assert.Equal(SettingUse.NotFound, code.Of("Any:Thing").Use);
    }

    [Fact]
    public void A_library_can_have_readers_elsewhere()
    {
        _temp.Write("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        _temp.Write("Lib/A.cs", "public class A;");
        Assert.Equal(SettingUse.Unknown, CodeSettings.Scan(Path.Combine(_temp.Root, "Lib", "Lib.csproj"), TestContext.Current.CancellationToken)!.Of("Any:Thing").Use);
    }

    // ------------------------------------------------------------ the matrix

    private static readonly CodeSetting[] s_code =
        [new("Books:ApiKey", SettingNeed.Expected), new("Books:Note", SettingNeed.Optional), new("Books:Store", SettingNeed.Required), new("Books:PageSize", SettingNeed.Expected)];

    private static SettingsMatrixResult Matrix(string baseJson, (string Name, string Json)[] files, SettingsLibrary[] libraries, string[]? local = null) =>
        SettingsMatrix.Build(SettingsFlattener.Flatten(baseJson).Entries, [.. files.Select(f => new SettingsFile(f.Name, SettingsFlattener.Flatten(f.Json).Entries))], libraries, s_code, local);

    [Fact]
    public void The_matrix_gets_a_row_for_what_only_the_code_has()
    {
        var matrix = Matrix("""{ "Books": { "PageSize": 5, "Store": { "Name": "x" } } }""", [("Development", "{}"), ("Production", "{}")], [], ["Books:ApiKey"]);
        Assert.Equal(["Books:PageSize", "Books:Store:Name", "Books:ApiKey", "Books:Note"], matrix.Rows.Select(r => r.Key));
        Assert.Equal([SettingCellState.None, SettingCellState.ThisMachine, SettingCellState.NotInFiles], matrix.Rows[2].Cells.Select(c => c.State));
        Assert.False(matrix.Rows[3].HasProblem);
        Assert.Equal(["Books.ApiKey"], SettingsMatrix.VariablesToAdd(matrix, "Production", SettingsKeyStyle.Dot));
        Assert.Empty(SettingsMatrix.VariablesToAdd(matrix, "Development", SettingsKeyStyle.Dot));
    }

    [Fact]
    public void A_library_variable_the_code_reads_is_not_unused()
    {
        var library = new SettingsLibrary("Production", [new("Books.ApiKey", "k"), new("Typo", "1"), new("Host", "sql")]);
        var matrix = Matrix("""{ "Books": { "PageSize": 5, "Store": "s" }, "Db": "#{Host}#/#{Name}#" }""", [("Production", "{}")], [library]);
        Assert.Equal([SettingCellState.None, SettingCellState.FromBase, SettingCellState.Set], matrix.Rows.Single(r => r.Key == "Books:ApiKey").Cells.Select(c => c.State));
        Assert.Equal(SettingCellState.Unused, matrix.Rows.Single(r => r.Key == "Typo").Cells[2].State);
        // Only the token nothing fills.
        Assert.Equal(["Name"], SettingsMatrix.VariablesToAdd(matrix, "Production", SettingsKeyStyle.Dot));
        Assert.Empty(SettingsMatrix.KeysToAdd(matrix, "Production"));
    }

    [Fact]
    public void Without_environment_files_the_base_file_is_the_one_that_lacks_it()
    {
        var matrix = Matrix("""{ "Books": { "PageSize": 5, "Store": "s" } }""", [], []);
        Assert.Equal(SettingCellState.NotInFiles, matrix.Rows.Single(r => r.Key == "Books:ApiKey").Cells[0].State);
        Assert.Equal(["Books:ApiKey"], SettingsMatrix.KeysToAdd(matrix, "Production"));
    }

    [Fact]
    public void This_machine_gives_names_and_never_values()
    {
        _temp.Write("Shop/Shop.csproj", WebProject);
        _temp.Write("Shop/Properties/launchSettings.json", """{ "profiles": { "Shop": { "environmentVariables": { "Mail__Host": "local" } } } }""");
        _temp.Write("secrets/books-1/secrets.json", """{ "Books:ApiKey": "correct-horse-99" }""");
        Assert.Equal(["Books:ApiKey", "Mail:Host"], CodeSettings.ThisMachine(Path.Combine(_temp.Root, "Shop", "Shop.csproj"), Path.Combine(_temp.Root, "secrets")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_tool_reads_the_code_of_the_picked_project()
    {
        _temp.Write("Shop/Shop.csproj", WebProject);
        _temp.Write("Shop/Program.cs", Start + "var a = config[\"Books:ApiKey\"]; var b = config[\"Books:Db\"]; var c = config[\"Books:Tax\"] ?? \"0\";");
        _temp.Write("Shop/appsettings.json", """{ "Books": { "Db": "Server=a;Password=hunter2222;", "Old": 1 }, "Logging": { "LogLevel": { "Default": "Warning" } } }""");
        _temp.Write("Shop/appsettings.Development.json", "{}");
        _temp.Write("Shop/appsettings.Production.json", """{ "Books": { "Db": "#{BooksDb}#" } }""");
        _temp.Write("secrets/books-1/secrets.json", """{ "Books:ApiKey": "correct-horse-99" }""");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new SettingsMatrixViewModel(host, () => [], Path.Combine(_temp.Root, "secrets"));
        await vm.StartAsync();
        await vm.CodeReading;

        Assert.Equal(["Books:Db read", "Books:Old not read", "Books:ApiKey read", "Books:Tax optional", "Logging:LogLevel:Default .NET"], vm.Rows.Select(r => $"{r.Key} {r.CodeText}"));
        Assert.Equal(["only here · ••••", "–", "only this machine", "not in the files"], vm.Rows.Single(r => r.Key == "Books:ApiKey").Cells.Select(c => c.Text));
        Assert.Equal("5 settings · 2 to look at · 1 the code doesn't read", vm.MatrixSummary);

        vm.SelectedRow = vm.Rows.Single(r => r.Key == "Books:ApiKey");
        Assert.EndsWith("Program.cs:4", Assert.Single(vm.SelectedRow.Reads).Place, StringComparison.Ordinal);

        Assert.Equal("Production", vm.LibraryEnvironment);
        await vm.CopyVariablesCommand.ExecuteAsync(SettingsKeyStyle.Dot);
        Assert.Equal(["BooksDb=", "Books.ApiKey="], (await host.Clipboard.GetTextAsync())!.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        await vm.CopyMissingJsonCommand.ExecuteAsync(null);
        Assert.Equal("""{"Books":{"ApiKey":""}}""", string.Concat((await host.Clipboard.GetTextAsync())!.Where(c => !char.IsWhiteSpace(c))));

        await vm.CopyCsvCommand.ExecuteAsync(null);
        var csv = await host.Clipboard.GetTextAsync();
        Assert.Contains("\"Books:Old\",\"not read\",\"\",\"1\"", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2222", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("correct-horse-99", csv, StringComparison.Ordinal);

        vm.OnlyUnread = true;
        Assert.Equal("Books:Old", Assert.Single(vm.Rows).Key);
        vm.LoadExample();
        vm.OnlyUnread = false;
        Assert.Contains(vm.Rows, r => r.Key == "Bookstore:Mail:Host" && r.HasProblem);
    }
}
