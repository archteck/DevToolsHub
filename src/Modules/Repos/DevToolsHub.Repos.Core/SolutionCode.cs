namespace DevToolsHub.Repos.Core;

/// <summary>
/// The code of a solution, read once for everything that looks at it: the endpoints, the dependency injection and the settings
/// of an app are in the same files. Nothing is read before it is asked for, and all of it goes when this does. One thread at a time.
/// </summary>
public sealed class SolutionCode
{
    private readonly IReadOnlyList<EndpointProject> _projects;
    private readonly HashSet<EndpointProject> _own;

    private SolutionCode(IReadOnlyList<EndpointProject> projects, HashSet<EndpointProject> own, IReadOnlyList<string> legacy, IReadOnlyList<string> notRead) =>
        (_projects, _own, LegacyProjects, NotRead) = (projects, own, legacy, notRead);

    /// <summary>Web projects of .NET Framework (System.Web), which aren't read.</summary>
    public IReadOnlyList<string> LegacyProjects { get; }

    /// <summary>The other projects whose code isn't read: old-style ones, F# and Visual Basic.</summary>
    public IReadOnlyList<string> NotRead { get; }

    /// <param name="projects">The projects of the solution. The ones they reference from outside it are read too, but have no results of their own.</param>
    public static SolutionCode Load(IReadOnlyList<string> projects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projects);
        var wanted = projects.Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = EndpointProject.Load(wanted, cancellationToken);
        var read = all.Where(p => p.IsSdkStyle).ToList();
        var old = all.Where(p => !p.IsSdkStyle && wanted.Contains(p.Path)).ToList();
        var legacy = old.Where(p => p.IsLegacyWeb).Select(p => p.Path).ToList();
        return new SolutionCode(read, [.. read.Where(p => wanted.Contains(p.Path))], legacy,
            [.. old.Select(p => p.Path).Except(legacy), .. projects.Where(p => !p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))]);
    }

    /// <summary>Reads the files, on several threads. Optional: what isn't read yet is read when it is needed.</summary>
    public void ReadFiles(CancellationToken cancellationToken = default) =>
        Parallel.ForEach(_projects.SelectMany(p => p.Files).Where(f => f.IsCode),
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
            file => _ = file.DeclaredNames);

    public IReadOnlyList<EndpointApp> Endpoints(CancellationToken cancellationToken = default) => EndpointMap.Scan(_projects, _own, cancellationToken);

    /// <summary>The apps with what needs a look: the services that are fine aren't listed.</summary>
    public IReadOnlyList<InjectionApp> InjectionProblems(CancellationToken cancellationToken = default) => InjectionCheck.Scan(_projects, _own, cancellationToken, onlyProblems: true);

    /// <summary>The settings one of its projects reads. Null when its code isn't read.</summary>
    public CodeSettings? Settings(string project, CancellationToken cancellationToken = default) =>
        _projects.FirstOrDefault(p => p.Path.Equals(Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase)) is { } own
            ? new SettingReader(own.Closure(_projects), cancellationToken).Run() : null;
}
