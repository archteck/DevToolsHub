using System.Globalization;

namespace DevToolsHub.Repos.Core;

/// <summary>Who can call an endpoint, as far as the code says. In the order of what needs a look first.</summary>
public enum EndpointAccess
{
    /// <summary>Nothing in the code asks for a login, and nothing says it's open on purpose.</summary>
    NotDefined,

    /// <summary>Something decides that can't be read from the code: never shown as protected.</summary>
    Unknown,

    /// <summary>A Blazor page whose [Authorize] only runs in the browser, where the user can change it.</summary>
    BrowserOnly,

    /// <summary>Open on purpose: AllowAnonymous.</summary>
    Anonymous,

    /// <summary>Needs a login, a role or a policy that refuses users who aren't signed in.</summary>
    Protected,
}

public enum EndpointKind
{
    MinimalApi,
    Controller,
    RazorPage,
    BlazorPage,
    SignalR,
    Grpc,

    /// <summary>Health checks, OpenAPI and whatever else is mapped by a method of ASP.NET Core or a package.</summary>
    Other,
}

/// <summary>One route or page.</summary>
/// <param name="Method">GET, POST...; ANY when every method is accepted; empty for pages and hubs.</param>
/// <param name="Handler">The code behind it: "BooksController.Get", a method, or "lambda".</param>
/// <param name="Reasons">Why it has this <paramref name="Access"/>.</param>
/// <param name="Notes">What else is worth knowing: conditions, filters, attributes with no effect.</param>
public sealed record EndpointInfo(
    EndpointKind Kind,
    string Method,
    string Route,
    string Handler,
    EndpointAccess Access,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Notes,
    string File,
    int Line);

/// <summary>An ASP.NET Core or Blazor app: its project, and the endpoints it and the projects it references have.</summary>
/// <param name="Notices">What applies to the whole app, or couldn't be read.</param>
public sealed record EndpointApp(string Name, string ProjectPath, IReadOnlyList<EndpointInfo> Endpoints, IReadOnlyList<string> Notices);

/// <param name="LegacyProjects">Web projects of .NET Framework (System.Web), which aren't read.</param>
public sealed record EndpointScan(IReadOnlyList<EndpointApp> Apps, IReadOnlyList<string> LegacyProjects);

/// <summary>
/// Lists the routes and pages of the ASP.NET Core and Blazor apps under a folder, and what protects each one.
/// It only reads the source: nothing is built, run or changed. What the source doesn't settle is
/// <see cref="EndpointAccess.Unknown"/>.
/// </summary>
public static class EndpointMap
{
    public static EndpointScan Scan(string root, CancellationToken cancellationToken = default)
    {
        var projects = EndpointProject.Find(root, cancellationToken, out var legacy);
        return new EndpointScan(Scan(projects, projects, cancellationToken), legacy);
    }

    /// <param name="wanted">The ones among <paramref name="projects"/> whose apps are listed: the rest are only read for them.</param>
    internal static IReadOnlyList<EndpointApp> Scan(IReadOnlyList<EndpointProject> projects, IReadOnlyCollection<EndpointProject> wanted, CancellationToken cancellationToken)
    {
        var closures = projects.ToDictionary(p => p, p => p.Closure(projects));
        var hosts = wanted.Where(p => p.IsWeb && !p.IsTest && p.HasEntryPoint).ToList();
        // The browser part of a Blazor app is shown with the server that serves it.
        hosts.RemoveAll(p => p.IsBrowser && hosts.Exists(h => h != p && closures[h].Contains(p)));
        var covered = hosts.SelectMany(h => closures[h]).ToHashSet();
        hosts.AddRange(wanted.Where(p => p.IsWeb && !p.IsTest && !covered.Contains(p)));

        var apps = new List<EndpointApp>();
        foreach (var host in hosts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var app = new EndpointAnalysis(host, closures[host], cancellationToken).Run();
            if (host.HasEntryPoint || app.Endpoints.Count > 0)
            {
                apps.Add(app);
            }
        }

        return [.. apps.OrderBy(a => a.ProjectPath, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The endpoints as CSV (Excel opens it).</summary>
    public static string ToCsv(IEnumerable<(EndpointApp App, EndpointInfo Endpoint)> rows, string root)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var lines = new List<string> { "App,Kind,Method,Route,Authorization,Why,Notes,Code,File,Line" };
        lines.AddRange(rows.Select(r => string.Join(',', new[]
        {
            r.App.Name, KindText(r.Endpoint.Kind), r.Endpoint.Method, r.Endpoint.Route, AccessText(r.Endpoint.Access),
            string.Join(" / ", r.Endpoint.Reasons), string.Join(" / ", r.Endpoint.Notes), r.Endpoint.Handler,
            FolderWalker.Relative(root, r.Endpoint.File), r.Endpoint.Line.ToString(CultureInfo.InvariantCulture),
        }.Select(Csv))));
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    public static string AccessText(EndpointAccess access) => access switch
    {
        EndpointAccess.NotDefined => "Not defined",
        EndpointAccess.Unknown => "Can't tell",
        EndpointAccess.BrowserOnly => "Browser only",
        EndpointAccess.Anonymous => "Anonymous",
        _ => "Protected",
    };

    public static string KindText(EndpointKind kind) => kind switch
    {
        EndpointKind.MinimalApi => "Minimal API",
        EndpointKind.Controller => "Controller",
        EndpointKind.RazorPage => "Razor Page",
        EndpointKind.BlazorPage => "Blazor page",
        EndpointKind.SignalR => "SignalR hub",
        EndpointKind.Grpc => "gRPC",
        _ => "Other",
    };

    internal static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r', ';']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
}
