namespace DevToolsHub.Repos.Core;

/// <summary>Walks a folder of repositories, skipping build output, dependencies and git's own folder.</summary>
public static class FolderWalker
{
    /// <summary>Folders never worth looking into.</summary>
    public static readonly IReadOnlySet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", ".vscode", "bin", "obj", "node_modules", "packages", "TestResults", "artifacts",
        "wwwroot", "dist", ".nuget", "coverage", "coveragereport", ".angular", "bower_components",
    };

    /// <summary>The files under <paramref name="root"/> that <paramref name="wanted"/> accepts (by file name).</summary>
    public static IEnumerable<string> Files(string root, Func<string, bool> wanted, int maxDepth = 12, CancellationToken cancellationToken = default) =>
        Files(root, wanted, SkippedFolders, maxDepth, cancellationToken);

    /// <summary>The same, leaving out only the folders named in <paramref name="skipped"/>.</summary>
    public static IEnumerable<string> Files(string root, Func<string, bool> wanted, IReadOnlySet<string> skipped, int maxDepth, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        ArgumentNullException.ThrowIfNull(wanted);
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (folder, depth) = pending.Pop();
            string[] files;
            string[] folders;
            try
            {
                files = Directory.GetFiles(folder);
                folders = depth < maxDepth ? Directory.GetDirectories(folder) : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (wanted(Path.GetFileName(file)))
                {
                    yield return file;
                }
            }

            foreach (var child in folders.OrderDescending(StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(child);
                if (!skipped.Contains(name) && !IsLink(child))
                {
                    pending.Push((child, depth + 1));
                }
            }
        }
    }

    /// <summary>
    /// The git repositories under <paramref name="root"/> (the root itself included): folders with a .git folder
    /// or file. A repository's own folders aren't searched further, so submodules count as part of it.
    /// </summary>
    public static IReadOnlyList<string> Repositories(string root, int maxDepth = 5, CancellationToken cancellationToken = default)
    {
        var found = new List<string>();
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((Path.GetFullPath(root), 0));
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (folder, depth) = pending.Pop();
            var git = Path.Combine(folder, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                found.Add(folder);
                continue;
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            string[] children;
            try
            {
                children = Directory.GetDirectories(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children.OrderDescending(StringComparer.OrdinalIgnoreCase))
            {
                if (!SkippedFolders.Contains(Path.GetFileName(child)) && !IsLink(child))
                {
                    pending.Push((child, depth + 1));
                }
            }
        }

        return [.. found.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The repository a path is in (the nearest folder up with .git), or null.</summary>
    public static string? RepositoryOf(string path, string? stopAt = null)
    {
        var folder = File.Exists(path) ? Path.GetDirectoryName(path) : path;
        while (!string.IsNullOrEmpty(folder))
        {
            var git = Path.Combine(folder, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return folder;
            }

            if (stopAt is not null && string.Equals(Path.TrimEndingDirectorySeparator(folder), Path.TrimEndingDirectorySeparator(stopAt), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            folder = Path.GetDirectoryName(folder);
        }

        return null;
    }

    /// <summary>A path shown relative to the scanned folder, with forward slashes.</summary>
    public static string Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative == "." ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) : relative.Replace('\\', '/');
    }

    internal static bool IsLink(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
