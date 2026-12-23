using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Tests.Packages;
using static DevToolsHub.Repos.Core.EndpointAccess;

namespace DevToolsHub.Tests;

/// <summary>The endpoint map: every route is found, and nothing is said to be protected unless the code shows it.</summary>
public sealed class EndpointMapTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private const string WebProject = """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""";
    private const string Start = "var builder = WebApplication.CreateBuilder(args);\n";

    private EndpointApp Scan(string program, params (string Path, string Text)[] files)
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

        return Assert.Single(EndpointMap.Scan(_temp.Root, TestContext.Current.CancellationToken).Apps);
    }

    private static List<string> List(EndpointApp app) =>
        [.. app.Endpoints.Select(e => $"{e.Method} {e.Route} {e.Access}".Trim()).Order(StringComparer.Ordinal)];

    private static EndpointInfo One(EndpointApp app, string route) => Assert.Single(app.Endpoints, e => e.Route == route);

    private EndpointAccess Access(string code, params (string Path, string Text)[] files) => One(Scan(Start + code, files), "/x").Access;

    // ------------------------------------------------------------ minimal APIs

    [Fact]
    public void Groups_and_their_rules_reach_the_endpoints_in_them()
    {
        var app = Scan(Start + """
            var app = builder.Build();
            const string Prefix = "/api";
            var api = app.MapGroup(Prefix);
            var books = api.MapGroup("books").WithTags("Books");
            books.MapGet("/", () => "all");
            books.MapGet("/{id:int}", (int id) => id).WithName("book").RequireAuthorization();
            books.MapPost("", Create).AllowAnonymous();
            var orders = api.MapGroup($"{nameof(orders)}");
            orders.MapDelete("{id}", (int id) => id);
            // Asked after the endpoint was mapped, and it counts all the same.
            orders.RequireAuthorization();
            app.MapMethods("/ping", ["GET", "HEAD"], () => "pong");
            app.Run();
            static string Create() => "made";
            """);

        Assert.Equal(
        [
            "DELETE /api/orders/{id} Protected",
            "GET /api/books NotDefined",
            "GET /api/books/{id:int} Protected",
            "GET, HEAD /ping NotDefined",
            "POST /api/books Anonymous",
        ], List(app));
        Assert.Equal(6, One(app, "/api/books/{id:int}").Line - 1);
    }

    [Fact]
    public void Extension_methods_are_followed_with_the_group_they_get()
    {
        var app = Scan("""
            using Shop.Endpoints;
            var builder = WebApplication.CreateBuilder(args);
            var app = builder.Build();
            app.MapGroup("/admin").RequireAuthorization().MapBooks();
            app.MapBooks();
            app.MapSecure().MapGet("/me", () => 1);
            OrderEndpoints.Map(app);
            """,
            ("Shop/Endpoints/Books.cs", """
            namespace Shop.Endpoints;
            public static class BookEndpoints
            {
                public static IEndpointRouteBuilder MapBooks(this IEndpointRouteBuilder routes)
                {
                    routes.MapGet("/books", List);
                    return routes;
                }
                public static RouteGroupBuilder MapSecure(this IEndpointRouteBuilder routes) => routes.MapGroup("/secure").RequireAuthorization();
                private static string List() => "";
            }
            public static class OrderEndpoints
            {
                public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/orders", [Authorize] () => 1);
            }
            """));

        Assert.Equal(["GET /admin/books Protected", "GET /books NotDefined", "GET /orders Protected", "GET /secure/me Protected"], List(app));
    }

    [Fact]
    public void Code_that_nothing_calls_is_listed_without_trusting_it()
    {
        var app = Scan(Start + "var app = builder.Build(); app.MapEverything();",
            ("Shop/Modules.cs", """
            public class BooksModule : ICarterModule
            {
                public void AddRoutes(IEndpointRouteBuilder app)
                {
                    app.MapGet("/books", () => 1);
                    app.MapGet("/safe", () => 1).RequireAuthorization();
                }
            }
            public class Holder { private WebApplication _app; void Go() { _app.MapGet("/held", () => 1); } }
            """));

        Assert.Equal(Unknown, One(app, "/books").Access);
        Assert.Contains("No call to BooksModule.AddRoutes() was found", One(app, "/books").Reasons[0], StringComparison.Ordinal);
        Assert.Equal(Protected, One(app, "/safe").Access);
        Assert.Equal(Unknown, One(app, "/held").Access);
        Assert.Equal(Unknown, One(app, "/(MapEverything)").Access);
    }

    [Fact]
    public void Two_objects_with_the_same_method_do_not_lend_each_other_their_group()
    {
        const string Modules = """
            public class Books { public void Map(IEndpointRouteBuilder r) { r.MapGet("/books", () => 1); } }
            public class Orders { public void Map(IEndpointRouteBuilder r) { r.MapGet("/orders", () => 1); } }
            """;
        var known = Scan(Start + """
            var app = builder.Build();
            var books = new Books(); Orders orders = new();
            books.Map(app);
            orders.Map(app.MapGroup("/in").RequireAuthorization());
            """, ("Shop/Modules.cs", Modules));
        Assert.Equal(["GET /books NotDefined", "GET /in/orders Protected"], List(known));
    }

    [Fact]
    public void An_interface_in_a_loop_reaches_every_implementation()
    {
        var app = Scan(Start + """
            var app = builder.Build();
            var secure = app.MapGroup("/s").RequireAuthorization();
            foreach (var endpoint in app.Services.GetServices<IEndpoint>()) endpoint.MapEndpoint(secure);
            """,
            ("Shop/A.cs", """
            public interface IEndpoint { void MapEndpoint(IEndpointRouteBuilder app); }
            public class A : IEndpoint { public void MapEndpoint(IEndpointRouteBuilder app) => app.MapGet("/a", () => 1); }
            public class B : IEndpoint { public void MapEndpoint(IEndpointRouteBuilder app) => app.MapGet("/b", () => 1).AllowAnonymous(); }
            """));
        Assert.Equal(["GET /s/a Protected", "GET /s/b Anonymous"], List(app));
    }

    // ------------------------------------------------------------ never "protected" without proof

    [Theory]
    [InlineData("app.MapGet(\"/x\", () => 1).RequireAuthorization();", Protected)]
    [InlineData("app.MapGet(\"/x\", () => 1).RequireAuthorization().AllowAnonymous();", Anonymous)]
    [InlineData("app.MapGroup(\"\").AllowAnonymous().MapGet(\"/x\", () => 1).RequireAuthorization();", Anonymous)]
    [InlineData("var e = app.MapGet(\"/x\", () => 1); if (app.Environment.IsProduction()) e.RequireAuthorization();", Unknown)]
    [InlineData("var e = app.MapGet(\"/x\", () => 1).RequireAuthorization(); if (app.Environment.IsDevelopment()) { e.AllowAnonymous(); }", Unknown)]
    [InlineData("var g = app.Environment.IsDevelopment() ? app.MapGroup(\"\") : app.MapGroup(\"\").RequireAuthorization(); g.MapGet(\"/x\", () => 1);", Unknown)]
    [InlineData("RouteGroupBuilder g = app.MapGroup(\"\"); if (args.Length > 0) { g = app.MapGroup(\"\").RequireAuthorization(); } g.MapGet(\"/x\", () => 1);", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).RequireAuthorization(\"nowhere\");", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).RequireAuthorization(app.Configuration[\"Policy\"]);", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).RequireAuthorization(p => p.RequireRole(\"admin\"));", Protected)]
    [InlineData("app.MapGet(\"/x\", () => 1).RequireAuthorization(p => p.RequireAssertion(_ => true));", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).RequireAuthorization(p => { if (args.Length > 0) p.RequireAuthenticatedUser(); });", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).RequirePermission(\"read\");", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).AddEndpointFilter<ApiKeyFilter>();", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).AddEndpointFilter<TimingFilter>();", NotDefined)]
    [InlineData("app.MapGet(\"/x\", Elsewhere.Handler);", Unknown)]
    [InlineData("app.MapGet(\"/x\", () => 1).WithMetadata(new AuthorizeAttribute { Roles = \"admin\" });", Protected)]
    [InlineData("app.MapGet(\"/x\", () => 1).WithMetadata(new AllowAnonymousAttribute()).RequireAuthorization();", Anonymous)]
    [InlineData("app.MapGet(\"/x\", [Authorize(Policy = \"nowhere\")] () => 1);", Unknown)]
    public void Minimal_api_rules(string map, EndpointAccess expected) => Assert.Equal(expected, Access("var app = builder.Build();\n" + map));

    [Theory]
    [InlineData("o.AddPolicy(\"p\", p => p.RequireAuthenticatedUser());", Protected)]
    [InlineData("o.AddPolicy(\"p\", p => p.RequireAssertion(c => true));", Unknown)]
    [InlineData("o.AddPolicy(\"p\", p => p.Requirements.Add(new AgeRequirement()));", Unknown)]
    [InlineData("o.AddPolicy(\"P\", new AuthorizationPolicyBuilder().RequireClaim(\"scope\").Build());", Protected)]
    [InlineData("if (args.Length > 0) o.AddPolicy(\"p\", p => p.RequireAuthenticatedUser());", Unknown)]
    public void A_policy_counts_only_when_it_refuses_anonymous_users(string policy, EndpointAccess expected) =>
        Assert.Equal(expected, Access($$"""
            builder.Services.AddAuthorization(o => { {{policy}} });
            builder.Services.AddCors(o => o.AddPolicy("p", c => c.AllowAnyOrigin()));
            var app = builder.Build();
            app.MapGet("/x", () => 1).RequireAuthorization("p");
            """));

    [Theory]
    [InlineData("builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);", "", Protected)]
    [InlineData("builder.Services.AddAuthorization(o => { var p = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(); o.FallbackPolicy = p; });", "", Protected)]
    [InlineData("builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());", "", Protected)]
    [InlineData("builder.Services.AddAuthorizationBuilder().SetFallbackPolicy(null);", "", NotDefined)]
    [InlineData("if (!builder.Environment.IsDevelopment()) builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);", "", Unknown)]
    [InlineData("builder.Services.AddAuthorization(o => { o.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build(); o.FallbackPolicy = o.DefaultPolicy; });", "", Unknown)]
    [InlineData("builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);", ".AllowAnonymous()", Anonymous)]
    [InlineData("builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);", ".ShortCircuit()", NotDefined)]
    [InlineData("builder.Services.AddShopSecurity();", "", Protected)]
    [InlineData("builder.Services.AddFromAPackage();", "", Unknown)]
    public void The_fallback_policy(string setup, string rule, EndpointAccess expected) =>
        Assert.Equal(expected, Access($"{setup}\nvar app = builder.Build();\napp.MapGet(\"/x\", () => 1){rule};",
            ("Shop/Security.cs", setup.Contains("AddFromAPackage", StringComparison.Ordinal)
                // Written here, and nothing calls it.
                ? "static class S { public static void AddOther(this IServiceCollection s) => s.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy); }"
                : setup.Contains("AddShopSecurity", StringComparison.Ordinal)
                    ? "static class S { public static IServiceCollection AddShopSecurity(this IServiceCollection s) { s.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy); return s; } }" : "")));

    [Fact]
    public void A_changed_default_policy_changes_authorize() =>
        Assert.Equal(Unknown, Access("""
            builder.Services.AddAuthorization(o => o.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build());
            var app = builder.Build();
            app.MapGet("/x", () => 1).RequireAuthorization();
            """));

    [Fact]
    public void An_early_return_makes_the_rest_conditional() =>
        Assert.Equal(Unknown, Access("builder.Services.AddSafe(builder.Configuration);\nvar app = builder.Build();\napp.MapGet(\"/x\", () => 1);",
            ("Shop/Safe.cs", """
            static class S
            {
                public static void AddSafe(this IServiceCollection s, IConfiguration c)
                {
                    if (c["Auth"] is null) { return; }
                    s.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);
                }
            }
            """)));

    [Fact]
    public void Startup_needs_the_middleware_for_its_fallback_policy()
    {
        const string Program = "public class Program { public static void Main(string[] args) => CreateHostBuilder(args).Build().Run(); public static IHostBuilder CreateHostBuilder(string[] args) => Host.CreateDefaultBuilder(args).ConfigureWebHostDefaults(web => web.UseStartup<Startup>()); }";
        static string Startup(string middleware) => $$"""
            public class Startup
            {
                public void ConfigureServices(IServiceCollection services) => services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);
                public void Configure(IApplicationBuilder app)
                {
                    app.UseRouting();{{middleware}}
                    app.UseEndpoints(endpoints => { endpoints.MapGet("/x", () => 1); });
                }
            }
            """;
        Assert.Equal(Unknown, One(Scan(Program, ("Shop/Startup.cs", Startup(""))), "/x").Access);
        Assert.Equal(Protected, One(Scan(Program, ("Shop/Startup.cs", Startup("app.UseAuthorization();"))), "/x").Access);
    }

    [Fact]
    public void Conditions_and_branches_are_said()
    {
        var app = Scan(Start + """
            var app = builder.Build();
            if (app.Environment.IsDevelopment()) { app.MapOpenApi(); }
            app.Map("/old", branch => branch.Run(async c => { }));
            app.MapHealthChecks("/health");
            """);
        Assert.Equal(["ANY /health NotDefined", "GET /openapi/{documentName}.json NotDefined"], List(app));
        Assert.Equal(["Only mapped when app.Environment.IsDevelopment()."], One(app, "/openapi/{documentName}.json").Notes);
    }

    // ------------------------------------------------------------ controllers

    private EndpointApp Controllers(string code, string map = "app.MapControllers();", string setup = "") =>
        Scan(Start + setup + "\nvar app = builder.Build();\n" + map, ("Shop/Controllers.cs", code));

    [Fact]
    public void Controller_routes()
    {
        var app = Controllers("""
            [ApiController, Route("api/[controller]")]
            public class BooksController : ControllerBase
            {
                [HttpGet] public string All() => "";
                [HttpGet("{id}")] public string OneAsync(int id) => "";
                [HttpPost, Route("import")] public void Import() { }
                [HttpDelete("/raw/[action]")] public void RemoveAsync() { }
                [NonAction] public void Helper() { }
                public static void Shared() { }
                private void Hidden() { }
            }
            public abstract class Base : ControllerBase { [HttpGet("base")] public string Common() => ""; }
            [Route("shelf")] public class ShelvesController : Base { }
            [NonController] public class NotAController { [HttpGet("no")] public void No() { } }
            class InternalController { [HttpGet("no")] public void No() { } }
            """);
        Assert.Equal(
        [
            "DELETE /raw/Remove NotDefined", "GET /api/Books NotDefined", "GET /api/Books/{id} NotDefined", "GET /shelf/base NotDefined", "POST /api/Books/import NotDefined",
        ], List(app));
    }

    [Fact]
    public void Conventional_routes()
    {
        var app = Controllers("""
            public class HomeController : Controller { public IActionResult Index() => View(); [Authorize] public IActionResult Account() => View(); }
            [Area("Admin")] public class UsersController : Controller { public IActionResult Index() => View(); }
            """, """
            app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}");
            app.MapControllerRoute(name: "default", pattern: "{controller=Home}/{action=Index}/{id?}");
            """);
        Assert.Equal(["ANY /Admin/Users/Index/{id?} NotDefined", "ANY /Home/Account/{id?} Protected", "ANY /Home/Index/{id?} NotDefined"], List(app));
    }

    [Theory]
    [InlineData("[Authorize]", "", Protected)]
    [InlineData("[Authorize]", "[AllowAnonymous]", Anonymous)]
    [InlineData("[AllowAnonymous]", "[Authorize]", Anonymous)]
    [InlineData("[Authorize(Roles = Roles.Admin)]", "", Protected)]
    [InlineData("[Authorize(Roles = \"\")]", "", Protected)]
    [InlineData("[Authorize(Policies.Books)]", "", Protected)]
    [InlineData("[Authorize(Policy = Policies.Loose)]", "", Unknown)]
    [InlineData("[Authorize(Policy = Policies.Loose)]", "[Authorize(Roles = \"a\")]", Protected)]
    [InlineData("[AdminOnly]", "", Protected)]
    [InlineData("[Permission(\"books.read\")]", "", Unknown)]
    [InlineData("[ApiKey]", "", Unknown)]
    [InlineData("[RequiredScope(\"read\")]", "", Unknown)]
    [InlineData("[TypeFilter(typeof(ApiKeyAttribute))]", "", Unknown)]
    [InlineData("[Timed]", "", NotDefined)]
    [InlineData("[ValidateAntiForgeryToken]", "", NotDefined)]
    [InlineData("[EnableRateLimiting(\"fixed\")]", "", NotDefined)]
    [InlineData("// [Authorize]\n", "", NotDefined)]
    public void Controller_attributes(string onClass, string onMethod, EndpointAccess expected)
    {
        var app = Controllers($$"""
            {{onClass}} [Route("x")] public class BooksController : ControllerBase { {{onMethod}} [HttpGet] public string All() => ""; }
            public static class Roles { public const string Admin = "admin"; }
            public static class Policies { public const string Books = "books"; public const string Loose = "lo" + "ose"; }
            public class AdminOnlyAttribute : AuthorizeAttribute { public AdminOnlyAttribute() { Roles = "admin"; } }
            public class PermissionAttribute : AuthorizeAttribute { public PermissionAttribute(string p) { Policy = "permission:" + p; } }
            public class ApiKeyAttribute : Attribute, IAuthorizationFilter { public void OnAuthorization(AuthorizationFilterContext c) { } }
            public class TimedAttribute : ActionFilterAttribute { }
            """, setup: "builder.Services.AddAuthorization(o => { o.AddPolicy(\"books\", p => p.RequireClaim(\"b\")); o.AddPolicy(\"loose\", p => p.RequireAssertion(_ => true)); });");
        Assert.Equal(expected, One(app, "/x").Access);
    }

    [Theory]
    [InlineData("public class ShopController : ControllerBase { }", NotDefined)]
    [InlineData("[Authorize] public class ShopController : ControllerBase { }", Protected)]
    [InlineData("[Authorize] public class ShopController<T> : ControllerBase { } public class ShopController : ControllerBase { }", NotDefined)]
    [InlineData("namespace A { [Authorize] public class ShopController : ControllerBase { } } namespace B { public class ShopController : ControllerBase { } }", Unknown)]
    [InlineData("", Unknown)]
    public void Attributes_of_the_base_class_count(string baseClass, EndpointAccess expected) =>
        Assert.Equal(expected, One(Controllers(baseClass + " [Route(\"x\")] public class BooksController : ShopController { [HttpGet] public string All() => \"\"; }"), "/x").Access);

    [Theory]
    [InlineData("app.MapControllers().RequireAuthorization();", "", Protected)]
    [InlineData("app.MapControllers().AllowAnonymous();", "", Anonymous)]
    [InlineData("if (app.Environment.IsDevelopment()) app.MapControllers().AllowAnonymous(); else app.MapControllers();", "", null)]
    [InlineData("", "", Unknown)]
    [InlineData("app.MapControllers();", "builder.Services.AddControllers(o => o.Filters.Add(new AuthorizeFilter()));", Protected)]
    [InlineData("app.MapControllers();", "builder.Services.AddControllers(o => { var p = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(); o.Filters.Add(new AuthorizeFilter(p)); });", Protected)]
    [InlineData("app.MapControllers();", "builder.Services.AddControllers(o => { if (args.Length > 0) o.Filters.Add(new AuthorizeFilter()); });", Unknown)]
    [InlineData("app.MapControllers();", "builder.Services.AddControllers(o => o.Filters.Add<TokenFilter>());", Unknown)]
    [InlineData("app.MapControllers();", "builder.Services.AddControllers(o => o.Filters.Add<ErrorFilter>());", NotDefined)]
    public void What_covers_every_controller(string map, string setup, EndpointAccess? expected)
    {
        var found = Controllers("[Route(\"x\")] public class BooksController : ControllerBase { [HttpGet] public string All() => \"\"; }", map, setup).Endpoints;
        if (expected is null)
        {
            Assert.Equal([Anonymous, NotDefined], found.Select(e => e.Access).OrderDescending());
            Assert.All(found, e => Assert.StartsWith("Only mapped when", e.Notes[0], StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(expected, Assert.Single(found).Access);
        }
    }

    [Fact]
    public void Controllers_of_a_referenced_project_are_listed_once_with_the_app()
    {
        _temp.Write("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup></Project>""");
        _temp.Write("Lib/Packages/LibController.cs", "[Route(\"lib\")] public class LibController : ControllerBase { [HttpGet] public string All() => \"\"; }");
        _temp.Write("Shop.Tests/Shop.Tests.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><PackageReference Include="xunit" /><ProjectReference Include="../Shop/Shop.csproj" /></ItemGroup></Project>""");
        _temp.Write("Shop.Tests/Program.cs", "WebApplication.CreateBuilder().Build().MapGet(\"/test\", () => 1);");
        var app = Scan(Start + "var app = builder.Build(); app.MapControllers();",
            ("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup></Project>"""));
        Assert.Equal(["GET /lib NotDefined"], List(app));
    }

    // ------------------------------------------------------------ hubs, gRPC, Razor Pages

    [Fact]
    public void Hubs_and_grpc_services()
    {
        var app = Scan(Start + "var app = builder.Build(); app.MapHub<ChatHub>(\"/chat\"); app.MapHub<OpenHub>(\"/open\"); app.MapGrpcService<BookService>();",
            ("Shop/Hubs.cs", """
            [Authorize] public class ChatHub : Hub { }
            public class OpenHub : Hub<IClient> { }
            [Authorize] public class BookService : Books.BooksBase { public override Task<Reply> Get(Request r) => null; [AllowAnonymous] public override Task<Reply> Ping(Request r) => null; }
            """));
        Assert.Equal(["/chat Protected", "/open NotDefined", "POST (gRPC) BookService/Get Protected", "POST (gRPC) BookService/Ping Anonymous"],
            List(app).Select(l => l.Replace("/(gRPC)", "(gRPC)", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Razor_pages()
    {
        var app = Scan(Start + """
            builder.Services.AddRazorPages(o =>
            {
                o.Conventions.AuthorizeFolder("/Admin");
                o.Conventions.AllowAnonymousToPage("/Admin/Login");
            });
            var app = builder.Build();
            app.MapRazorPages();
            """,
            ("Shop/Pages/Index.cshtml", "@page\n@model IndexModel"),
            ("Shop/Pages/Index.cshtml.cs", "public class IndexModel : PageModel { [Authorize] public void OnGet() { } }"),
            ("Shop/Pages/Books/Edit.cshtml", "@page \"{id:int}\"\n@attribute [Authorize]"),
            ("Shop/Pages/Admin/Index.cshtml", "@page"),
            ("Shop/Pages/Admin/Login.cshtml", "@page"),
            ("Shop/Pages/Administrators.cshtml", "@page \"/people\""),
            ("Shop/Pages/Shared/Safe/_ViewImports.cshtml", "@attribute [Authorize]\n<p>[x]</p>"),
            ("Shop/Pages/Shared/Safe/Deep/Page.cshtml", "@page"),
            ("Shop/Pages/_Layout.cshtml", "<html></html>"),
            ("Shop/Views/Home/Index.cshtml", "<p></p>"));
        Assert.Equal(["/ NotDefined", "/Admin Protected", "/Admin/Login Anonymous", "/Books/Edit/{id:int} Protected", "/Shared/Safe/Deep/Page Protected", "/people NotDefined"], List(app));
        Assert.Contains("no effect", One(app, "/").Notes[0], StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ Blazor

    private const string BlazorStart = "using Shop.Components;\n" + Start;
    private const string CheckedRouter = "<Router AppAssembly=\"typeof(Program).Assembly\"><Found><AuthorizeRouteView RouteData=\"r\" /></Found></Router>";
    private const string PlainRouter = "<Router AppAssembly=\"typeof(Program).Assembly\"><Found><RouteView RouteData=\"r\" /></Found></Router>";

    private EndpointApp Blazor(string routes, string app = "<Routes />", string map = "app.MapRazorComponents<App>().AddInteractiveServerRenderMode();", string setup = "") =>
        Scan(BlazorStart + setup + "\nvar app = builder.Build();\n" + map,
            ("Shop/Components/App.razor", app), ("Shop/Components/Routes.razor", routes),
            ("Shop/Components/Pages/Home.razor", "@page \"/\"\n@page \"/home\"\n@* @attribute [Authorize] *@\n<AuthorizeView>hi</AuthorizeView>"),
            ("Shop/Components/Pages/Books.razor", "@page \"/books\"\n@attribute [StreamRendering]\n@attribute [Authorize(Roles = \"a[d]min\")]\n\n<PageTitle>Books' shelf</PageTitle>"),
            ("Shop/Components/Pages/Orders.razor", "@page \"/orders\""),
            ("Shop/Components/Pages/Orders.razor.cs", "namespace Shop.Components.Pages; [Authorize] public partial class Orders { }"),
            ("Shop/Components/Pages/Admin/_Imports.razor", "@attribute [Authorize]"),
            ("Shop/Components/Pages/Admin/Users.razor", "@page \"/admin/users\""),
            ("Shop/Components/Pages/Admin/Login.razor", "@page \"/admin/login\"\n@attribute [AllowAnonymous]"));

    [Fact]
    public void Blazor_pages()
    {
        var app = Blazor(CheckedRouter);
        Assert.Equal(["/ NotDefined", "/admin/login Anonymous", "/admin/users Protected", "/books Protected", "/home NotDefined", "/orders Protected"], List(app));
        Assert.Contains("AuthorizeView", One(app, "/").Notes[0], StringComparison.Ordinal);
        Assert.Equal(1, One(app, "/").Line);
    }

    [Fact]
    public void An_interactive_router_without_authorize_route_view_is_not_enough()
    {
        // Static router: every page goes through the server, that checks it.
        Assert.Equal(Protected, One(Blazor(PlainRouter), "/books").Access);
        Assert.Equal(Unknown, One(Blazor(PlainRouter, "<Routes @rendermode=\"InteractiveServer\" />"), "/books").Access);
        Assert.Equal(Protected, One(Blazor(CheckedRouter, "<Routes @rendermode=\"InteractiveServer\" />"), "/books").Access);
        // Asked of the endpoints only: the router doesn't know, and there is an open page to come from.
        Assert.Equal(Unknown, One(Blazor(CheckedRouter, "<Routes @rendermode=\"InteractiveServer\" />",
            "app.MapRazorComponents<App>().AddInteractiveServerRenderMode().RequireAuthorization();"), "/home").Access);
    }

    [Fact]
    public void Blazor_server_before_net_8_only_has_its_router()
    {
        const string Map = "app.MapBlazorHub(); app.MapFallbackToPage(\"/_Host\");";
        Assert.Equal(Protected, One(Blazor(CheckedRouter, map: Map), "/books").Access);
        Assert.Equal(NotDefined, One(Blazor(CheckedRouter, map: Map), "/home").Access);
        Assert.Equal(NotDefined, One(Blazor(PlainRouter, map: Map), "/books").Access);
        Assert.Equal(Protected, One(Blazor(CheckedRouter, map: Map, setup: "builder.Services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);"), "/home").Access);
    }

    [Fact]
    public void Blazor_in_the_browser_is_never_protected()
    {
        _temp.Write("Client/Client.csproj", """<Project Sdk="Microsoft.NET.Sdk.BlazorWebAssembly"></Project>""");
        _temp.Write("Client/Program.cs", "var builder = WebAssemblyHostBuilder.CreateDefault(args); await builder.Build().RunAsync();");
        _temp.Write("Client/App.razor", CheckedRouter);
        _temp.Write("Client/Pages/Safe.razor", "@page \"/safe\"\n@attribute [Authorize]");
        _temp.Write("Client/Pages/Free.razor", "@page \"/free\"");
        var alone = Assert.Single(EndpointMap.Scan(_temp.Root, TestContext.Current.CancellationToken).Apps);
        Assert.Equal(["/free NotDefined", "/safe BrowserOnly"], List(alone));

        // With a server that knows its pages, the server checks them.
        var project = ("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><ProjectReference Include="../Client/Client.csproj" /></ItemGroup></Project>""");
        var known = Scan(Start + "var app = builder.Build(); app.MapRazorComponents<Root>().AddAdditionalAssemblies(typeof(Client._Imports).Assembly);", project, ("Shop/Root.razor", "<p />"));
        Assert.Equal(["/free NotDefined", "/safe Protected"], List(known));
        var unknown = Scan(Start + "var app = builder.Build(); app.MapRazorComponents<Root>().AddAdditionalAssemblies(Pages.All);", project);
        Assert.Equal(Unknown, One(unknown, "/safe").Access);
        var forgotten = Scan(Start + "var app = builder.Build(); app.MapRazorComponents<Root>();", project);
        Assert.Equal(BrowserOnly, One(forgotten, "/safe").Access);
    }

    // ------------------------------------------------------------ what couldn't be read, and the tool

    [Fact]
    public void What_was_not_read_is_said()
    {
        _temp.Write("Old/Old.csproj", """<Project ToolsVersion="15.0"><ItemGroup><Reference Include="System.Web.Mvc" /></ItemGroup></Project>""");
        _temp.Write("Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><PackageReference Include="FastEndpoints" Version="6.0.0" /><ProjectReference Include="../Gone/Gone.csproj" /></ItemGroup></Project>""");
        _temp.Write("Shop/Program.cs", Start + "var app = builder.Build();\n#if DEBUG\napp.MapGet(\"/debug\", () => 1);\n#endif\napp.UseMiddleware<ApiKeyMiddleware>();\napp.MapGet(\"/x\", () => 1);");
        _temp.Write("Shop/Broken.cs", "public class BrokenController { public void (( }");
        var scan = EndpointMap.Scan(_temp.Root, TestContext.Current.CancellationToken);

        Assert.Equal("Old.csproj", Path.GetFileName(Assert.Single(scan.LegacyProjects)));
        var app = Assert.Single(scan.Apps);
        Assert.DoesNotContain(app.Endpoints, e => e.Route == "/debug");
        foreach (var part in (string[])["FastEndpoints", "Gone.csproj", "#if", "ApiKeyMiddleware", "Broken.cs"])
        {
            Assert.Contains(app.Notices, n => n.Contains(part, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task The_tool_lists_what_needs_a_look_first()
    {
        Scan(Start + """
            var app = builder.Build();
            app.MapGet("/a", () => 1).RequireAuthorization();
            app.MapGet("/b", () => 1).AllowAnonymous();
            app.MapGet("/c", () => 1).RequireAuthorization("nowhere");
            app.MapGet("/d,e", () => 1);
            """);
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new EndpointMapViewModel(host, new GitRunner(), () => []);
        await vm.StartAsync();

        Assert.Equal(["/d,e", "/c", "/b", "/a"], vm.Endpoints.Select(e => e.Route));
        Assert.StartsWith("4 endpoints in 1 app · 1 with no authorization defined · 1 that", vm.Summary, StringComparison.Ordinal);
        await vm.CopyCsvCommand.ExecuteAsync(null);
        Assert.Contains("Shop,Minimal API,GET,\"/d,e\",Not defined,", await host.Clipboard.GetTextAsync(), StringComparison.Ordinal);

        vm.ToggleAccessCommand.Execute(vm.Chips.Single(c => c.Access == Protected));
        Assert.Equal("/a", Assert.Single(vm.Endpoints).Route);
        vm.FilterText = "nowhere";
        Assert.Empty(vm.Endpoints);
    }
}
