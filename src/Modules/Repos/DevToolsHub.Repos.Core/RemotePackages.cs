using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.Repos.Core;

/// <summary>How a package gets into a branch.</summary>
public enum PackageUseKind
{
    /// <summary>A project, or a file that every project takes, names it.</summary>
    Project,

    /// <summary>Another package brings it, by packages.lock.json.</summary>
    Indirect,

    /// <summary>Another package probably brings it, by what the feeds say that each one needs.</summary>
    Estimated,

    /// <summary>It only has a central version, and no project names it.</summary>
    Central,
}

/// <summary>A line that says it.</summary>
/// <param name="Text">What that line does: "uses it", "sets the version".</param>
public sealed record PackagePlace(string Path, int? Line, string Text);

/// <summary>A package at a version, somewhere in a branch.</summary>
/// <param name="Version">As NuGet writes it (3.1 is 3.1.0). A range or 3.* as in the file; empty when no file says it.</param>
/// <param name="Through">The packages that bring it, when it is indirect.</param>
public sealed record PackageUse(PackageUseKind Kind, string Version, IReadOnlyList<PackagePlace> Places, IReadOnlyList<string> Through);

/// <summary>
/// The packages of a commit, from its files on GitHub. There is no MSBuild here, so a version under a condition counts whatever
/// the condition is: it is better to show one that isn't used than to miss one.
/// </summary>
public sealed class RemotePackages
{
    private const string PackagesConfig = "packages.config";
    private const string FeedsConfig = "nuget.config";
    private const string UsesIt = "uses it";

    private readonly Dictionary<string, MsBuildFile> _projects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MsBuildFile> _shared = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ListedPackages> _configs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ListedPackages> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _feeds = new(StringComparer.OrdinalIgnoreCase);

    private RemotePackages(bool isListPartial) => IsListPartial = isListPartial;

    /// <summary>GitHub gave nothing about the commit.</summary>
    public static RemotePackages Unread { get; } = new(true);

    /// <summary>GitHub didn't give the whole list of files, or nothing at all.</summary>
    public bool IsListPartial { get; }

    /// <summary>The files that couldn't be read.</summary>
    public IReadOnlyList<string> UnreadFiles { get; private init; } = [];

    /// <summary>Something wasn't read, so a package may be missing.</summary>
    public bool IsPartial => IsListPartial || UnreadFiles.Count > 0;

    /// <summary>Whether the packages that others bring are known too: every project has a packages.lock.json or a packages.config, which list them all.</summary>
    public bool KnowsIndirect { get; private init; }

    /// <summary>What comes with the packages of each project without a list, once the feeds were asked.</summary>
    internal IReadOnlyList<(string Path, BroughtByProject Packages)>? Brought { get; set; }

    /// <summary>The feeds can say more, or didn't answer to everything the last time.</summary>
    internal bool NeedsEstimate => !KnowsIndirect && Brought?.All(b => b.Packages.Unresolved.Count == 0) != true;

    public bool IsEstimated => Brought is not null;

    /// <summary>The packages that no feed knew: what they bring isn't known.</summary>
    public IReadOnlyList<string> Unresolved => Brought is null ? [] : [.. Brought.SelectMany(b => b.Packages.Unresolved).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The project files, the props and targets that they may take, and the two kinds of file with every package.</summary>
    public static bool IsWanted(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parts = path.Split('/');
        var folders = parts[..^1];
        if (folders.Any(f => f is ".git" or "node_modules" || f.Equals("bin", StringComparison.OrdinalIgnoreCase) || f.Equals("obj", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        // The props in the packages folder of an old repository are the packages' own.
        return ProjectInventory.IsProjectFile(path) || IsLock(parts[^1]) || parts[^1].Equals(PackagesConfig, StringComparison.OrdinalIgnoreCase) || parts[^1].Equals(FeedsConfig, StringComparison.OrdinalIgnoreCase)
            || (IsShared(parts[^1]) && !folders.Contains("packages", StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsShared(string name) => name.EndsWith(".props", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".targets", StringComparison.OrdinalIgnoreCase);

    // Two projects in a folder have packages.<project>.lock.json.
    private static bool IsLock(string name) => name.StartsWith("packages.", StringComparison.OrdinalIgnoreCase) && name.EndsWith("lock.json", StringComparison.OrdinalIgnoreCase);

    /// <param name="cache">What was read of files by their id, as the branches of a repository share most of them.</param>
    internal static RemotePackages Read(IReadOnlyList<RemoteFile> files, bool isPartial, ConcurrentDictionary<(string Id, bool IsList), object?>? cache = null)
    {
        cache ??= new();
        var unread = new List<string>();
        var (projects, shared, configs, locks) = (new Dictionary<string, MsBuildFile>(StringComparer.Ordinal), new Dictionary<string, MsBuildFile>(StringComparer.Ordinal),
            new Dictionary<string, ListedPackages>(StringComparer.Ordinal), new Dictionary<string, ListedPackages>(StringComparer.Ordinal));
        var projectPaths = new List<string>();
        var feeds = new List<RemoteFile>();
        foreach (var file in files)
        {
            var name = NameOf(file.Path);
            if (name.Equals(FeedsConfig, StringComparison.OrdinalIgnoreCase) && file.Text is not null)
            {
                feeds.Add(file);
                continue;
            }

            var isProject = ProjectInventory.IsProjectFile(file.Path);
            var isLock = !isProject && IsLock(name);
            var isConfig = !isProject && name.Equals(PackagesConfig, StringComparison.OrdinalIgnoreCase);
            if (isProject)
            {
                projectPaths.Add(file.Path);
            }

            var read = file.Text is null ? null : cache.GetOrAdd((file.Id, isLock || isConfig), _ => Parse(file.Text.TrimStart('\uFEFF'), isLock, isConfig));
            switch (read)
            {
                case MsBuildFile project:
                    (isProject ? projects : shared)[file.Path] = project;
                    break;
                case ListedPackages list:
                    (isLock ? locks : configs)[file.Path] = list;
                    break;
                default:
                    unread.Add(file.Path);
                    break;
            }
        }

        var bringsNothing = projects.Values.Concat(shared.Values).All(f => f.PackageReferences.Count == 0 && f.GlobalPackageReferences.Count == 0);
        var result = new RemotePackages(isPartial)
        {
            UnreadFiles = unread,
            KnowsIndirect = bringsNothing || projectPaths.TrueForAll(p => IsListed(p, locks.Keys, configs.Keys, projectPaths)),
        };
        Copy(projects, result._projects);
        Copy(shared, result._shared);
        Copy(configs, result._configs);
        Copy(locks, result._locks);
        feeds.ForEach(f => result._feeds[f.Path] = f.Text!.TrimStart('\uFEFF'));
        return result;

        static void Copy<T>(Dictionary<string, T> from, Dictionary<string, T> to)
        {
            foreach (var (path, file) in from)
            {
                to[path] = file;
            }
        }
    }

    /// <summary>A file has every package of the project, the ones that others bring too.</summary>
    private static bool IsListed(string project, IEnumerable<string> locks, IEnumerable<string> configs, IReadOnlyCollection<string> projects) =>
        ListOf(project, locks, projects) is not null || configs.Any(c => FolderOf(c).Equals(FolderOf(project), StringComparison.OrdinalIgnoreCase));

    /// <summary>What to ask the feeds about: the projects without a list of all their packages.</summary>
    internal IReadOnlyList<PackageRequest> Requests() =>
        [.. _projects.Where(p => !IsListed(p.Key, _locks.Keys, _configs.Keys, _projects.Keys)).OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p =>
        {
            var own = PackagesOf(p.Key).ToList();
            var isPinned = Values("$(CentralPackageTransitivePinningEnabled)", p.Key).Exists(v => v.Equals("true", StringComparison.OrdinalIgnoreCase));
            return new PackageRequest(p.Key, p.Value.Sdk.StartsWith("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase),
                !Values("$(RestoreEnablePackagePruning)", p.Key).Exists(v => v.Equals("false", StringComparison.OrdinalIgnoreCase)), FrameworksOf(p.Key), own, [.. ProjectsOf(p.Key).SelectMany(PackagesOf).Distinct()],
                isPinned ? [.. Nearest(p.Key, f => f.PackageVersions).SelectMany(v => Values(v.Item.Version?.Value, v.Path).Select(value => new PackageDependency(v.Item.Id, value)))] : [],
                [.. _feeds.Where(f => IsAbove(FolderOf(f.Key), p.Key)).OrderBy(f => FolderOf(f.Key).Length).Select(f => (f.Key, f.Value))]);
        })];

    /// <summary>The packages of a project file, and the ones that the shared files above it add.</summary>
    private IEnumerable<PackageDependency> PackagesOf(string project) =>
        _projects[project].PackageReferences.Select(r => (Path: project, Item: r))
            .Concat(_shared.Where(f => IsAbove(FolderOf(f.Key), project)).SelectMany(f => f.Value.PackageReferences.Concat(f.Value.GlobalPackageReferences).Select(r => (Path: f.Key, Item: r))))
            .SelectMany(r => Uses(r.Item.Id, r.Item, r.Path).Select(u => new PackageDependency(r.Item.Id, u.Version))).Distinct();

    /// <summary>The projects that it uses, and the ones that those use.</summary>
    private HashSet<string> ProjectsOf(string project)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new Queue<string>([project]);
        while (next.TryDequeue(out var path))
        {
            foreach (var reference in _projects[path].ProjectReferences)
            {
                var parts = new List<string>(FolderOf(path).Split('/', StringSplitOptions.RemoveEmptyEntries));
                foreach (var part in reference.Replace('\\', '/').Split('/').Where(p => p.Length > 0 && p != "."))
                {
                    if (part != "..")
                    {
                        parts.Add(part);
                    }
                    else if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }

                var other = string.Join('/', parts);
                if (_projects.ContainsKey(other) && !other.Equals(project, StringComparison.OrdinalIgnoreCase) && found.Add(other))
                {
                    next.Enqueue(other);
                }
            }
        }

        return found;
    }

    private List<string?> FrameworksOf(string project)
    {
        var found = Values("$(TargetFrameworks)", project).Concat(Values("$(TargetFramework)", project)).SelectMany(v => v.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .SelectMany(v => Values(v, project)).Where(v => !v.Contains('$', StringComparison.Ordinal)).Distinct(StringComparer.OrdinalIgnoreCase).ToList<string?>();
        return found.Count > 0 ? found : [null];
    }

    private static bool IsAbove(string folder, string path) => folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static object? Parse(string text, bool isLock, bool isConfig)
    {
        try
        {
            return isLock ? ListedPackages.ReadLock(text) : isConfig ? ListedPackages.ReadConfig(text) : MsBuildFile.Parse(string.Empty, text);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Every package that a file names.</summary>
    public IEnumerable<string> Names =>
        _projects.Values.Concat(_shared.Values).SelectMany(f => f.PackageReferences.Concat(f.GlobalPackageReferences).Concat(f.PackageVersions)).Select(i => i.Id)
            .Concat(_configs.Values.Concat(_locks.Values).SelectMany(l => l.Names))
            .Concat(Brought?.SelectMany(b => b.Packages.Packages.Keys) ?? []).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where the package with this exact name is, one for each place that names it.</summary>
    /// <param name="withEstimates">Also where another package probably brings it, when the feeds were asked.</param>
    public IReadOnlyList<PackageUse> Find(string id, bool withEstimates = true)
    {
        ArgumentNullException.ThrowIfNull(id);
        var uses = new List<PackageUse>();
        foreach (var (path, file) in _projects.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            var own = file.PackageReferences.Where(r => Same(r.Id, id)).SelectMany(r => Uses(id, r, path)).ToList();

            // The lock file has the version that was really taken, for 3.* and for a range.
            if (own.Exists(u => !IsExact(u.Version)) && ListOf(path, _locks.Keys, _projects.Keys) is { } list && _locks[list].Find(id).Any(e => !e.IsIndirect))
            {
                own.RemoveAll(u => !IsExact(u.Version));
            }

            uses.AddRange(own);
        }

        foreach (var (path, file) in _shared.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            uses.AddRange(file.PackageReferences.Where(r => Same(r.Id, id)).SelectMany(r => Uses(id, r, path)));
            uses.AddRange(file.GlobalPackageReferences.Where(r => Same(r.Id, id)).SelectMany(r => Values(r.Version?.Value, path).Select(v => new PackageUse(PackageUseKind.Project, v, [new(path, r.Line, UsesIt)], []))));
        }

        foreach (var (path, list) in _configs.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            uses.AddRange(list.Find(id).Select(e => new PackageUse(PackageUseKind.Project, Normal(e.Version), [new(path, e.Line, UsesIt)], [])));
        }

        foreach (var (path, list) in _locks.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var entry in list.Find(id))
            {
                var version = Normal(entry.Version);
                if (entry.IsIndirect || !uses.Exists(u => u.Kind == PackageUseKind.Project && u.Version == version))
                {
                    uses.Add(new(entry.IsIndirect ? PackageUseKind.Indirect : PackageUseKind.Project, version, [new(path, null, "the version it was restored with")], entry.Through));
                }
            }
        }

        foreach (var (path, brought) in withEstimates ? Brought ?? [] : [])
        {
            uses.AddRange((brought.Packages.GetValueOrDefault(id) ?? []).Where(b => !uses.Exists(u => u.Kind != PackageUseKind.Estimated && u.Version == b.Version))
                .Select(b => new PackageUse(PackageUseKind.Estimated, b.Version, [new(path, null, "probably gets it")], b.Through)));
        }

        if (uses.Count == 0)
        {
            uses.AddRange(_shared.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).SelectMany(f => f.Value.PackageVersions.Where(v => Same(v.Id, id))
                .SelectMany(v => Values(v.Version?.Value, f.Key).Select(value => new PackageUse(PackageUseKind.Central, value, [new(f.Key, v.Line, "sets the version, and no project names it")], [])))));
        }

        return [.. uses.DistinctBy(u => (u.Kind, u.Version, string.Join('|', u.Places), string.Join('|', u.Through)))];
    }

    private IEnumerable<PackageUse> Uses(string id, ItemDecl item, string path)
    {
        PackagePlace place = new(path, item.Line, UsesIt);
        if (item.VersionOverride is { } own)
        {
            return Values(own.Value, path).Select(v => new PackageUse(PackageUseKind.Project, v, [place], []));
        }

        var elsewhere = Nearest(path, f => Last(f.PackageReferenceUpdates.Where(u => Same(u.Id, id))));
        if (elsewhere.Count == 0 && item.Version is null)
        {
            elsewhere = Nearest(path, f => Last(f.PackageVersions.Where(v => Same(v.Id, id))));
        }

        return elsewhere.Count > 0
            ? elsewhere.SelectMany(e => Values(e.Item.Version?.Value, path).Select(v => new PackageUse(PackageUseKind.Project, v, [place, new(e.Path, e.Item.Line, "sets the version")], [])))
            : Values(item.Version?.Value, path).Select(v => new PackageUse(PackageUseKind.Project, v, [place], []));

        // The last one counts, and the ones with a condition that come after it may.
        static List<ItemDecl> Last(IEnumerable<ItemDecl> items)
        {
            var all = items.ToList();
            return all.FindLastIndex(i => !i.IsConditional) is >= 0 and var last ? all[last..] : all;
        }
    }

    /// <summary>
    /// What the file itself, or else the nearest folder above it, says. When none does, any shared file of the repository: the
    /// project may import it by its name.
    /// </summary>
    private List<(string Path, T Item)> Nearest<T>(string path, Func<MsBuildFile, List<T>> find)
    {
        if ((_projects.GetValueOrDefault(path) ?? _shared.GetValueOrDefault(path)) is { } self && find(self) is { Count: > 0 } here)
        {
            return here.ConvertAll(i => (path, i));
        }

        var all = _shared.Select(f => (f.Key, Items: find(f.Value))).Where(f => f.Items.Count > 0).ToList();
        for (var folder = FolderOf(path); ; folder = FolderOf(folder))
        {
            var near = all.Where(f => FolderOf(f.Key).Equals(folder, StringComparison.OrdinalIgnoreCase) && NameOf(f.Key).StartsWith("Directory.", StringComparison.OrdinalIgnoreCase)).ToList();
            if (near.Count > 0 || folder.Length == 0)
            {
                return [.. (near.Count > 0 ? near : all).SelectMany(f => f.Items.Select(i => (f.Key, i)))];
            }
        }
    }

    /// <summary>The versions that a text can be: $(Name) is looked up, with every value it has under some condition.</summary>
    private List<string> Values(string? text, string path, int depth = 0)
    {
        text = text?.Trim() ?? string.Empty;
        if (MsBuildFile.PropertyReference(text) is not { } name || depth > 3)
        {
            return [Normal(text)];
        }

        var values = Nearest(path, f => (f.Properties.TryGetValue(name, out var v) ? [v.Value] : new List<string>())
            .Concat(f.ConditionalValues.Where(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(c => c.Value)).ToList());
        return values.Count == 0 ? [text] : [.. values.SelectMany(v => Values(v.Item, v.Path, depth + 1)).Distinct(StringComparer.Ordinal)];
    }

    private static bool IsExact(string version) => NuGetVersion.TryParse(version, out _);

    /// <summary>3.1 and [3.1.0] are 3.1.0. What isn't one version stays as it is.</summary>
    private static string Normal(string version)
    {
        var inner = version.StartsWith('[') && version.EndsWith(']') ? version[1..^1] : version;
        return NuGetVersion.TryParse(inner, out var exact) ? exact.ToString() : version;
    }

    /// <summary>The lock file of a project: its own by name, or the one of the folder when no other project is there.</summary>
    private static string? ListOf(string project, IEnumerable<string> locks, IReadOnlyCollection<string> projects)
    {
        var folder = FolderOf(project);
        var name = NameOf(project);
        var here = locks.Where(l => FolderOf(l).Equals(folder, StringComparison.OrdinalIgnoreCase)).ToList();
        return here.Count == 0 ? null
            : here.Find(l => NameOf(l).Equals($"packages.{name[..name.LastIndexOf('.')].Replace(' ', '_')}.lock.json", StringComparison.OrdinalIgnoreCase))
              ?? (projects.Count(p => FolderOf(p).Equals(folder, StringComparison.OrdinalIgnoreCase)) == 1 ? here.Find(l => NameOf(l).Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase)) : null);
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static string FolderOf(string path) => path.LastIndexOf('/') is >= 0 and var slash ? path[..slash] : string.Empty;

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];
}

/// <summary>A package of a file that lists them all.</summary>
internal sealed record ListedPackage(string Version, int? Line, bool IsIndirect, IReadOnlyList<string> Through);

/// <summary>packages.config, or packages.lock.json.</summary>
internal sealed class ListedPackages
{
    private readonly Dictionary<string, List<ListedPackage>> _packages = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> Names => _packages.Keys;

    public IReadOnlyList<ListedPackage> Find(string id) => _packages.GetValueOrDefault(id) ?? [];

    private void Add(string id, ListedPackage package)
    {
        if (!_packages.TryGetValue(id, out var list))
        {
            _packages[id] = list = [];
        }

        // Each .NET of a project has its own list, mostly the same.
        if (!list.Exists(p => p.Version == package.Version && p.IsIndirect == package.IsIndirect && p.Through.SequenceEqual(package.Through)))
        {
            list.Add(package);
        }
    }

    public static ListedPackages ReadConfig(string text)
    {
        var result = new ListedPackages();
        foreach (var package in XDocument.Parse(text, LoadOptions.SetLineInfo).Descendants().Where(e => e.Name.LocalName == "package"))
        {
            if ((string?)package.Attribute("id") is { Length: > 0 } id)
            {
                result.Add(id.Trim(), new((string?)package.Attribute("version") ?? string.Empty, ((IXmlLineInfo)package).LineNumber, false, []));
            }
        }

        return result;
    }

    public static ListedPackages ReadLock(string text)
    {
        var result = new ListedPackages();
        using var document = JsonDocument.Parse(text);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("dependencies", out var frameworks) || frameworks.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Not a packages.lock.json.");
        }

        foreach (var framework in frameworks.EnumerateObject().Where(f => f.Value.ValueKind == JsonValueKind.Object))
        {
            var packages = framework.Value.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object).ToList();
            var parents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in packages)
            {
                foreach (var child in package.Value.TryGetProperty("dependencies", out var children) && children.ValueKind == JsonValueKind.Object ? children.EnumerateObject().Select(c => c.Name) : [])
                {
                    if (!parents.TryGetValue(child, out var list))
                    {
                        parents[child] = list = [];
                    }

                    list.Add(package.Name);
                }
            }

            foreach (var package in packages)
            {
                var type = PullRequestReader.Text(package.Value, "type");
                if (type != "Project" && PullRequestReader.Text(package.Value, "resolved") is { } version)
                {
                    var isIndirect = type != "Direct";
                    result.Add(package.Name, new(version, null, isIndirect, isIndirect ? parents.GetValueOrDefault(package.Name) ?? [] : []));
                }
            }
        }

        return result;
    }
}
