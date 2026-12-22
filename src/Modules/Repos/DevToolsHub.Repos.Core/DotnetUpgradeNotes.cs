using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>
/// A change of a .NET version that breaks or changes code, and what in a repository makes it matter:
/// a package, or a piece of code. Only the notes with a match are shown.
/// </summary>
public sealed record UpgradeNote(int Major, string Title, string Advice, string Url)
{
    /// <summary>Package IDs (a prefix when it ends in *) that bring the change in.</summary>
    public IReadOnlyList<string> Packages { get; init; } = [];

    /// <summary>Code (or appsettings) the change touches. With <see cref="Packages"/> too, both have to be there.</summary>
    public Regex? Code { get; init; }

    /// <summary>A package that already solves it.</summary>
    public string? UnlessPackage { get; init; }

    /// <summary>Only for repositories with a web project.</summary>
    public bool WebOnly { get; init; }

    /// <summary>Only for repositories with a Dockerfile.</summary>
    public bool ContainersOnly { get; init; }

    /// <summary>Looks in appsettings files instead of C#.</summary>
    public bool InSettings { get; init; }
}

/// <summary>
/// The breaking changes a repository is most likely to meet, from Microsoft's lists for .NET, ASP.NET Core and EF Core
/// (each note links to its page). Not every change is here: <see cref="OfficialLists"/> has them all. Add to it when a version ships.
/// </summary>
public static partial class DotnetUpgradeNotes
{
    private const string Net = "https://learn.microsoft.com/dotnet/core/compatibility/";
    private const string Asp = "https://learn.microsoft.com/aspnet/core/breaking-changes/";
    private const string Ef = "https://learn.microsoft.com/ef/core/what-is-new/ef-core-";

    private const string EfSqlServer = "Microsoft.EntityFrameworkCore.SqlServer";

    public static IReadOnlyList<UpgradeNote> All { get; } =
    [
        new(8, "Containers listen on port 8080", "ASP.NET Core images used port 80 before. Change the port mapping, or set ASPNETCORE_HTTP_PORTS.", Net + "containers/8.0/aspnet-port")
            { WebOnly = true, ContainersOnly = true },

        new(9, "BinaryFormatter always throws", "Move to System.Text.Json or another format before you upgrade; data already saved needs a plan.", Net + "serialization/9.0/binaryformatter-removal")
            { Code = BinaryFormatter() },
        new(9, "Migrate() throws when the model has changes without a migration", "Run dotnet ef migrations has-pending-model-changes, and add the migration that is missing.", Ef + "9.0/breaking-changes#pending-model-changes")
            { Packages = ["Microsoft.EntityFrameworkCore*"], Code = Migrate() },
        new(9, "HostBuilder checks every service in Development", "A singleton that takes a scoped service, or a service that can't be built, now stops the app at start-up in Development.", Asp + "9/hostbuilder-validation")
            { Code = HostBuilder() },
        new(9, "IHttpClientFactory uses SocketsHttpHandler", "Code that casts the primary handler to HttpClientHandler fails: set the handler yourself with ConfigurePrimaryHttpMessageHandler.", Net + "networking/9.0/default-handler")
            { Code = CastHandler() },
        new(9, "X509Certificate2 constructors are obsolete", "Loading a certificate from bytes or a file gives a warning (SYSLIB0057): use X509CertificateLoader.", Net + "cryptography/9.0/x509-certificates")
            { Code = Certificates() },

        new(10, "Cookie sign-in answers 401 and 403 to API calls", "Endpoints known to be APIs no longer redirect to the login page.", Asp + "10/cookie-authentication-api-endpoints")
            { Code = Cookies() },
        new(10, "BackgroundService runs all of ExecuteAsync in the background", "Code before the first await no longer holds back the start of the app: move it to StartAsync or the constructor if others depend on it.", Net + "extensions/10.0/backgroundservice-executeasync-task")
            { Code = Background() },
        new(10, "null in appsettings stays null", "It was read as an empty string (or skipped) before; now it reaches your options as null.", Net + "extensions/10.0/configuration-null-values-preserved")
            { Code = NullSetting(), InSettings = true },
        new(10, "WebHostBuilder, IWebHost and WebHost are obsolete", "Move to WebApplication.CreateBuilder or HostBuilder.", Asp + "10/webhostbuilder-deprecated")
            { Code = WebHost() },
        new(10, "WithOpenApi is deprecated", "Take the call out, or use AddOpenApiOperationTransformer.", Asp + "10/withopenapi-deprecated")
            { Code = WithOpenApi() },
        new(10, "IActionContextAccessor is obsolete", "Use IHttpContextAccessor and the endpoint's metadata.", Asp + "10/iactioncontextaccessor-obsolete")
            { Code = ActionContext() },
        new(10, "ForwardedHeadersOptions.KnownNetworks is obsolete", "Use KnownIPNetworks, with System.Net.IPNetwork.", Asp + "10/ipnetwork-knownnetworks-obsolete")
            { Code = KnownNetworks() },
        new(10, "Razor runtime compilation is obsolete", "Hot Reload takes its place in development.", Asp + "10/razor-runtime-compilation-obsolete")
            { Packages = ["Microsoft.AspNetCore.Mvc.Razor.RuntimeCompilation"] },
        new(10, "Packages that .NET already has give a warning (NU1510)", "Take these references out: the framework brings them. The build fails if warnings are errors.", Net + "sdk/10.0/nu1510-pruned-references")
            { Packages = ["System.Text.Json", "System.Text.Encodings.Web", "System.Memory", "System.Net.Http", "System.Collections.Immutable", "System.Net.Http.Json", "System.Threading.Channels", "System.IO.Pipelines", "System.Diagnostics.DiagnosticSource"] },
        new(10, "System.Linq.Async clashes with .NET", "AsyncEnumerable is part of .NET now, so calls become ambiguous: remove System.Linq.Async.", Net + "core-libraries/10.0/asyncenumerable")
            { Packages = ["System.Linq.Async"] },
        new(10, "Lists in EF Core queries become one parameter each", "Contains() over a list no longer sends one JSON parameter: look at the plans of the queries with long lists.", Ef + "10.0/breaking-changes#parameterized-collections")
            { Packages = [EfSqlServer] },
        new(10, "The default images are Ubuntu, and Debian ones are gone", "apt packages in your Dockerfile may have other names.", Net + "containers/10.0/default-images-use-ubuntu")
            { ContainersOnly = true },

        new(11, "EF Core assumes SQL Server 2022", "Its SQL is for compatibility level 160. With an older server, set UseCompatibilityLevel(150), 140 or the one your database has.", Ef + "11.0/breaking-changes#sqlserver-compatibility-level-160")
            { Packages = [EfSqlServer] },
        new(11, "Signing in to SQL Server with Microsoft Entra needs another package", "Microsoft.Data.SqlClient 7 moved it out: it matters if a connection string says Authentication=Active Directory...", Asp + "11/sqlclient-azure-extensions-required")
            { Packages = [EfSqlServer, "Microsoft.Data.SqlClient"] },
        new(11, "Migrate() throws when it finds no migrations", "Usually the migrations are in another project: check MigrationsAssembly.", Ef + "11.0/breaking-changes#migrations-not-found")
            { Packages = ["Microsoft.EntityFrameworkCore*"], Code = Migrate() },
        new(11, "The EF Core tools no longer bring the Design package", "Add Microsoft.EntityFrameworkCore.Design to the project the tools run on.", Ef + "11.0/breaking-changes#ef-tools-no-design-dep")
            { Packages = ["Microsoft.EntityFrameworkCore.Tools"], UnlessPackage = "Microsoft.EntityFrameworkCore.Design" },
        new(11, "A BackgroundService that fails makes the app exit with an error", "RunAsync now throws, so the service manager sees a failure (and may restart the app).", Net + "extensions/11/ihost-runasync-stopasync-throw-backgroundservice-failure")
            { Code = Background() },
        new(11, "MVC compatibility options are gone", "Take SetCompatibilityVersion out: it did nothing since .NET Core 3.0.", Asp + "11/mvc-compatibility-options-removed")
            { Code = Compatibility() },
        new(11, "ConcurrencyLimiter middleware is gone", "Use the rate limiting middleware (AddRateLimiter).", Asp + "11/concurrencylimiter-removed")
            { Code = ConcurrencyLimiter() },
        new(11, "Microsoft.OpenApi 3, and OpenAPI 3.2 documents", "Transformers may need changes, and tools that read your document may not know 3.2: set OpenApiVersion if so.", Asp + "11/microsoft-openapi-3x")
            { Code = OpenApi() },
        new(11, "The test SDK no longer brings Newtonsoft.Json", "Test projects that use it need their own reference to the package.", Net + "sdk/11/vstest-removes-newtonsoft-json")
            { Packages = ["Microsoft.NET.Test.Sdk"], Code = Newtonsoft(), UnlessPackage = "Newtonsoft.Json" },
    ];

    /// <summary>Microsoft's complete lists for a version.</summary>
    public static IReadOnlyList<(string Title, string Url)> OfficialLists(int major) =>
    [
        ($".NET {major}", Net + (major >= 10 ? $"{major}" : $"{major}.0")),
        ($"ASP.NET Core {major}", $"{Asp}{major}/overview"),
        ($"EF Core {major}", $"{Ef}{major}.0/breaking-changes"),
    ];

    [GeneratedRegex(@"\bBinaryFormatter\b")]
    private static partial Regex BinaryFormatter();

    [GeneratedRegex(@"\.Database\.Migrate(Async)?\(")]
    private static partial Regex Migrate();

    [GeneratedRegex(@"\bHost\.CreateDefaultBuilder\(|\bnew HostBuilder\(")]
    private static partial Regex HostBuilder();

    [GeneratedRegex(@"\bas HttpClientHandler\b|\(HttpClientHandler\)")]
    private static partial Regex CastHandler();

    [GeneratedRegex(@"\bnew X509Certificate2?\([^)]")]
    private static partial Regex Certificates();

    [GeneratedRegex(@"\.AddCookie\(|\.ConfigureApplicationCookie\(")]
    private static partial Regex Cookies();

    [GeneratedRegex(@":\s*BackgroundService\b")]
    private static partial Regex Background();

    [GeneratedRegex(@""":\s*null\b")]
    private static partial Regex NullSetting();

    [GeneratedRegex(@"\bWebHostBuilder\b|\bIWebHost\b|\bWebHost\.CreateDefaultBuilder\b")]
    private static partial Regex WebHost();

    [GeneratedRegex(@"\.WithOpenApi\(")]
    private static partial Regex WithOpenApi();

    [GeneratedRegex(@"\bI?ActionContextAccessor\b")]
    private static partial Regex ActionContext();

    [GeneratedRegex(@"\bKnownNetworks\b")]
    private static partial Regex KnownNetworks();

    [GeneratedRegex(@"\bSetCompatibilityVersion\(")]
    private static partial Regex Compatibility();

    [GeneratedRegex(@"\bUseConcurrencyLimiter\(")]
    private static partial Regex ConcurrencyLimiter();

    [GeneratedRegex(@"\.AddOpenApi\(|\busing Microsoft\.OpenApi\b")]
    private static partial Regex OpenApi();

    [GeneratedRegex(@"\busing Newtonsoft\.Json\b")]
    private static partial Regex Newtonsoft();
}
