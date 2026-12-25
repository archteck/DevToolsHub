using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.Packages.Core.Services;

/// <summary>
/// The packages that are part of .NET itself. From .NET 10 on, a restore leaves them out when another package asks for one that
/// isn't newer than what .NET has. The lists are the ones that come with the SDK, in PackageOverrides.txt.
/// </summary>
internal static class FrameworkPackages
{
    private const int FirstToLeaveOut = 10;

    /// <summary>With the version of .NET.</summary>
    private const string Current = """
        System.Collections.Immutable System.Diagnostics.DiagnosticSource System.Formats.Asn1 System.Formats.Tar System.IO.Pipelines System.Linq.AsyncEnumerable System.Net.Http.Json System.Net.ServerSentEvents
        System.Reflection.Metadata System.Text.Encoding.CodePages System.Text.Encodings.Web System.Text.Json System.Threading.AccessControl System.Threading.Channels System.Threading.Tasks.Dataflow
        """;

    /// <summary>With a version that no longer changes.</summary>
    private const string Old = """
        Microsoft.CSharp|4.7.0 Microsoft.VisualBasic|10.4.0 Microsoft.Win32.Primitives|4.3.0 Microsoft.Win32.Registry|5.0.0 System.AppContext|4.3.0 System.Buffers|5.0.0 System.Collections|4.3.0
        System.Collections.Concurrent|4.3.0 System.Collections.NonGeneric|4.3.0 System.Collections.Specialized|4.3.0 System.ComponentModel|4.3.0 System.ComponentModel.Annotations|4.3.0
        System.ComponentModel.EventBasedAsync|4.3.0 System.ComponentModel.Primitives|4.3.0 System.ComponentModel.TypeConverter|4.3.0 System.Console|4.3.1 System.Data.Common|4.3.0
        System.Data.DataSetExtensions|4.4.0 System.Diagnostics.Contracts|4.3.0 System.Diagnostics.Debug|4.3.0 System.Diagnostics.FileVersionInfo|4.3.0 System.Diagnostics.Process|4.3.0
        System.Diagnostics.StackTrace|4.3.0 System.Diagnostics.TextWriterTraceListener|4.3.0 System.Diagnostics.Tools|4.3.0 System.Diagnostics.TraceSource|4.3.0 System.Diagnostics.Tracing|4.3.0
        System.Drawing.Primitives|4.3.0 System.Dynamic.Runtime|4.3.0 System.Globalization|4.3.0 System.Globalization.Calendars|4.3.0 System.Globalization.Extensions|4.3.0 System.IO|4.3.0
        System.IO.Compression|4.3.0 System.IO.Compression.ZipFile|4.3.0 System.IO.FileSystem|4.3.0 System.IO.FileSystem.AccessControl|4.4.0 System.IO.FileSystem.DriveInfo|4.3.1
        System.IO.FileSystem.Primitives|4.3.0 System.IO.FileSystem.Watcher|4.3.0 System.IO.IsolatedStorage|4.3.0 System.IO.MemoryMappedFiles|4.3.0 System.IO.Pipes|4.3.0 System.IO.Pipes.AccessControl|5.0.0
        System.IO.UnmanagedMemoryStream|4.3.0 System.Linq|4.3.0 System.Linq.Expressions|4.3.0 System.Linq.Parallel|4.3.0 System.Linq.Queryable|4.3.0 System.Memory|5.0.0 System.Net.Http|4.3.4
        System.Net.NameResolution|4.3.0 System.Net.NetworkInformation|4.3.0 System.Net.Ping|4.3.0 System.Net.Primitives|4.3.1 System.Net.Requests|4.3.0 System.Net.Security|4.3.2 System.Net.Sockets|4.3.0
        System.Net.WebHeaderCollection|4.3.0 System.Net.WebSockets|4.3.0 System.Net.WebSockets.Client|4.3.2 System.Numerics.Vectors|5.0.0 System.ObjectModel|4.3.0
        System.Private.DataContractSerialization|4.3.0 System.Private.Uri|4.3.2 System.Reflection|4.3.0 System.Reflection.DispatchProxy|6.0.0 System.Reflection.Emit|4.7.0
        System.Reflection.Emit.ILGeneration|4.7.0 System.Reflection.Emit.Lightweight|4.7.0 System.Reflection.Extensions|4.3.0 System.Reflection.Primitives|4.3.0 System.Reflection.TypeExtensions|4.3.0
        System.Resources.Reader|4.3.0 System.Resources.ResourceManager|4.3.0 System.Resources.Writer|4.3.0 System.Runtime|4.3.1 System.Runtime.CompilerServices.Unsafe|7.0.0
        System.Runtime.CompilerServices.VisualC|4.3.0 System.Runtime.Extensions|4.3.1 System.Runtime.Handles|4.3.0 System.Runtime.InteropServices|4.3.0 System.Runtime.InteropServices.RuntimeInformation|4.3.0
        System.Runtime.Loader|4.3.0 System.Runtime.Numerics|4.3.0 System.Runtime.Serialization.Formatters|4.3.0 System.Runtime.Serialization.Json|4.3.0 System.Runtime.Serialization.Primitives|4.3.0
        System.Runtime.Serialization.Xml|4.3.0 System.Security.AccessControl|6.0.1 System.Security.Claims|4.3.0 System.Security.Cryptography.Algorithms|4.3.1 System.Security.Cryptography.Cng|5.0.0
        System.Security.Cryptography.Csp|4.3.0 System.Security.Cryptography.Encoding|4.3.0 System.Security.Cryptography.OpenSsl|5.0.0 System.Security.Cryptography.Primitives|4.3.0
        System.Security.Cryptography.X509Certificates|4.3.2 System.Security.Principal|4.3.0 System.Security.Principal.Windows|5.0.0 System.Security.SecureString|4.3.0 System.Text.Encoding|4.3.0
        System.Text.Encoding.Extensions|4.3.0 System.Text.RegularExpressions|4.3.1 System.Threading|4.3.0 System.Threading.Overlapped|4.3.0 System.Threading.Tasks|4.3.0 System.Threading.Tasks.Extensions|5.0.0
        System.Threading.Tasks.Parallel|4.3.0 System.Threading.Thread|4.3.0 System.Threading.ThreadPool|4.3.0 System.Threading.Timer|4.3.0 System.ValueTuple|4.5.0 System.Xml.ReaderWriter|4.3.1
        System.Xml.XDocument|4.3.0 System.Xml.XPath|4.3.0 System.Xml.XPath.XDocument|5.0.0 System.Xml.XmlDocument|4.3.0 System.Xml.XmlSerializer|4.3.0
        """;

    /// <summary>Only in web projects, with the first version of that .NET.</summary>
    private const string Web = """
        Microsoft.AspNetCore Microsoft.AspNetCore.Antiforgery Microsoft.AspNetCore.App Microsoft.AspNetCore.Authentication Microsoft.AspNetCore.Authentication.Abstractions
        Microsoft.AspNetCore.Authentication.BearerToken Microsoft.AspNetCore.Authentication.Cookies Microsoft.AspNetCore.Authentication.Core Microsoft.AspNetCore.Authentication.OAuth
        Microsoft.AspNetCore.Authorization Microsoft.AspNetCore.Authorization.Policy Microsoft.AspNetCore.Components Microsoft.AspNetCore.Components.Authorization Microsoft.AspNetCore.Components.Endpoints
        Microsoft.AspNetCore.Components.Forms Microsoft.AspNetCore.Components.Server Microsoft.AspNetCore.Components.Web Microsoft.AspNetCore.Connections.Abstractions Microsoft.AspNetCore.CookiePolicy
        Microsoft.AspNetCore.Cors Microsoft.AspNetCore.Cryptography.Internal Microsoft.AspNetCore.Cryptography.KeyDerivation Microsoft.AspNetCore.DataProtection
        Microsoft.AspNetCore.DataProtection.Abstractions Microsoft.AspNetCore.DataProtection.Extensions Microsoft.AspNetCore.Diagnostics Microsoft.AspNetCore.Diagnostics.Abstractions
        Microsoft.AspNetCore.Diagnostics.HealthChecks Microsoft.AspNetCore.HostFiltering Microsoft.AspNetCore.Hosting Microsoft.AspNetCore.Hosting.Abstractions Microsoft.AspNetCore.Hosting.Server.Abstractions
        Microsoft.AspNetCore.Html.Abstractions Microsoft.AspNetCore.Http Microsoft.AspNetCore.Http.Abstractions Microsoft.AspNetCore.Http.Connections Microsoft.AspNetCore.Http.Connections.Common
        Microsoft.AspNetCore.Http.Extensions Microsoft.AspNetCore.Http.Features Microsoft.AspNetCore.Http.Results Microsoft.AspNetCore.HttpLogging Microsoft.AspNetCore.HttpOverrides
        Microsoft.AspNetCore.HttpsPolicy Microsoft.AspNetCore.Identity Microsoft.AspNetCore.Localization Microsoft.AspNetCore.Localization.Routing Microsoft.AspNetCore.Metadata Microsoft.AspNetCore.Mvc
        Microsoft.AspNetCore.Mvc.Abstractions Microsoft.AspNetCore.Mvc.ApiExplorer Microsoft.AspNetCore.Mvc.Core Microsoft.AspNetCore.Mvc.Cors Microsoft.AspNetCore.Mvc.DataAnnotations
        Microsoft.AspNetCore.Mvc.Formatters.Json Microsoft.AspNetCore.Mvc.Formatters.Xml Microsoft.AspNetCore.Mvc.Localization Microsoft.AspNetCore.Mvc.Razor Microsoft.AspNetCore.Mvc.RazorPages
        Microsoft.AspNetCore.Mvc.TagHelpers Microsoft.AspNetCore.Mvc.ViewFeatures Microsoft.AspNetCore.OutputCaching Microsoft.AspNetCore.RateLimiting Microsoft.AspNetCore.Razor
        Microsoft.AspNetCore.Razor.Runtime Microsoft.AspNetCore.RequestDecompression Microsoft.AspNetCore.ResponseCaching Microsoft.AspNetCore.ResponseCaching.Abstractions
        Microsoft.AspNetCore.ResponseCompression Microsoft.AspNetCore.Rewrite Microsoft.AspNetCore.Routing Microsoft.AspNetCore.Routing.Abstractions Microsoft.AspNetCore.Server.HttpSys
        Microsoft.AspNetCore.Server.IIS Microsoft.AspNetCore.Server.IISIntegration Microsoft.AspNetCore.Server.Kestrel Microsoft.AspNetCore.Server.Kestrel.Core
        Microsoft.AspNetCore.Server.Kestrel.Transport.NamedPipes Microsoft.AspNetCore.Server.Kestrel.Transport.Quic Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets Microsoft.AspNetCore.Session
        Microsoft.AspNetCore.SignalR Microsoft.AspNetCore.SignalR.Common Microsoft.AspNetCore.SignalR.Core Microsoft.AspNetCore.SignalR.Protocols.Json Microsoft.AspNetCore.StaticAssets
        Microsoft.AspNetCore.StaticFiles Microsoft.AspNetCore.WebSockets Microsoft.AspNetCore.WebUtilities Microsoft.Extensions.Caching.Abstractions Microsoft.Extensions.Caching.Memory
        Microsoft.Extensions.Configuration Microsoft.Extensions.Configuration.Abstractions Microsoft.Extensions.Configuration.Binder Microsoft.Extensions.Configuration.CommandLine
        Microsoft.Extensions.Configuration.EnvironmentVariables Microsoft.Extensions.Configuration.FileExtensions Microsoft.Extensions.Configuration.Ini Microsoft.Extensions.Configuration.Json
        Microsoft.Extensions.Configuration.KeyPerFile Microsoft.Extensions.Configuration.UserSecrets Microsoft.Extensions.Configuration.Xml Microsoft.Extensions.DependencyInjection
        Microsoft.Extensions.DependencyInjection.Abstractions Microsoft.Extensions.Diagnostics Microsoft.Extensions.Diagnostics.Abstractions Microsoft.Extensions.Diagnostics.HealthChecks
        Microsoft.Extensions.Diagnostics.HealthChecks.Abstractions Microsoft.Extensions.Features Microsoft.Extensions.FileProviders.Abstractions Microsoft.Extensions.FileProviders.Composite
        Microsoft.Extensions.FileProviders.Physical Microsoft.Extensions.FileSystemGlobbing Microsoft.Extensions.Hosting Microsoft.Extensions.Hosting.Abstractions Microsoft.Extensions.Http
        Microsoft.Extensions.Identity.Core Microsoft.Extensions.Identity.Stores Microsoft.Extensions.Localization Microsoft.Extensions.Localization.Abstractions Microsoft.Extensions.Logging
        Microsoft.Extensions.Logging.Abstractions Microsoft.Extensions.Logging.Configuration Microsoft.Extensions.Logging.Console Microsoft.Extensions.Logging.Debug Microsoft.Extensions.Logging.EventLog
        Microsoft.Extensions.Logging.EventSource Microsoft.Extensions.Logging.TraceSource Microsoft.Extensions.ObjectPool Microsoft.Extensions.Options Microsoft.Extensions.Options.ConfigurationExtensions
        Microsoft.Extensions.Options.DataAnnotations Microsoft.Extensions.Primitives Microsoft.Extensions.Validation Microsoft.Extensions.WebEncoders Microsoft.JSInterop Microsoft.Net.Http.Headers
        System.Diagnostics.EventLog System.Formats.Cbor System.Security.Cryptography.Xml System.Threading.RateLimiting
        """;

    private static readonly HashSet<string> s_current = new(Words(Current), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> s_web = new(Words(Web), StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, NuGetVersion> s_old = Words(Old).Select(w => w.Split('|')).ToDictionary(w => w[0], w => NuGetVersion.Parse(w[1]), StringComparer.OrdinalIgnoreCase);

    /// <summary>A restore for this framework leaves the package out.</summary>
    public static bool Has(string id, NuGetVersion version, string? framework, bool isWeb)
    {
        if (CoreVersion(framework) is not { } major || major < FirstToLeaveOut)
        {
            return false;
        }

        return s_current.Contains(id) ? version.Major <= major
            : s_old.TryGetValue(id, out var last) ? version <= last
            : id.StartsWith("runtime.", StringComparison.OrdinalIgnoreCase) || (isWeb && s_web.Contains(id) && (version.Major < major || version == NuGetVersion.Parse($"{major}.0.0")));
    }

    /// <summary>10 for net10.0 and net10.0-windows; null for what isn't .NET 5 or later.</summary>
    private static int? CoreVersion(string? framework) =>
        framework is not null && framework.StartsWith("net", StringComparison.OrdinalIgnoreCase) && framework.IndexOf('.', StringComparison.Ordinal) is > 3 and var dot && int.TryParse(framework[3..dot], out var major) ? major : null;

    private static string[] Words(string text) => text.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
}
