using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

internal enum ServiceLifetimeKind
{
    Singleton,
    Scoped,
    Transient,
}

/// <summary>A service of .NET or of a well-known package.</summary>
/// <param name="Methods">The calls that register it; empty when none of .NET does.</param>
internal sealed record KnownService(ServiceLifetimeKind Lifetime, IReadOnlyList<string> Methods);

/// <summary>
/// What .NET registers by itself, and what each of its Add methods brings. Taken from the service collections of
/// .NET 10: only what is certain is here, and anything else ends up as "can't tell".
/// </summary>
internal static partial class InjectionCatalog
{
    private const ServiceLifetimeKind Singleton = ServiceLifetimeKind.Singleton;
    private const ServiceLifetimeKind Scoped = ServiceLifetimeKind.Scoped;
    private const ServiceLifetimeKind Transient = ServiceLifetimeKind.Transient;

    /// <summary>In every container.</summary>
    private static readonly HashSet<string> s_container = new(StringComparer.Ordinal)
    {
        "IServiceProvider", "IServiceScopeFactory", "IServiceProviderIsService", "IServiceProviderIsKeyedService", "IKeyedServiceProvider",
    };

    /// <summary>In every app made with a host builder. Generic ones have their number of type arguments.</summary>
    private static readonly Dictionary<string, ServiceLifetimeKind> s_host = new(StringComparer.Ordinal)
    {
        ["ILogger`1"] = Singleton, ["ILoggerFactory"] = Singleton, ["IConfiguration"] = Singleton, ["IHostEnvironment"] = Singleton, ["IHostingEnvironment"] = Singleton,
        ["IHostApplicationLifetime"] = Singleton, ["IApplicationLifetime"] = Singleton, ["IHostLifetime"] = Singleton, ["IHost"] = Singleton, ["IMeterFactory"] = Singleton,
        ["HostBuilderContext"] = Singleton, ["IOptions`1"] = Singleton, ["IOptionsMonitor`1"] = Singleton, ["IOptionsMonitorCache`1"] = Singleton,
        ["IOptionsFactory`1"] = Transient, ["IOptionsSnapshot`1"] = Scoped,
    };

    private static readonly Dictionary<string, ServiceLifetimeKind> s_web = new(StringComparer.Ordinal)
    {
        ["IWebHostEnvironment"] = Singleton, ["IHttpContextFactory"] = Singleton, ["IApplicationBuilderFactory"] = Singleton, ["IMiddlewareFactory"] = Scoped,
        ["DiagnosticListener"] = Singleton, ["DiagnosticSource"] = Singleton, ["ActivitySource"] = Singleton, ["DistributedContextPropagator"] = Singleton,
        ["IServer"] = Singleton, ["LinkGenerator"] = Singleton, ["LinkParser"] = Singleton, ["EndpointDataSource"] = Singleton, ["IInlineConstraintResolver"] = Transient,
    };

    private static readonly Dictionary<string, ServiceLifetimeKind> s_browser = new(StringComparer.Ordinal)
    {
        ["ILogger`1"] = Singleton, ["ILoggerFactory"] = Singleton, ["IConfiguration"] = Singleton, ["IWebAssemblyHostEnvironment"] = Singleton, ["NavigationManager"] = Singleton,
        ["IJSRuntime"] = Singleton, ["IOptions`1"] = Singleton, ["IOptionsMonitor`1"] = Singleton, ["IOptionsSnapshot`1"] = Scoped, ["INavigationInterception"] = Singleton,
        ["PersistentComponentState"] = Scoped, ["IErrorBoundaryLogger"] = Singleton, ["IScrollToLocationHash"] = Singleton,
    };

    private static readonly string[] s_views = ["AddMvc", "AddControllersWithViews", "AddRazorPages"];
    private static readonly string[] s_mvc = [.. s_views, "AddControllers", "AddMvcCore"];
    private static readonly string[] s_components = [.. s_views, "AddRazorComponents", "AddServerSideBlazor"];
    private static readonly string[] s_circuits = ["AddServerSideBlazor", "AddInteractiveServerComponents"];
    private static readonly string[] s_signIn = ["AddIdentity", "AddDefaultIdentity", "AddIdentityApiEndpoints"];
    private static readonly string[] s_authentication = [.. s_signIn, "AddAuthentication"];
    private static readonly string[] s_authorization =
        [.. s_circuits, .. s_views, "AddControllers", "AddAuthorization", "AddAuthorizationBuilder", "AddAuthorizationCore", "AddSignalR"];
    private static readonly string[] s_protection = [.. s_authentication, .. s_components, "AddDataProtection", "AddAntiforgery", "AddSession"];
    private static readonly string[] s_httpClient = ["AddHttpClient", "ConfigureHttpClientDefaults", "AddRefitClient", "AddGrpcClient"];
    private static readonly string[] s_localization = ["AddLocalization", "AddViewLocalization", "AddMvcLocalization", "AddDataAnnotationsLocalization"];
    private static readonly string[] s_massTransit = ["AddMassTransit"];

    private static readonly Dictionary<string, KnownService> s_known = new(StringComparer.Ordinal)
    {
        ["IHttpContextAccessor"] = new(Singleton, ["AddHttpContextAccessor", .. s_signIn]),
        ["IActionContextAccessor"] = new(Singleton, []),
        ["IConfigurationRoot"] = new(Singleton, []),
        ["Lazy`1"] = new(Transient, []),
        ["Func`1"] = new(Transient, []),
        ["List`1"] = new(Transient, []),
        ["IList`1"] = new(Transient, []),
        ["ICollection`1"] = new(Transient, []),
        ["IReadOnlyList`1"] = new(Transient, []),
        ["IReadOnlyCollection`1"] = new(Transient, []),
        ["IHttpClientFactory"] = new(Singleton, s_httpClient),
        ["IHttpMessageHandlerFactory"] = new(Singleton, s_httpClient),
        ["HttpClient"] = new(Transient, s_httpClient),
        ["IMemoryCache"] = new(Singleton, ["AddMemoryCache", "AddHybridCache", "AddFeatureManagement", .. s_views]),
        ["IDistributedCache"] = new(Singleton, ["AddDistributedMemoryCache", "AddStackExchangeRedisCache", "AddDistributedSqlServerCache", .. s_views]),
        ["HybridCache"] = new(Singleton, ["AddHybridCache"]),
        ["TimeProvider"] = new(Singleton, ["AddHttpLogging", "AddHybridCache", .. s_authentication]),
        ["IAuthorizationService"] = new(Transient, s_authorization),
        ["IAuthorizationPolicyProvider"] = new(Transient, s_authorization),
        ["IAuthenticationService"] = new(Scoped, [.. s_authentication, .. s_views, "AddControllers"]),
        ["IAuthenticationSchemeProvider"] = new(Singleton, [.. s_authentication, .. s_views, "AddControllers"]),
        ["IAuthenticationHandlerProvider"] = new(Scoped, [.. s_authentication, .. s_views, "AddControllers"]),
        ["IHubContext`1"] = new(Singleton, ["AddSignalR", .. s_circuits]),
        ["IHubContext`2"] = new(Singleton, ["AddSignalR", .. s_circuits]),
        ["IDataProtectionProvider"] = new(Singleton, s_protection),
        ["IAntiforgery"] = new(Singleton, ["AddAntiforgery", .. s_views, "AddRazorComponents"]),
        ["NavigationManager"] = new(Scoped, s_components),
        ["IJSRuntime"] = new(Scoped, s_components),
        ["AuthenticationStateProvider"] = new(Scoped, s_components),
        ["PersistentComponentState"] = new(Scoped, [.. s_views, "AddRazorComponents"]),
        ["ProtectedLocalStorage"] = new(Scoped, s_circuits),
        ["ProtectedSessionStorage"] = new(Scoped, s_circuits),
        ["UserManager`1"] = new(Scoped, [.. s_signIn, "AddIdentityCore"]),
        ["IPasswordHasher`1"] = new(Scoped, [.. s_signIn, "AddIdentityCore"]),
        ["SignInManager`1"] = new(Scoped, [.. s_signIn, "AddSignInManager"]),
        ["RoleManager`1"] = new(Scoped, ["AddIdentity", "AddRoles", "AddRoleManager"]),
        ["IUserStore`1"] = new(Scoped, ["AddEntityFrameworkStores"]),
        ["IRoleStore`1"] = new(Scoped, ["AddEntityFrameworkStores"]),
        ["UrlEncoder"] = new(Singleton, [.. s_authentication, .. s_views, "AddDirectoryBrowser"]),
        ["HtmlEncoder"] = new(Singleton, [.. s_authentication, .. s_views, "AddDirectoryBrowser"]),
        ["JavaScriptEncoder"] = new(Singleton, [.. s_authentication, .. s_views, "AddDirectoryBrowser"]),
        ["IUrlHelperFactory"] = new(Singleton, s_mvc),
        ["IActionDescriptorCollectionProvider"] = new(Singleton, [.. s_mvc, "AddEndpointsApiExplorer", "AddOpenApi"]),
        ["ProblemDetailsFactory"] = new(Singleton, s_mvc),
        ["IRazorViewEngine"] = new(Singleton, s_views),
        ["ICompositeViewEngine"] = new(Singleton, s_views),
        ["ITempDataProvider"] = new(Singleton, s_views),
        ["ITempDataDictionaryFactory"] = new(Singleton, s_views),
        ["IStringLocalizer`1"] = new(Transient, s_localization),
        ["IStringLocalizerFactory"] = new(Singleton, s_localization),
        ["IProblemDetailsService"] = new(Singleton, ["AddProblemDetails"]),
        ["HealthCheckService"] = new(Singleton, ["AddHealthChecks"]),
        ["IOutputCacheStore"] = new(Singleton, ["AddOutputCache"]),
        ["IMediator"] = new(Transient, ["AddMediatR"]),
        ["ISender"] = new(Transient, ["AddMediatR"]),
        ["IPublisher"] = new(Transient, ["AddMediatR"]),
        ["IMapper"] = new(Transient, ["AddAutoMapper"]),
        ["IValidator`1"] = new(Scoped, ["AddValidatorsFromAssembly", "AddValidatorsFromAssemblies", "AddValidatorsFromAssemblyContaining"]),
        ["IPublishEndpoint"] = new(Scoped, s_massTransit),
        ["ISendEndpointProvider"] = new(Scoped, s_massTransit),
        ["IBus"] = new(Singleton, s_massTransit),
        ["ISchedulerFactory"] = new(Singleton, ["AddQuartz"]),
        ["IFeatureManagerSnapshot"] = new(Scoped, ["AddFeatureManagement"]),
        ["IDiagnosticContext"] = new(Singleton, ["AddSerilog", "UseSerilog"]),
    };

    /// <summary>Calls whose registrations are all known, or that surely register nothing an app asks for.</summary>
    private static readonly HashSet<string> s_plain = new(StringComparer.Ordinal)
    {
        "AddControllers", "AddControllersWithViews", "AddRazorPages", "AddMvc", "AddMvcCore", "AddRazorComponents", "AddInteractiveServerComponents", "AddInteractiveWebAssemblyComponents",
        "AddAuthenticationStateSerialization", "AddAuthenticationStateDeserialization", "AddIdentityCookies", "AddApplicationCookie", "AddExternalCookie", "AddDatabaseDeveloperPageExceptionFilter",
        "AddServerSideBlazor", "AddSignalR", "AddHttpContextAccessor", "AddHttpClient", "ConfigureHttpClientDefaults", "AddMemoryCache",
        "AddDistributedMemoryCache", "AddSession", "AddAuthentication", "AddCookie", "AddJwtBearer", "AddAuthorization", "AddAuthorizationBuilder", "AddAuthorizationCore",
        "AddCascadingAuthenticationState", "AddCors", "AddProblemDetails", "AddEndpointsApiExplorer", "AddResponseCaching", "AddResponseCompression", "AddOutputCache", "AddRateLimiter",
        "AddHealthChecks", "AddCheck", "AddDbContextCheck", "AddLocalization", "AddViewLocalization", "AddDataAnnotationsLocalization", "AddRequestLocalization", "AddDataProtection",
        "AddAntiforgery", "AddHttpLogging", "AddHsts", "AddHttpsRedirection", "AddRouting", "AddValidation", "AddLogging", "AddOptions", "AddOptionsWithValidateOnStart", "AddMetrics",
        "AddIdentity", "AddIdentityCore", "AddDefaultIdentity", "AddIdentityApiEndpoints", "AddRoles", "AddSignInManager", "AddEntityFrameworkStores", "AddDefaultTokenProviders",
        "AddW3CLogging", "AddDirectoryBrowser", "AddRequestTimeouts", "AddExceptionHandler", "AddHostedService", "AddHttpMessageHandler", "AddJsonOptions", "AddJsonProtocol",
        "AddXmlSerializerFormatters", "AddApplicationPart", "AddRazorRuntimeCompilation", "AddPolicy", "AddFixedWindowLimiter", "AddSlidingWindowLimiter", "AddTokenBucketLimiter",
        "AddConcurrencyLimiter", "AddDefaultPolicy", "AddRequirements", "AddScheme", "AddConsole", "AddSimpleConsole", "AddJsonConsole", "AddDebug", "AddEventLog", "AddEventSourceLogger",
        "AddFilter", "AddConfiguration", "AddJsonFile", "AddJsonStream", "AddXmlFile", "AddIniFile", "AddKeyPerFile", "AddEnvironmentVariables", "AddUserSecrets", "AddCommandLine",
        "AddInMemoryCollection", "AddWindowsService", "AddSystemd", "AddInterceptors", "AddSwaggerGen", "AddOpenApi", "AddMediatR", "AddAutoMapper", "AddSerilog", "UseSerilog",
        "AddHybridCache", "AddFeatureManagement", "AddStandardResilienceHandler", "AddValidatorsFromAssembly", "AddValidatorsFromAssemblies", "AddValidatorsFromAssemblyContaining",
        "RegisterServicesFromAssembly", "RegisterServicesFromAssemblies", "RegisterServicesFromAssemblyContaining", "AddControllersAsServices",
        "AddOpenBehavior", "AddBehavior", "AddProfile", "AddMaps", "AddSecurityDefinition", "AddSecurityRequirement", "AddServer", "AddRange", "AddTypedClient",
        "AddDocumentTransformer", "AddOperationTransformer", "AddSchemaTransformer", "AddServerHeader", "AddEndpointFilter", "AddEndpointFilterFactory", "AddAdditionalAssemblies",
        "AddInteractiveServerRenderMode", "AddInteractiveWebAssemblyRenderMode",
        "UseKestrel", "UseUrls", "UseContentRoot", "UseEnvironment", "UseIISIntegration", "UseIIS", "UseWindowsService", "UseSystemd", "UseConsoleLifetime", "UseDefaultServiceProvider",
        "UseStartup", "UseWebRoot", "UseStaticWebAssets", "UseSetting",
        "UseSqlServer", "UseSqlite", "UseNpgsql", "UseInMemoryDatabase", "UseLazyLoadingProxies", "UseQueryTrackingBehavior", "UseLoggerFactory",
    };

    /// <summary>They look for types in an assembly, but only for their own kind.</summary>
    private static readonly HashSet<string> s_ownScanners = new(StringComparer.Ordinal)
    {
        "AddMediatR", "AddAutoMapper", "AddValidatorsFromAssembly", "AddValidatorsFromAssemblies", "AddValidatorsFromAssemblyContaining", "AddFluentValidation", "AddFluentValidationAutoValidation",
        "AddApplicationPart", "AddSwaggerGen", "AddOpenApi", "AddUserSecrets", "AddMaps", "AddProfile", "AddOpenBehavior", "AddBehavior", "AddAdditionalAssemblies", "AddOpenTelemetry", "AddService",
    };

    /// <summary>They change the container for another one, which has its own ways to register.</summary>
    [GeneratedRegex("^(?:UseServiceProviderFactory|UseAutofac|UseLamar|UseDryIoc|UseUnity\\w*|UseWindsor\\w*|UseSimpleInjector|AddSimpleInjector|AddAutofac)$")]
    public static partial Regex OtherContainerPattern { get; }

    public static bool IsPlain(string method) => s_plain.Contains(method);

    public static bool IsOwnScanner(string method) => s_ownScanners.Contains(method);

    /// <summary>A name that means the type of .NET, unless the code can see one of its own.</summary>
    public static bool IsNamed(string name) => s_container.Contains(name) || s_host.ContainsKey(name) || s_web.ContainsKey(name) || s_browser.ContainsKey(name) || s_known.ContainsKey(name)
        || name is "ILogger" or "IEnumerable`1" or "DbContextOptions`1" or "IDbContextFactory`1";

    public static bool IsInContainer(string name) => s_container.Contains(name);

    /// <summary>What an app has without asking.</summary>
    public static ServiceLifetimeKind? BuiltIn(string name, bool isWeb, bool isBrowser) =>
        s_container.Contains(name) ? Singleton
        : isBrowser ? (s_browser.TryGetValue(name, out var browser) ? browser : null)
        : s_host.TryGetValue(name, out var host) ? host
        : isWeb && s_web.TryGetValue(name, out var web) ? web : null;

    public static bool IsWebOnly(string name) => s_web.ContainsKey(name);

    public static KnownService? Known(string name) => s_known.GetValueOrDefault(name);
}
