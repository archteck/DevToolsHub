using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>Picks the project <c>dotnet ef</c> starts to build the DbContext (<c>--startup-project</c>).</summary>
public static class StartupProjects
{
    /// <summary>
    /// The startup projects worth offering for <paramref name="project"/>, best first: apps in the same repository
    /// that reference it (directly or not), the project itself when it is an app, then other apps, then the
    /// project itself (works when it has a design-time factory).
    /// </summary>
    public static IReadOnlyList<EfProject> Candidates(EfProject project, IReadOnlyList<EfProject> allProjects, IReadOnlyList<string>? otherAppPaths = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(allProjects);
        var comparer = ProjectScanner.PathComparer;
        var sameRepo = allProjects.Where(p => comparer.Equals(p.RepoRoot, project.RepoRoot)).ToList();
        var byPath = allProjects.GroupBy(p => p.ProjectPath, comparer).ToDictionary(g => g.Key, g => g.First(), comparer);

        bool References(EfProject app)
        {
            var seen = new HashSet<string>(comparer);
            var pending = new Stack<string>(app.ProjectReferences);
            while (pending.Count > 0)
            {
                var next = pending.Pop();
                if (comparer.Equals(next, project.ProjectPath))
                {
                    return true;
                }

                if (seen.Add(next) && byPath.TryGetValue(next, out var p))
                {
                    foreach (var r in p.ProjectReferences)
                    {
                        pending.Push(r);
                    }
                }
            }

            return false;
        }

        var apps = sameRepo.Where(p => p.IsExecutable && !comparer.Equals(p.ProjectPath, project.ProjectPath)).ToList();
        var result = new List<EfProject>();
        result.AddRange(apps.Where(References).OrderByDescending(p => p.ReferencesEfDesign).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
        if (project.IsExecutable)
        {
            result.Insert(0, project);
        }

        result.AddRange(apps.Where(a => !result.Contains(a)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
        if (!result.Contains(project))
        {
            result.Add(project);
        }

        return result;
    }
}
