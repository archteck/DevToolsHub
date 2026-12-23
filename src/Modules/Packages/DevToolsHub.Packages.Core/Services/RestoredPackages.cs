using System.Text.Json;
using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.Packages.Core.Services;

/// <summary>A package that a restore put in a project without the project asking for it.</summary>
/// <param name="Path">From what the project asks for (a package, or another project) down to this package.</param>
/// <param name="Projects">How many of the first ones of <paramref name="Path"/> are projects.</param>
public sealed record InsidePackage(string Id, NuGetVersion Version, ProjectInfo Project, IReadOnlyList<string> Path, int Projects)
{
    /// <summary>It comes with a project that isn't among the scanned ones, or doesn't say why it needs it.</summary>
    public bool FromProject => Projects > 0;
}

/// <summary>What the last restore of the projects brought.</summary>
/// <param name="NotRestored">Projects with packages and no restore to read: nothing is known of what is inside those.</param>
/// <param name="Outdated">Projects changed after their restore.</param>
public sealed record RestoredPackages(IReadOnlyList<InsidePackage> Packages, IReadOnlyList<ProjectInfo> NotRestored, IReadOnlyList<ProjectInfo> Outdated)
{
    /// <summary>Reads the obj/project.assets.json that the last restore of each project left. Nothing is run or written.</summary>
    public static RestoredPackages Read(IReadOnlyList<ProjectInfo> projects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projects);
        var packages = new List<InsidePackage>();
        var notRestored = new List<ProjectInfo>();
        var outdated = new List<ProjectInfo>();
        foreach (var project in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (AssetsOf(project) is not { } assets)
                {
                    if (project.Packages.Count > 0)
                    {
                        notRestored.Add(project);
                    }

                    continue;
                }

                using var stream = File.OpenRead(assets);
                using var document = JsonDocument.Parse(stream);
                packages.AddRange(ReadAssets(project, document.RootElement));
                var restored = File.GetLastWriteTimeUtc(assets);
                if (File.GetLastWriteTimeUtc(project.ProjectPath) > restored || (project.PackagesPropsPath is { } props && File.GetLastWriteTimeUtc(props) > restored))
                {
                    outdated.Add(project);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                notRestored.Add(project);
            }
        }

        // What comes through a scanned project starts at the package that that project asks for, which is the one to update.
        // When it is this very package, it is in the list already.
        return new([.. packages.Select(p => IsAskedFor(p) ? p with { Path = [.. p.Path.Skip(p.Projects)], Projects = 0 } : p).Where(p => p.Path.Count > 1)], notRestored, outdated);

        bool IsAskedFor(InsidePackage package) => package.FromProject
            && projects.Any(o => Same(o.Name, package.Path[package.Projects - 1]) && o.Packages.Exists(u => Same(u.PackageId, package.Path[package.Projects])));
    }

    /// <summary>In the project's obj, or in the artifacts folder of the repository (UseArtifactsOutput).</summary>
    private static string? AssetsOf(ProjectInfo project)
    {
        const string Name = "project.assets.json";
        var folder = Path.GetDirectoryName(Path.GetFullPath(project.ProjectPath))!;
        var usual = Path.Combine(folder, "obj", Name);
        if (File.Exists(usual))
        {
            return usual;
        }

        for (var above = folder; above is not null; above = Path.GetDirectoryName(above))
        {
            var file = Path.Combine(above, "artifacts", "obj", project.Name, Name);
            if (File.Exists(file))
            {
                return file;
            }
        }

        return null;
    }

    internal static IEnumerable<InsidePackage> ReadAssets(ProjectInfo project, JsonElement assets)
    {
        var direct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var framework in Objects(Child(Child(assets, "project"), "frameworks")))
        {
            direct.UnionWith(Objects(Child(framework.Value, "dependencies")).Select(d => d.Name));
        }

        var found = new Dictionary<string, InsidePackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in Objects(Child(assets, "targets")))
        {
            var nodes = new Dictionary<string, (string Id, string Version, bool IsProject, List<string> Needs)>(StringComparer.OrdinalIgnoreCase);
            foreach (var library in Objects(target.Value))
            {
                var slash = library.Name.IndexOf('/', StringComparison.Ordinal);
                if (slash > 0)
                {
                    nodes[library.Name[..slash]] = (library.Name[..slash], library.Name[(slash + 1)..],
                        Child(library.Value, "type") is { ValueKind: JsonValueKind.String } type && type.GetString() == "project",
                        [.. Objects(Child(library.Value, "dependencies")).Select(d => d.Name)]);
                }
            }

            // The shortest way down to each package; what the project asks for itself comes first.
            var ofProjects = nodes.Values.Where(n => n.IsProject).SelectMany(n => n.Needs).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cameFrom = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();
            foreach (var root in nodes.Keys.Where(direct.Contains).Concat(nodes.Values.Where(n => n.IsProject && !ofProjects.Contains(n.Id)).Select(n => n.Id)))
            {
                if (cameFrom.TryAdd(root, null))
                {
                    queue.Enqueue(root);
                }
            }

            while (queue.TryDequeue(out var id))
            {
                foreach (var need in nodes[id].Needs.Where(nodes.ContainsKey))
                {
                    if (cameFrom.TryAdd(need, id))
                    {
                        queue.Enqueue(need);
                    }
                }
            }

            foreach (var (id, _) in cameFrom.Where(c => c.Value is not null))
            {
                var node = nodes[id];
                if (node.IsProject || direct.Contains(id) || !NuGetVersion.TryParse(node.Version, out var version))
                {
                    continue;
                }

                var path = new List<string>();
                for (var step = id; step is not null; step = cameFrom[step])
                {
                    path.Insert(0, nodes[step].Id);
                }

                found.TryAdd($"{id}/{version}", new InsidePackage(node.Id, version, project, path, path.TakeWhile(s => nodes[s].IsProject).Count()));
            }
        }

        return found.Values;
    }

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private static JsonElement Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var child) ? child : default;

    private static JsonElement.ObjectEnumerator Objects(JsonElement element) => element.ValueKind == JsonValueKind.Object ? element.EnumerateObject() : default;
}
