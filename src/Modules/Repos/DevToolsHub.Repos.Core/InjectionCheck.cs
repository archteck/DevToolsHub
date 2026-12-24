using System.Globalization;

namespace DevToolsHub.Repos.Core;

/// <summary>What the code says about a service. In the order of what needs a look first.</summary>
public enum InjectionState
{
    /// <summary>Something asks for it, and nothing in the app registers it.</summary>
    Missing,

    /// <summary>It is scoped, and something that lives as long as the app keeps it.</summary>
    Lifetime,

    /// <summary>The code doesn't settle it: never shown as an error.</summary>
    Unknown,

    Registered,
}

/// <summary>A line of code to look at.</summary>
public sealed record InjectionPlace(string Text, string File, int Line);

/// <summary>A service of an app, or one problem with it.</summary>
/// <param name="Lifetime">Singleton, Scoped, Transient; empty when it isn't registered or isn't known.</param>
/// <param name="Reasons">Why it has this <paramref name="State"/>.</param>
/// <param name="Fixes">What usually solves it.</param>
public sealed record InjectedService(
    InjectionState State,
    string Service,
    string Lifetime,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Fixes,
    IReadOnlyList<InjectionPlace> UsedBy,
    IReadOnlyList<InjectionPlace> RegisteredAt)
{
    /// <summary>Where to look first: who asks for it when there is a problem, or where it is registered.</summary>
    public InjectionPlace? Place => State == InjectionState.Registered ? RegisteredAt.Concat(UsedBy).FirstOrDefault() : UsedBy.Concat(RegisteredAt).FirstOrDefault();
}

/// <summary>An app that uses dependency injection, with the services it and the projects it references register and ask for.</summary>
/// <param name="Notices">What applies to the whole app, or couldn't be read.</param>
public sealed record InjectionApp(string Name, string ProjectPath, IReadOnlyList<InjectedService> Services, IReadOnlyList<string> Notices);

/// <param name="LegacyProjects">Projects of .NET Framework web apps, which aren't read.</param>
public sealed record InjectionScan(IReadOnlyList<InjectionApp> Apps, IReadOnlyList<string> LegacyProjects);

/// <summary>
/// Compares what the constructors of an app ask for with what its start registers: services nobody registered, and
/// singletons that keep scoped services. It only reads the source: nothing is built, run or changed. What the source
/// doesn't settle is <see cref="InjectionState.Unknown"/>.
/// </summary>
public static class InjectionCheck
{
    public static InjectionScan Scan(string root, CancellationToken cancellationToken = default)
    {
        var projects = EndpointProject.Find(root, cancellationToken, out var legacy);
        return new InjectionScan(Scan(projects, projects, cancellationToken), legacy);
    }

    /// <param name="wanted">The ones among <paramref name="projects"/> whose apps are checked: the rest are only read for them.</param>
    internal static IReadOnlyList<InjectionApp> Scan(IReadOnlyList<EndpointProject> projects, IReadOnlyCollection<EndpointProject> wanted, CancellationToken cancellationToken, bool onlyProblems = false)
    {
        var hosts = wanted.Where(p => !p.IsTest && p.HasEntryPoint).ToList();
        var closures = hosts.ToDictionary(p => p, p => p.Closure(projects));
        var apps = new List<InjectionApp>();
        foreach (var host in hosts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shared = hosts.Where(h => h != host && h.IsBrowser != host.IsBrowser).SelectMany(h => closures[h]).ToHashSet();
            if (new InjectionAnalysis(host, closures[host], shared, cancellationToken).Run(onlyProblems) is { } app)
            {
                apps.Add(app);
            }
        }

        return [.. apps.OrderBy(a => a.ProjectPath, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The services as CSV (Excel opens it).</summary>
    public static string ToCsv(IEnumerable<(InjectionApp App, InjectedService Service)> rows, string root)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var lines = new List<string> { "App,State,Service,Lifetime,Why,Fix,Asked for by,Registered at,File,Line" };
        lines.AddRange(rows.Select(r => string.Join(',', new[]
        {
            r.App.Name, StateText(r.Service.State), r.Service.Service, r.Service.Lifetime, string.Join(" / ", r.Service.Reasons), string.Join(" / ", r.Service.Fixes),
            string.Join(" / ", r.Service.UsedBy.Select(p => p.Text)), string.Join(" / ", r.Service.RegisteredAt.Select(p => p.Text)),
            r.Service.Place is { } place ? FolderWalker.Relative(root, place.File) : string.Empty,
            r.Service.Place?.Line.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        }.Select(EndpointMap.Csv))));
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    public static string StateText(InjectionState state) => state switch
    {
        InjectionState.Missing => "Not registered",
        InjectionState.Lifetime => "Scoped in singleton",
        InjectionState.Unknown => "Can't tell",
        _ => "Registered",
    };
}
