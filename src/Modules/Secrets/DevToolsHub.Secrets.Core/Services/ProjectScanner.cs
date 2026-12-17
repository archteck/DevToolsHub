using System.Xml;
using System.Xml.Linq;
using DevToolsHub.Secrets.Core.Models;

namespace DevToolsHub.Secrets.Core.Services;

/// <summary>Finds project files under a folder and the UserSecretsId each one uses.</summary>
public static class ProjectScanner
{
    public const string PropertyName = "UserSecretsId";

    private static readonly HashSet<string> s_projectExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".csproj", ".fsproj", ".vbproj",
    };

    private static readonly HashSet<string> s_skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "packages", "artifacts", "TestResults",
    };

    public static IReadOnlyList<SecretsProject> Scan(string root, int maxDepth = 8, CancellationToken ct = default)
    {
        var found = new List<SecretsProject>();
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return found;
        }

        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false };
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((Path.GetFullPath(root), 0));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*proj", options))
                {
                    if (s_projectExtensions.Contains(Path.GetExtension(file)))
                    {
                        found.Add(Read(file));
                    }
                }

                if (depth >= maxDepth)
                {
                    continue;
                }

                foreach (var child in Directory.EnumerateDirectories(dir, "*", options))
                {
                    var name = Path.GetFileName(child);
                    // Hidden folders (.git, .vs, .idea, …), output folders and links never hold a project we want.
                    if (name.StartsWith('.') || s_skipped.Contains(name) || IsLink(child))
                    {
                        continue;
                    }

                    pending.Push((child, depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip folders we can't read.
            }
        }

        found.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.ProjectPath, b.ProjectPath));
        return found;
    }

    /// <summary>
    /// The project's UserSecretsId: from the project file itself, or else from the nearest Directory.Build.props,
    /// which MSBuild imports before the project body.
    /// </summary>
    public static SecretsProject Read(string projectPath)
    {
        projectPath = Path.GetFullPath(projectPath);
        var own = ReadProperty(projectPath);
        if (own.Value is not null || own.Error is not null)
        {
            return Build(projectPath, own.Value, projectPath, own.Error);
        }

        var props = FindDirectoryBuildProps(Path.GetDirectoryName(projectPath));
        if (props is null)
        {
            return new SecretsProject(projectPath, null, null);
        }

        var inherited = ReadProperty(props);
        return inherited.Value is null && inherited.Error is null
            ? new SecretsProject(projectPath, null, null)
            : Build(projectPath, inherited.Value, props, inherited.Error);
    }

    private static SecretsProject Build(string projectPath, string? value, string source, string? error)
    {
        if (error is not null)
        {
            return new SecretsProject(projectPath, null, source, error);
        }

        string? problem = null;
        if (value!.Contains("$(", StringComparison.Ordinal))
        {
            problem = $"The {PropertyName} is an MSBuild expression ({value}); the app can't work out its value.";
        }
        else if (!UserSecretsPaths.IsValidId(value))
        {
            problem = $"'{value}' can't be a folder name, so it isn't a usable {PropertyName}.";
        }

        return new SecretsProject(projectPath, value, source, problem);
    }

    private static string? FindDirectoryBuildProps(string? dir)
    {
        while (!string.IsNullOrEmpty(dir))
        {
            var candidate = Path.Combine(dir, "Directory.Build.props");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    private static (string? Value, string? Error) ReadProperty(string path)
    {
        try
        {
            var doc = XDocument.Load(path);
            var value = doc.Root?
                .Elements().Where(e => e.Name.LocalName == "PropertyGroup")
                .Elements().Where(e => e.Name.LocalName == PropertyName)
                .Select(e => e.Value.Trim())
                .LastOrDefault(v => v.Length > 0);
            return (value, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return (null, $"Couldn't read {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    private static bool IsLink(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).LinkTarget is not null;
        }
        catch (IOException)
        {
            return true;
        }
    }
}
