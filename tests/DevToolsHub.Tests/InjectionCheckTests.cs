using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Tests.Packages;
using static DevToolsHub.Repos.Core.InjectionState;

namespace DevToolsHub.Tests;

/// <summary>The dependency injection check: what surely fails is found, and what the code doesn't settle is never an error.</summary>
public sealed class InjectionCheckTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private const string WebProject = """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""";
    private const string Start = "using Shop;\nvar builder = WebApplication.CreateBuilder(args);\n";

    /// <summary>Types most of the tests use.</summary>
    private const string Types = """
        namespace Shop;
        public interface IStore { }
        public class SqlStore(ShopDb db) : IStore { }
        public class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options) { }
        public class Reports(IStore store) { }
        public interface IClock { }
        public class Clock : IClock { }

        """;

    private InjectionApp Scan(string program, string types = "", params (string Path, string Text)[] files)
    {
        if (!files.Any(f => f.Path == "Shop/Shop.csproj"))
        {
            _temp.Write("Shop/Shop.csproj", WebProject);
        }

        _temp.Write("Shop/Program.cs", program);
        _temp.Write("Shop/Types.cs", Types + types);
        foreach (var (path, text) in files)
        {
            _temp.Write(path, text);
        }

        return Assert.Single(InjectionCheck.Scan(_temp.Root, TestContext.Current.CancellationToken).Apps, a => a.Name == "Shop");
    }

    private static List<string> Problems(InjectionApp app) => [.. app.Services.Where(s => s.State != Registered).Select(s => $"{s.Service} {s.State}")];

    private List<string> Problems(string setup, string types = "", params (string Path, string Text)[] files) => Problems(Scan(Start + setup, types, files));

    private static InjectedService One(InjectionApp app, string service, InjectionState state) => Assert.Single(app.Services, s => s.Service == service && s.State == state);

    // ------------------------------------------------------------ nobody registered it

    [Fact]
    public void A_service_nobody_registers_is_missing_and_says_who_asks()
    {
        var app = Scan(Start + "builder.Services.AddScoped<Reports>();\nbuilder.Services.AddDbContext<ShopDb>();");
        var missing = One(app, "IStore", Missing);
        Assert.Equal(["Reports(IStore store)"], missing.UsedBy.Select(p => p.Text));
        Assert.EndsWith("Types.cs", missing.Place!.File, StringComparison.Ordinal);
        Assert.Equal(5, missing.Place.Line);
        Assert.Equal(["services.AddScoped<IStore, SqlStore>();"], missing.Fixes);
        Assert.Single(Problems(app));
    }

    [Fact]
    public void Every_way_to_register_counts()
    {
        const string Asks = "public class A(IStore s) { }";
        foreach (var line in (string[])
                 [
                     "builder.Services.AddScoped<IStore, SqlStore>();",
                     "builder.Services.TryAddScoped<IStore, SqlStore>();",
                     "builder.Services.AddScoped(typeof(IStore), typeof(SqlStore));",
                     "builder.Services.AddScoped<IStore>(sp => new SqlStore(sp.GetRequiredService<ShopDb>()));",
                     "builder.Services.AddScoped(sp => (IStore)new SqlStore(null!));",
                     "builder.Services.Add(ServiceDescriptor.Scoped<IStore, SqlStore>());",
                     "builder.Services.Add(new ServiceDescriptor(typeof(IStore), typeof(SqlStore), ServiceLifetime.Scoped));",
                     "IStore store = Make(); builder.Services.AddSingleton(store); static IStore Make() => null!;",
                     "Shop.Setup.AddStores(builder.Services);",
                     "builder.Services.AddStores();",
                     "builder.Host.ConfigureServices((_, services) => services.AddStores());",
                     "builder.Host.ConfigureServices(Shop.Setup.Fill);",
                     "Local(builder); static void Local(WebApplicationBuilder b) => b.Services.AddStores();",
                 ])
        {
            Assert.Equal([], Problems(line + "\nbuilder.Services.AddDbContext<ShopDb>(); builder.Services.AddScoped<A>();", Asks + """
                public static class Setup
                {
                    public static IServiceCollection AddStores(this IServiceCollection services) { Fill(services); return services; }
                    public static void Fill(IServiceCollection services) => services.AddScoped<IStore, SqlStore>();
                }
                """));
        }
    }

    [Fact]
    public void A_registration_nobody_calls_is_said()
    {
        const string Setup = "public static class Setup { public static void AddStores(this IServiceCollection services) => services.AddScoped<IStore, SqlStore>(); }";
        var app = Scan(Start + "builder.Services.AddScoped<Reports>();", Setup);
        Assert.Contains("Setup.AddStores() registers it, but nothing calls it", One(app, "IStore", Missing).Reasons);

        // Its name shows up somewhere: it may be called in a way that isn't followed.
        var maybe = Scan(Start + "builder.Services.AddScoped<Reports>();", Setup + " public class Other { public string Name = nameof(Setup.AddStores); }");
        One(maybe, "IStore", Unknown);
    }

    [Fact]
    public void The_container_takes_a_constructor_it_can_fill()
    {
        const string Lines = "builder.Services.AddSingleton<IClock, Clock>(); builder.Services.AddScoped<A>();";
        Assert.Equal([], Problems(Lines, "public class A { public A(IStore s) { } public A(IClock c) { } }"));
        Assert.Equal([], Problems(Lines, "public class A { public A(IClock c, IStore? s = null) { } }"));
        Assert.Equal([], Problems(Lines, "public class A { public A(IClock c) { } internal A(IStore s) { } }"));
        Assert.Equal(["IStore Missing"], Problems(Lines, "public class A { public A(IStore s) { } public A(IStore s, IClock c) { } }"));
        Assert.Equal(["string Missing"], Problems(Lines, "public class A(IClock c, string name) { }"));
        Assert.Equal([], Problems(Lines, "public class A(IEnumerable<IStore> all) { }"));
    }

    [Fact]
    public void Registered_as_something_else_gives_the_way_out()
    {
        var concrete = Scan(Start + "builder.Services.AddDbContext<ShopDb>(); builder.Services.AddTransient<SqlStore>(); builder.Services.AddScoped<Reports>();");
        Assert.Equal(["services.AddTransient<IStore, SqlStore>();"], One(concrete, "IStore", Missing).Fixes);
        var byInterface = Scan(Start + "builder.Services.AddSingleton<IClock, Clock>(); builder.Services.AddScoped<A>();", "public class A(Clock c) { }");
        Assert.Equal(["Ask for IClock"], One(byInterface, "Clock", Missing).Fixes);
        var options = Scan(Start + "builder.Services.Configure<Mail>(builder.Configuration.GetSection(\"Mail\")); builder.Services.AddScoped<A>();", "public class Mail { } public class A(Mail m) { }");
        Assert.Equal(["Ask for IOptions<Mail>"], One(options, "Mail", Missing).Fixes);
        var logger = Scan(Start + "builder.Services.AddScoped<A>();", "public class A(ILogger log) { }");
        Assert.Equal(["Ask for ILogger<A>"], One(logger, "ILogger", Missing).Fixes);
    }

    [Fact]
    public void Keys_have_to_match()
    {
        const string Lines = "const string Main = \"main\"; builder.Services.AddKeyedSingleton<IClock, Clock>(\"main\"); builder.Services.AddScoped<A>();";
        Assert.Equal([], Problems(Lines, "public static class Keys { public const string Main = \"main\"; } public class A([FromKeyedServices(Keys.Main)] IClock c) { }"));
        Assert.Equal(["IClock [other] Missing"], Problems(Lines, "public class A([FromKeyedServices(\"other\")] IClock c) { }"));
        Assert.Equal(["IClock Missing"], Problems(Lines, "public class A(IClock c) { }"));
        Assert.Equal(["IClock [Names.Pick()] Unknown"], Problems(Lines, "public class A(IServiceProvider p) { object c = p.GetRequiredKeyedService<IClock>(Names.Pick()); }"));
    }

    [Fact]
    public void Generic_services()
    {
        const string Repo = "public class Book { } public interface IRepo<T> { } public class Repo<T>(IClock c) : IRepo<T> { } public class A(IRepo<Book> books) { }";
        Assert.Equal([], Problems("builder.Services.AddSingleton<IClock, Clock>(); builder.Services.AddScoped(typeof(IRepo<>), typeof(Repo<>)); builder.Services.AddScoped<A>();", Repo));
        Assert.Equal(["IClock Missing"], Problems("builder.Services.AddScoped(typeof(IRepo<>), typeof(Repo<>)); builder.Services.AddScoped<A>();", Repo));
        Assert.Equal(["IRepo<Book> Missing"], Problems("builder.Services.AddScoped<IRepo<Clock>, Repo<Clock>>(); builder.Services.AddSingleton<IClock, Clock>(); builder.Services.AddScoped<A>();", Repo));
        // Which types it is called with isn't followed.
        Assert.Equal(["IRepo<Book> Unknown"], Problems("builder.Services.AddRepo<Book>(); builder.Services.AddSingleton<IClock, Clock>(); builder.Services.AddScoped<A>();",
            Repo + " public static class Setup { public static void AddRepo<T>(this IServiceCollection s) => s.AddScoped<IRepo<T>, Repo<T>>(); }"));
    }

    [Fact]
    public void What_dotnet_brings()
    {
        const string Asks = "public class A(ILogger<A> log, IConfiguration c, IOptions<A> o, IOptionsMonitor<A> m, IWebHostEnvironment e, IServiceProvider p, IHostApplicationLifetime l) { }";
        Assert.Equal([], Problems("builder.Services.AddSingleton<A>();", Asks));
        const string Cache = "public class A(IMemoryCache cache, IHttpClientFactory http) { }";
        Assert.Equal(["IHttpClientFactory Missing", "IMemoryCache Missing"], Problems("builder.Services.AddControllers(); builder.Services.AddSingleton<A>();", Cache));
        Assert.Equal(["IHttpClientFactory Missing"], Problems("builder.Services.AddRazorPages(); builder.Services.AddSingleton<A>();", Cache));
        Assert.Equal([], Problems("builder.Services.AddMemoryCache().AddHttpClient(); builder.Services.AddSingleton<A>();", Cache));
        // A package may bring them.
        Assert.Equal(["IHttpClientFactory Unknown", "IMemoryCache Unknown"], Problems("builder.Services.AddBookPackage(); builder.Services.AddSingleton<A>();", Cache));
    }

    // ------------------------------------------------------------ what makes things

    [Fact]
    public void Controllers_endpoints_middleware_and_filters()
    {
        const string App = "\nvar app = builder.Build();\n";
        Assert.Equal(["IStore Missing"], Problems("builder.Services.AddControllers();", "public class BooksController(IStore s) : ControllerBase { }"));
        Assert.Equal([], Problems("builder.Services.AddSingleton<IClock, Clock>();", "public class BooksController(IStore s) : ControllerBase { }"));
        Assert.Equal(["IClock Missing"], Problems("builder.Services.AddControllers();", "public class BooksController : ControllerBase { [HttpGet] public int Get([FromServices] IClock c, Book b) => 1; } public class Book { }"));
        Assert.Equal(["IStore Missing"], Problems(App + "app.MapGet(\"/x\", (IStore store, Book book, int id) => 1);", "public class Book { }"));
        Assert.Equal(["IStore Missing"], Problems(App + "app.MapBooks();", "public static class Books { public static void MapBooks(this IEndpointRouteBuilder app) => app.MapGet(\"/x\", Get); static int Get(IStore s) => 1; }"));
        Assert.Equal(["IStore Missing"], Problems(App + "app.UseMiddleware<Gate>();", "public class Gate(RequestDelegate next) { public Task InvokeAsync(HttpContext c, IStore s) => next(c); }"));
        Assert.Equal(["Gate Missing"], Problems(App + "app.UseMiddleware<Gate>();", "public class Gate : IMiddleware { }"));
        Assert.Equal(["Audit Missing"], Problems("builder.Services.AddControllers();", "public class Audit : IActionFilter { } [ServiceFilter(typeof(Audit))] public class BooksController : ControllerBase { }"));
        Assert.Equal(["Sign Missing"], Problems("builder.Services.AddHttpClient(\"x\").AddHttpMessageHandler<Sign>();", "public class Sign : DelegatingHandler { }"));
        Assert.Equal([], Problems("builder.Services.AddHttpClient<Prices>();", "public class Prices(HttpClient http, ILogger<Prices> log) { }"));
        Assert.Equal(["IStore Missing"], Problems(App + "using var scope = app.Services.CreateScope(); scope.ServiceProvider.GetRequiredService<IStore>();"));
    }

    [Fact]
    public void Razor_and_blazor()
    {
        var files = new[]
        {
            ("Shop/_Imports.razor", "@using Shop.Books"),
            ("Shop/Books/IShelf.cs", "namespace Shop.Books; public interface IShelf { }"),
            ("Shop/Pages/List.razor", "@page \"/\"\n@inject IShelf Shelf\n@* @inject IClock Old *@\n@inject NavigationManager Nav\n@code {\n    [Inject] private IStore Store { get; set; } = default!;\n}"),
            ("Shop/Pages/Edit.razor", "<p />"),
            ("Shop/Pages/Edit.razor.cs", "namespace Shop.Pages; public partial class Edit { [Inject] public IClock Clock { get; set; } }"),
        };
        var app = Scan(Start + "builder.Services.AddRazorComponents();", "", files);
        Assert.Equal(["IClock Missing", "IShelf Missing", "IStore Missing"], Problems(app));
        Assert.Equal(2, One(app, "IShelf", Missing).Place!.Line);
        Assert.Equal(["IStore Missing"], Problems("builder.Services.AddRazorPages();", "public class IndexModel(IStore s) : PageModel { }", ("Shop/Pages/List.razor", ""), ("Shop/Pages/Edit.razor.cs", "")));
    }

    [Fact]
    public void A_component_only_shown_in_the_browser_is_not_an_error_of_the_server()
    {
        _temp.Write("Client/Client.csproj", """<Project Sdk="Microsoft.NET.Sdk.BlazorWebAssembly"><ItemGroup><ProjectReference Include="../Parts/Parts.csproj" /></ItemGroup></Project>""");
        _temp.Write("Client/Program.cs", "var builder = WebAssemblyHostBuilder.CreateDefault(args); builder.Services.AddScoped<Parts.ICart, Parts.Cart>(); await builder.Build().RunAsync();");
        _temp.Write("Client/Basket.razor", "@inject Parts.ICart Cart\n@inject Parts.IGone Gone");
        _temp.Write("Parts/Parts.csproj", """<Project Sdk="Microsoft.NET.Sdk.Razor"></Project>""");
        _temp.Write("Parts/Cart.cs", "namespace Parts; public interface IGone { } public interface ICart { } public class Cart(IJSRuntime js) : ICart { }");
        _temp.Write("Parts/CartView.razor", "@inject ICart Cart");
        var server = Scan(Start + "builder.Services.AddRazorComponents().AddInteractiveWebAssemblyComponents();", "",
            ("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><ProjectReference Include="../Client/Client.csproj" /></ItemGroup></Project>"""));
        Assert.Equal(["ICart Unknown"], Problems(server));
        var client = Assert.Single(InjectionCheck.Scan(_temp.Root, TestContext.Current.CancellationToken).Apps, a => a.Name == "Client");
        Assert.Equal(["IGone Missing"], Problems(client));
    }

    // ------------------------------------------------------------ scoped in a singleton

    private const string Data = "builder.Services.AddDbContext<ShopDb>(); builder.Services.AddScoped<IStore, SqlStore>();\n";

    [Fact]
    public void A_worker_that_keeps_a_context()
    {
        var app = Scan("""
            using Shop;
            var builder = Host.CreateApplicationBuilder(args);
            builder.Services.AddWindowsService();
            builder.Services.AddDbContext<ShopDb>();
            builder.Services.AddHostedService<Sync>();
            builder.Services.AddHostedService<Good>();
            builder.Build().Run();
            """, "public class Sync(ShopDb db) : BackgroundService { } public class Good(IServiceScopeFactory scopes) : BackgroundService { void Run() { using var s = scopes.CreateScope(); s.ServiceProvider.GetRequiredService<ShopDb>(); } }",
            ("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Worker"></Project>"""));
        Assert.Equal(["Sync → ShopDb Lifetime"], Problems(app));
        var problem = One(app, "Sync → ShopDb", Lifetime);
        Assert.Contains("IServiceScopeFactory", problem.Fixes[0], StringComparison.Ordinal);
        Assert.Contains("AddDbContextFactory", problem.Fixes[1], StringComparison.Ordinal);
        Assert.Contains("Runs by itself, as IHostedService.", One(app, "Good", Registered).Reasons);
    }

    [Fact]
    public void Ways_to_keep_a_scoped_service()
    {
        Assert.Equal(["Reports → IStore Lifetime"], Problems(Data + "builder.Services.AddSingleton<Reports>();"));
        Assert.Equal([], Problems(Data + "builder.Services.AddScoped<Reports>();"));
        // Through a transient one, and through a list.
        Assert.Equal(["A → IStore Lifetime"], Problems(Data + "builder.Services.AddTransient<Reports>(); builder.Services.AddSingleton<A>();", "public class A(Reports r) { }"));
        Assert.Equal(["A → IEnumerable<IStore> Lifetime"], Problems(Data + "builder.Services.AddSingleton<A>();", "public class A(IEnumerable<IStore> all) { }"));
        // The provider a singleton gets is the root one.
        Assert.Equal(["A → IStore Lifetime"], Problems(Data + "builder.Services.AddSingleton<A>();", "public class A(IServiceProvider services) { void Go() => services.GetRequiredService<IStore>(); }"));
        Assert.Equal([], Problems(Data + "builder.Services.AddSingleton<A>();", "public class A(IServiceProvider services) { void Go() { using var scope = services.CreateScope(); scope.ServiceProvider.GetRequiredService<IStore>(); } }"));
        Assert.Equal(["Reports → IStore Lifetime"], Problems(Data + "builder.Services.AddSingleton<Reports>(sp => new Reports(sp.GetRequiredService<IStore>()));"));
        Assert.Equal([], Problems(Data + "builder.Services.AddSingleton<Reports>(sp => { using var scope = sp.CreateScope(); return new Reports(scope.ServiceProvider.GetRequiredService<IStore>()); });"));
        Assert.Equal(["A → IOptionsSnapshot<Clock> Lifetime"], Problems("builder.Services.AddSingleton<A>();", "public class A(IOptionsSnapshot<Clock> o) { }"));
        Assert.Equal(["Gate → IStore Lifetime"], Problems(Data + "var app = builder.Build(); app.UseMiddleware<Gate>();", "public class Gate(RequestDelegate next, IStore s) { public Task InvokeAsync(HttpContext c, IStore s) => next(c); }"));
        Assert.Equal(["IStore Lifetime"], Problems(Data + "var app = builder.Build(); app.Services.GetRequiredService<IStore>();"));
    }

    [Fact]
    public void A_factory_of_contexts_after_the_context()
    {
        const string Asks = "public class A(IDbContextFactory<ShopDb> f) { }";
        Assert.Equal([], Problems("builder.Services.AddDbContextFactory<ShopDb>(); builder.Services.AddSingleton<A>();", Asks));
        Assert.Equal(["IDbContextFactory<ShopDb> → DbContextOptions<ShopDb> Lifetime"], Problems("builder.Services.AddDbContext<ShopDb>(); builder.Services.AddDbContextFactory<ShopDb>(); builder.Services.AddSingleton<A>();", Asks));
        Assert.Equal([], Problems("builder.Services.AddDbContext<ShopDb>(optionsLifetime: ServiceLifetime.Singleton, contextLifetime: ServiceLifetime.Scoped); builder.Services.AddDbContextFactory<ShopDb>(); builder.Services.AddSingleton<A>();", Asks));
    }

    // ------------------------------------------------------------ what the code doesn't settle

    [Fact]
    public void Conditions()
    {
        const string Ask = "builder.Services.AddScoped<A>();";
        const string A = "public class A(IClock c) { }";
        var some = Scan(Start + "if (builder.Environment.IsDevelopment()) { builder.Services.AddSingleton<IClock, Clock>(); }\n" + Ask, A);
        Assert.Contains("only registered when builder.Environment.IsDevelopment()", One(some, "IClock", Unknown).Reasons[0], StringComparison.Ordinal);
        Assert.Equal([], Problems("if (args.Length > 0) builder.Services.AddSingleton<IClock, Clock>(); else builder.Services.AddScoped<IClock, Clock>();\n" + Ask, A));
        Assert.Equal([], Problems("switch (args.Length) { case 0: builder.Services.AddSingleton<IClock, Clock>(); break; default: builder.Services.AddFake(); break; }\n" + Ask,
            A + " public static class Setup { public static void AddFake(this IServiceCollection s) => s.AddSingleton<IClock, Clock>(); }"));
        // Both only then.
        Assert.Equal([], Problems("if (args.Length > 0) { builder.Services.AddSingleton<IClock, Clock>(); " + Ask + " }", A));
        Assert.Equal(["IClock Unknown"], Problems("if (args.Length > 0) { builder.Services.AddSingleton<IClock, Clock>(); } else { " + Ask + " }", A));
        Assert.Equal(["IClock Unknown"], Problems("builder.Services.AddClock(args);\n" + Ask, A + " public static class Setup { public static void AddClock(this IServiceCollection s, string[] a) { if (a.Length == 0) { return; } s.AddSingleton<IClock, Clock>(); } }"));
        // Scoped here and singleton there.
        Assert.Equal(["B → IClock Unknown"], Problems("if (args.Length > 0) builder.Services.AddSingleton<IClock, Clock>(); else builder.Services.AddScoped<IClock, Clock>();\nbuilder.Services.AddSingleton<B>();", "public class B(IClock c) { }"));
    }

    [Fact]
    public void Registrations_that_cannot_be_seen_are_never_an_error()
    {
        foreach (var line in (string[])
                 [
                     "builder.Services.Scan(s => s.FromAssemblyOf<Clock>().AddClasses().AsMatchingInterface());",
                     "foreach (var t in typeof(Clock).Assembly.GetTypes()) { builder.Services.AddScoped(t.GetInterfaces()[0], t); }",
                     "foreach (var t in Find()) { builder.Services.Add(new ServiceDescriptor(t, t, ServiceLifetime.Scoped)); }",
                     "builder.Services.AddBookPackage(typeof(Program).Assembly);",
                     "builder.Services.AddBookProxy<IStore>();",
                     "builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());",
                     "var made = Make(); builder.Services.AddSingleton(made);",
                 ])
        {
            Assert.Equal(["IStore Unknown"], Problems(line + "\nbuilder.Services.AddScoped<Reports>();"));
        }

        Assert.Equal(["IStore Unknown"], Problems("builder.Services.AddScoped<Reports>();", "[Service(typeof(IStore))] public class MemoryStore : IStore { }"));
        Assert.Equal(["IStore Unknown"], Problems("#if WINDOWS\nbuilder.Services.AddScoped<IStore, SqlStore>();\n#endif\nbuilder.Services.AddScoped<Reports>();"));
        Assert.Equal(["IStore Unknown"], Problems("builder.Services.AddGenerated(); builder.Services.AddScoped<Reports>();", "public static partial class Setup { public static partial IServiceCollection AddGenerated(this IServiceCollection services); }"));
        Assert.Equal(["IStore Unknown"], Problems("builder.Services.AddScoped<Reports>();", "", ("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><ProjectReference Include="../Gone/Gone.csproj" /></ItemGroup></Project>""")));
        // A package that doesn't look for classes changes nothing.
        Assert.Equal(["IStore Missing"], Problems("builder.Services.AddBookPackage(); builder.Services.AddScoped<Reports>();", "", ("Shop/Shop.csproj", WebProject)));
    }

    [Fact]
    public void Startup_and_modules_are_followed()
    {
        Assert.Equal([], Problems(Scan("Host.CreateDefaultBuilder(args).ConfigureWebHostDefaults(w => w.UseStartup<Shop.Startup>()).Build().Run();",
            "public class Startup { public void ConfigureServices(IServiceCollection services) { services.AddScoped<IStore, SqlStore>(); services.AddDbContext<ShopDb>(); services.AddControllers(); } } public class BooksController(IStore s) : ControllerBase { }")));
        Assert.Equal([], Problems("foreach (var module in Modules.All()) { module.Install(builder.Services); }\nbuilder.Services.AddScoped<A>();",
            "public interface IModule { void Install(IServiceCollection services); } public class Clocks : IModule { public void Install(IServiceCollection services) => services.AddSingleton<IClock, Clock>(); } public class A(IClock c) { }"));
    }

    // ------------------------------------------------------------ the tool

    [Fact]
    public async Task The_tool_lists_what_needs_a_look_first()
    {
        Scan(Start + Data + "builder.Services.AddSingleton<Reports>(); builder.Services.AddScoped<A>(); if (args.Length > 0) builder.Services.AddSingleton<Clock>();", "public class A(IClock c, Clock d) { }");
        _temp.Write("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk"></Project>""");
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new InjectionCheckViewModel(host, () => []);
        await vm.StartAsync();

        Assert.Equal(["IClock", "Reports → IStore", "Clock"], vm.Services.Take(3).Select(s => s.Name));
        Assert.StartsWith("1 app · 1 service not registered · 1 scoped service in a singleton · 1 that", vm.Summary, StringComparison.Ordinal);
        await vm.CopyCsvCommand.ExecuteAsync(null);
        Assert.Contains("Shop,Not registered,IClock,,", await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);

        vm.ToggleStateCommand.Execute(vm.Chips.Single(c => c.State == Registered));
        Assert.Contains(vm.Services, s => s.Name == "ShopDb" && s.Lifetime == "Scoped");
        Assert.DoesNotContain(vm.Services, s => s.Service.State != Registered);
        vm.FilterText = "nothing like it";
        Assert.Empty(vm.Services);
    }
}
