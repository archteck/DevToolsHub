using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>How much of the code something asks for, lightest first.</summary>
public enum MigrationLevel
{
    /// <summary>Project and configuration files take another format; the code stays.</summary>
    Convert,

    /// <summary>The code changes, but there is a direct replacement.</summary>
    Change,

    /// <summary>Modern .NET has nothing like it: that part is designed again.</summary>
    Rewrite,
}

/// <summary>Something of .NET Framework that modern .NET doesn't have, or has in another way. One match is enough to show it.</summary>
public sealed record MigrationNote(MigrationLevel Level, string Title, string Advice, string Url)
{
    /// <summary>Assembly names in Reference items (a prefix when it ends in *).</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>Package IDs (a prefix when it ends in *).</summary>
    public IReadOnlyList<string> Packages { get; init; } = [];

    /// <summary>File names, or extensions when they start with a dot.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>C# or Visual Basic code.</summary>
    public Regex? Code { get; init; }

    /// <summary>What to look for in web.config and app.config.</summary>
    public Regex? Config { get; init; }

    internal static bool Matches(IReadOnlyList<string> patterns, string name) =>
        patterns.Any(p => p.EndsWith('*') ? name.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase) : name.Equals(p, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// What stands between a .NET Framework project and modern .NET, from Microsoft's porting guides (each note links to its
/// page). It covers web sites, services, libraries and data access; it isn't every API that is gone.
/// </summary>
public static partial class FrameworkMigrationNotes
{
    private const string Net = "https://learn.microsoft.com/dotnet/core/";
    private const string Asp = "https://learn.microsoft.com/aspnet/core/migration/";
    private const string Areas = Asp + "fx-to-core/areas/";
    private const string Unavailable = Net + "porting/net-framework-tech-unavailable";
    private const string Ef = "https://learn.microsoft.com/ef/efcore-and-ef6/porting/";

    public static IReadOnlyList<MigrationNote> All { get; } =
    [
        // ---------------------------------------------------------------- gone
        new(MigrationLevel.Rewrite, "Web Forms pages", "Modern .NET has no Web Forms: each page is written again in Blazor, Razor Pages or MVC. Take the logic out of the code-behind into a library first, because that part can move as it is.",
            "https://learn.microsoft.com/dotnet/architecture/blazor-for-web-forms-developers") { Files = [".aspx", ".ascx", ".master"] },
        new(MigrationLevel.Rewrite, "ASMX web services", "There is no ASMX in ASP.NET Core. Make them API endpoints when you own the callers; when the callers need SOAP, CoreWCF can answer them.",
            "https://devblogs.microsoft.com/dotnet/upgrading-a-wcf-service-to-dotnet-6/") { Files = [".asmx"], Code = WebService() },
        new(MigrationLevel.Rewrite, "Windows Workflow Foundation", "It isn't part of modern .NET. CoreWF is a community port; short workflows are often simpler as plain code.",
            Unavailable) { References = ["System.Activities*", "System.Workflow*", "System.WorkflowServices"], Files = [".xamlx"] },
        new(MigrationLevel.Rewrite, ".NET Remoting", "It is gone. Between machines use HTTP or gRPC; on the same machine, named pipes.",
            Unavailable) { References = ["System.Runtime.Remoting"], Code = Remoting() },
        new(MigrationLevel.Rewrite, "Application domains", "AppDomain.CreateDomain throws. To load plug-ins use AssemblyLoadContext; to isolate code, another process.",
            Unavailable) { Code = CreateDomain() },
        new(MigrationLevel.Rewrite, "COM+ (System.EnterpriseServices)", "It isn't part of modern .NET. For transactions, TransactionScope still exists.",
            Unavailable) { References = ["System.EnterpriseServices"], Code = EnterpriseServices() },
        new(MigrationLevel.Rewrite, "MSMQ (System.Messaging)", "Microsoft has no System.Messaging for modern .NET. Move to a queue with a current client, or look at the community ports.",
            "https://learn.microsoft.com/dotnet/api/system.messaging") { References = ["System.Messaging"], Code = Messaging() },
        new(MigrationLevel.Rewrite, "LINQ to SQL", "It isn't part of modern .NET. EF Core takes its place: it can make the classes from the database.",
            Ef + "port-database") { References = ["System.Data.Linq"], Files = [".dbml"], Code = LinqToSql() },
        new(MigrationLevel.Rewrite, "ReportViewer reports", "Microsoft's ReportViewer controls are made for .NET Framework. Ask the report server for the PDF or Excel, or pick another report library, before you move this project.",
            Net + "porting/third-party-deps") { References = ["Microsoft.ReportViewer*"], Packages = ["Microsoft.ReportingServices.ReportViewerControl*", "Microsoft.ReportViewer*"], Files = [".rdlc"] },

        // ---------------------------------------------------------------- web
        new(MigrationLevel.Change, "ASP.NET MVC", "Controllers and Razor views carry over to ASP.NET Core with other namespaces. Filters, child actions (now view components) and HTML helpers of your own need changes.",
            Asp + "mvc") { References = ["System.Web.Mvc"], Packages = ["Microsoft.AspNet.Mvc*"], Code = Mvc() },
        new(MigrationLevel.Change, "ASP.NET Web API", "ApiController becomes ControllerBase with [ApiController], and the routes and formatters of WebApiConfig move to Program.cs. JSON goes from Newtonsoft.Json to System.Text.Json: compare the answers.",
            Areas + "webapi") { References = ["System.Web.Http*"], Packages = ["Microsoft.AspNet.WebApi*"], Code = WebApi() },
        new(MigrationLevel.Change, "SignalR", "ASP.NET Core SignalR doesn't talk to the old clients: the server and every client, JavaScript included, move together.",
            "https://learn.microsoft.com/aspnet/core/signalr/version-differences") { Packages = ["Microsoft.AspNet.SignalR*"], References = ["Microsoft.AspNet.SignalR*"] },
        new(MigrationLevel.Change, "OWIN and Katana", "Startup and the middleware move to Program.cs. The sign-in packages of Microsoft.Owin.Security have ASP.NET Core versions.",
            Areas + "owin") { Packages = ["Microsoft.Owin*", "Owin"], References = ["Microsoft.Owin*", "Owin"] },
        new(MigrationLevel.Change, "HTTP modules and handlers", "They become middleware or endpoints in Program.cs.",
            Areas + "http-modules") { Files = [".ashx"], Code = ModulesAndHandlers() },
        new(MigrationLevel.Change, "Global.asax", "What it does at start-up, on errors and on each request moves to Program.cs and middleware.",
            Areas + "hosting") { Files = ["Global.asax"] },
        new(MigrationLevel.Change, "HttpContext.Current", "It doesn't exist in ASP.NET Core. Pass what the code needs as a parameter, or use IHttpContextAccessor. In a library used by the old and the new site, the System.Web adapters package keeps it working on both.",
            Areas + "http-context") { Code = CurrentContext() },
        new(MigrationLevel.Change, "Session", "ASP.NET Core session is turned on in Program.cs and only keeps strings, numbers and bytes: objects have to be serialized.",
            Areas + "session") { Code = Session() },
        new(MigrationLevel.Change, "Forms authentication and Membership", "Sign-in moves to cookie authentication, and Membership to ASP.NET Core Identity. Plan what happens to the passwords already saved.",
            Areas + "authentication") { Code = FormsAuthentication(), Config = FormsConfig() },
        new(MigrationLevel.Change, "machineKey", "ASP.NET Core protects cookies and tokens with Data Protection. To share a sign-in with the old site while both run, both need the same Data Protection keys.",
            Areas + "machine-key") { Config = MachineKey(), Code = MachineKeyCode() },
        new(MigrationLevel.Change, "The ASP.NET cache", "HttpRuntime.Cache and System.Web.Caching become IMemoryCache or IDistributedCache.",
            Areas) { Code = WebCache() },
        new(MigrationLevel.Change, "Paths from Server.MapPath and HostingEnvironment", "Use IWebHostEnvironment.ContentRootPath and Path.Combine.",
            Areas + "hosting") { Code = MapPath() },
        new(MigrationLevel.Change, "Bundles (System.Web.Optimization)", "ASP.NET Core doesn't bundle or minify: serve the files as they are, or build them with an npm tool.",
            Asp + "mvc") { References = ["System.Web.Optimization"], Packages = ["Microsoft.AspNet.Web.Optimization*"] },

        // ---------------------------------------------------------------- services and data
        new(MigrationLevel.Change, "WCF services", "CoreWCF, supported by Microsoft, runs most services over HTTP and TCP on modern .NET with the same contracts. When you own the callers, an API or gRPC is simpler to keep.",
            "https://devblogs.microsoft.com/dotnet/upgrading-a-wcf-service-to-dotnet-6/") { Files = [".svc"], Code = WcfServer(), Config = WcfServerConfig() },
        new(MigrationLevel.Change, "Calls to WCF and SOAP services", "Make the client again with dotnet-svcutil: it uses the System.ServiceModel packages. Addresses and bindings in web.config or app.config aren't read any more, so they are set in code.",
            Net + "additional-tools/dotnet-svcutil-guide") { Code = WcfClient(), Config = WcfClientConfig() },
        new(MigrationLevel.Change, "Windows service", "It becomes a worker: ServiceBase turns into a BackgroundService with AddWindowsService, and the installer class goes, because sc.exe or New-Service registers it.",
            Net + "extensions/windows-service") { Code = WindowsService(), Packages = ["Topshelf*"] },
        new(MigrationLevel.Change, "Entity Framework 6", "EF 6.5 runs on modern .NET, so it can move as it is. Going to EF Core is a job of its own: leave it for after the migration.",
            Ef) { Packages = ["EntityFramework", "EntityFramework.SqlServerCompact"], References = ["EntityFramework"] },
        new(MigrationLevel.Change, "EDMX models", "Visual Studio's designer doesn't open them in SDK-style projects, and EF Core doesn't read them: make the classes from the database.",
            Ef + "port-edmx") { Files = [".edmx"] },
        new(MigrationLevel.Change, "System.Data.SqlClient", "Use Microsoft.Data.SqlClient. It encrypts by default, so a server without a trusted certificate refuses the connection until the certificate or the connection string is changed.",
            "https://learn.microsoft.com/sql/connect/ado-net/introduction-microsoft-data-sqlclient-namespace") { Code = SqlClient(), Packages = ["System.Data.SqlClient"] },

        // ---------------------------------------------------------------- code
        new(MigrationLevel.Change, "ConfigurationManager", "Settings move to appsettings.json and IConfiguration. The System.Configuration.ConfigurationManager package lets a library compile meanwhile, but in ASP.NET Core it doesn't find web.config.",
            Net + "porting/modernize") { Code = Configuration() },
        new(MigrationLevel.Change, "BinaryFormatter", "It always throws since .NET 9. Move to System.Text.Json or another format, and plan for the data already saved.",
            "https://learn.microsoft.com/dotnet/standard/serialization/binaryformatter-migration-guide") { Code = BinaryFormatter() },
        new(MigrationLevel.Change, "JavaScriptSerializer", "It went away with System.Web: use System.Text.Json, and compare dates and property names.",
            "https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/overview") { Code = JavaScriptSerializer() },
        new(MigrationLevel.Change, "Text encodings of Windows", "It compiles and then reads files wrong: Encoding.Default is UTF-8 now, and code pages such as 1252 only work after Encoding.RegisterProvider(CodePagesEncodingProvider.Instance).",
            "https://learn.microsoft.com/dotnet/api/system.text.encoding.default") { Code = Encodings() },
        new(MigrationLevel.Change, "Thread.Abort", "It throws. Use a CancellationToken.",
            Net + "compatibility/core-libraries/5.0/thread-abort-obsolete") { Code = ThreadAbort() },

        // ---------------------------------------------------------------- formats
        new(MigrationLevel.Convert, "Code access security", "The attributes no longer protect anything: take them out.",
            Unavailable) { Code = CodeAccess() },
        new(MigrationLevel.Convert, "Windows features that are packages now", "Registry, WMI, Active Directory, drawing, performance counters and the like still work on Windows, each one from its own package.",
            Net + "porting/windows-compat-pack")
            { References = ["System.Management", "System.DirectoryServices*", "System.Drawing", "System.Runtime.Caching", "System.Speech", "System.Data.OracleClient"], Code = WindowsOnly() },
        new(MigrationLevel.Convert, "Settings in web.config", "appSettings and connectionStrings move to appsettings.json. A small web.config can stay for what IIS reads, such as rewrite rules and headers.",
            Areas) { Files = ["web.config"] },
        new(MigrationLevel.Convert, "Configuration transforms", "Web.Release.config and the like become appsettings.<Environment>.json, or variables filled in by the release.",
            Areas) { Files = ["web.*.config"] },
    ];

    [GeneratedRegex(@"[\[<]\s*WebService\s*\(|:\s*(?:System\.Web\.Services\.)?WebService\b")]
    private static partial Regex WebService();

    [GeneratedRegex(@"\bSystem\.Runtime\.Remoting\b|\bRemotingConfiguration\.")]
    private static partial Regex Remoting();

    [GeneratedRegex(@"\bAppDomain\.CreateDomain\s*\(")]
    private static partial Regex CreateDomain();

    [GeneratedRegex(@"\bSystem\.EnterpriseServices\b")]
    private static partial Regex EnterpriseServices();

    [GeneratedRegex(@"\b(?:using|Imports)\s+System\.Messaging\b|\bSystem\.Messaging\.MessageQueue\b")]
    private static partial Regex Messaging();

    [GeneratedRegex(@"\b(?:using|Imports)\s+System\.Data\.Linq\b")]
    private static partial Regex LinqToSql();

    [GeneratedRegex(@"\b(?:using|Imports)\s+System\.Web\.Mvc\b")]
    private static partial Regex Mvc();

    [GeneratedRegex(@"\b(?:using|Imports)\s+System\.Web\.Http\b")]
    private static partial Regex WebApi();

    [GeneratedRegex(@"[:,]\s*IHttp(?:Async)?(?:Module|Handler)\b|\bImplements\s+IHttp(?:Async)?(?:Module|Handler)\b")]
    private static partial Regex ModulesAndHandlers();

    [GeneratedRegex(@"\bHttpContext\.Current\b")]
    private static partial Regex CurrentContext();

    [GeneratedRegex(@"\bSession\s*\[|\bSession\(""|\bHttpSessionState(?:Base)?\b")]
    private static partial Regex Session();

    [GeneratedRegex(@"\bFormsAuthentication\b|\bMembership\.\w+\(|\bRoles\.(?:IsUserInRole|GetRolesForUser|AddUserTo\w+)\(|\bMembershipProvider\b|\bRoleProvider\b")]
    private static partial Regex FormsAuthentication();

    [GeneratedRegex(@"<authentication\s+mode\s*=\s*""Forms""|<membership\b", RegexOptions.IgnoreCase)]
    private static partial Regex FormsConfig();

    [GeneratedRegex(@"<machineKey\b", RegexOptions.IgnoreCase)]
    private static partial Regex MachineKey();

    [GeneratedRegex(@"\bMachineKey\.(?:Protect|Unprotect|Encode|Decode)\(")]
    private static partial Regex MachineKeyCode();

    [GeneratedRegex(@"\bHttpRuntime\.Cache\b|\b(?:using|Imports)\s+System\.Web\.Caching\b|\bHttpContext\.Cache\b")]
    private static partial Regex WebCache();

    [GeneratedRegex(@"\bServer\.MapPath\(|\bHostingEnvironment\.\w+|\bHttpRuntime\.AppDomainAppPath\b|\bVirtualPathUtility\.")]
    private static partial Regex MapPath();

    [GeneratedRegex(@"\bnew\s+(?:Web)?ServiceHost\s*\(|[\[<]\s*ServiceBehavior\b|\bServiceHostFactory\b", RegexOptions.IgnoreCase)]
    private static partial Regex WcfServer();

    [GeneratedRegex(@"<system\.serviceModel>(?:(?!</system\.serviceModel>)[\s\S])*?<service\s", RegexOptions.IgnoreCase)]
    private static partial Regex WcfServerConfig();

    [GeneratedRegex(@"\bClientBase\s*(?:<|\(Of\b)|\bChannelFactory\s*(?:<|\(Of\b)|\bSoapHttpClientProtocol\b")]
    private static partial Regex WcfClient();

    [GeneratedRegex(@"<system\.serviceModel>(?:(?!</system\.serviceModel>)[\s\S])*?<client>", RegexOptions.IgnoreCase)]
    private static partial Regex WcfClientConfig();

    [GeneratedRegex(@":\s*(?:System\.ServiceProcess\.)?ServiceBase\b|\bInherits\s+(?:System\.ServiceProcess\.)?ServiceBase\b|\bServiceProcessInstaller\b")]
    private static partial Regex WindowsService();

    [GeneratedRegex(@"\b(?:using|Imports)\s+System\.Data\.SqlClient\b|\bSystem\.Data\.SqlClient\.\w")]
    private static partial Regex SqlClient();

    [GeneratedRegex(@"\b(?:Web)?ConfigurationManager\.\w+")]
    private static partial Regex Configuration();

    [GeneratedRegex(@"\bnew\s+BinaryFormatter\b")]
    private static partial Regex BinaryFormatter();

    [GeneratedRegex(@"\bnew\s+JavaScriptSerializer\b")]
    private static partial Regex JavaScriptSerializer();

    [GeneratedRegex(@"\bEncoding\.Default\b|\bEncoding\.GetEncoding\s*\(\s*(?:(?:125\d|437|8[567]\d|9\d\d|28605)\s*\)|""(?:windows|iso-8859-15|ibm|cp))", RegexOptions.IgnoreCase)]
    private static partial Regex Encodings();

    [GeneratedRegex(@"\bThread\.CurrentThread\.Abort\s*\(|\b\w*[tT]hread\w*\.Abort\s*\(")]
    private static partial Regex ThreadAbort();

    [GeneratedRegex(@"\bSecurityAction\.\w+|\bAllowPartiallyTrustedCallers\b|[\[<]\s*(?:assembly:\s*)?SecurityTransparent\b")]
    private static partial Regex CodeAccess();

    [GeneratedRegex(@"\bRegistry\.(?:LocalMachine|CurrentUser|ClassesRoot|GetValue|SetValue)\b|\bnew\s+PerformanceCounter\b|\bEventLog\.(?:WriteEntry|CreateEventSource|SourceExists)\b")]
    private static partial Regex WindowsOnly();
}
