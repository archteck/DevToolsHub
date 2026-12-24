using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Repos.Core;

/// <summary>A solution and the projects it lists.</summary>
/// <param name="Path">The .slnx, .sln or .slnf, in full.</param>
/// <param name="Projects">The .csproj, .fsproj and .vbproj files that exist, in full and in its order.</param>
/// <param name="Missing">What it lists and isn't there, as it says it.</param>
/// <param name="Error">Why the file couldn't be read, or null.</param>
public sealed record SolutionProjects(string Path, IReadOnlyList<string> Projects, IReadOnlyList<string> Missing, string? Error)
{
    public string Folder => System.IO.Path.GetDirectoryName(Path)!;

    /// <summary>The solution a .slnf filters, or the file itself: what dotnet and Test coverage open.</summary>
    public string FullPath { get; init; } = Path;

    /// <summary>Its folder, and the ones of its projects that are somewhere else.</summary>
    public IReadOnlyList<string> Folders
    {
        get
        {
            var folders = new List<string> { Folder };
            foreach (var folder in Projects.Select(p => System.IO.Path.GetDirectoryName(p)!).OrderBy(f => f.Length))
            {
                if (!folders.Exists(f => Workspace.IsIn(folder, f)))
                {
                    folders.Add(folder);
                }
            }

            return folders;
        }
    }

    /// <summary>
    /// The project of the solution a file belongs to: the nearest one above it. <c>IsForeign</c> when the nearest is a project
    /// the solution doesn't have; without any project it is a file of the solution as a whole.
    /// </summary>
    public (string? Project, bool IsForeign) ProjectOf(string file)
    {
        for (var folder = System.IO.Path.GetDirectoryName(file); folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
        {
            if (Projects.FirstOrDefault(p => Workspace.SamePath(System.IO.Path.GetDirectoryName(p), folder)) is { } own)
            {
                return (own, false);
            }

            try
            {
                if (Directory.EnumerateFiles(folder).Any(ProjectInventory.IsProjectFile))
                {
                    return (null, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (null, false);
            }

            if (Workspace.SamePath(folder, Folder))
            {
                break;
            }
        }

        return (null, false);
    }

    public static bool IsSolution(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return Has(fileName, ".slnx") || Has(fileName, ".sln") || Has(fileName, ".slnf");
    }

    /// <summary>The solutions under a folder, the nearest first. A .sln next to a .slnx with the same name is left out.</summary>
    public static IReadOnlyList<string> In(string folder, CancellationToken cancellationToken = default)
    {
        var solutions = FolderWalker.Files(folder, IsSolution, cancellationToken: cancellationToken).ToList();
        var converted = solutions.Where(s => Has(s, ".slnx")).Select(s => System.IO.Path.ChangeExtension(s, null)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        solutions.RemoveAll(s => Has(s, ".sln") && converted.Contains(System.IO.Path.ChangeExtension(s, null)));
        return [.. solutions.OrderBy(t => Has(t, ".slnf")).ThenBy(t => t.Count(c => c == System.IO.Path.DirectorySeparatorChar)).ThenBy(t => t, StringComparer.OrdinalIgnoreCase)];
    }

    public static SolutionProjects Read(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        try
        {
            var (folder, full, listed) = Listed(path);
            var projects = new List<string>();
            var missing = new List<string>();
            foreach (var name in listed.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // Web sites are in a .sln by their address, and other kinds of project (.sqlproj, .esproj) have no .NET code.
                if (name.Contains("://", StringComparison.Ordinal) || !ProjectInventory.IsProjectFile(name))
                {
                    continue;
                }

                var project = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, name.Replace('\\', '/')));
                if (File.Exists(project))
                {
                    projects.Add(project);
                }
                else
                {
                    missing.Add(name);
                }
            }

            return new SolutionProjects(path, projects, missing, null) { FullPath = full };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or JsonException or InvalidOperationException or ArgumentException)
        {
            return new SolutionProjects(path, [], [], ex.Message);
        }
    }

    private static (string Folder, string FullPath, IEnumerable<string> Projects) Listed(string path)
    {
        var folder = System.IO.Path.GetDirectoryName(path)!;
        if (Has(path, ".slnf"))
        {
            // The projects of a filter are written from the folder of its solution.
            using var filter = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var solution = filter.RootElement.GetProperty("solution"u8);
            var of = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, solution.GetProperty("path"u8).GetString()!.Replace('\\', '/')));
            return (System.IO.Path.GetDirectoryName(of)!, of, [.. solution.GetProperty("projects"u8).EnumerateArray().Select(p => p.GetString()).OfType<string>()]);
        }

        return (folder, path, Has(path, ".slnx")
            ? [.. XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "Project").Select(e => (string?)e.Attribute("Path")).OfType<string>()]
            : SolutionFiles.Read(path).Projects);
    }

    private static bool Has(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
