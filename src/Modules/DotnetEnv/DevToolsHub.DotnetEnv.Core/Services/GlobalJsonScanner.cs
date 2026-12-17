namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>Finds the global.json files under a folder, skipping build output and tool folders.</summary>
public static class GlobalJsonScanner
{
    private static readonly HashSet<string> s_skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "packages", "artifacts", "TestResults",
    };

    public static IReadOnlyList<string> Scan(string root, int maxDepth = 6, CancellationToken ct = default)
    {
        var found = new List<string>();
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
            var candidate = Path.Combine(dir, GlobalJsonReader.FileName);
            if (File.Exists(candidate))
            {
                found.Add(candidate);
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(dir, "*", options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                // Hidden folders (.git, .vs, .idea, …) and output folders never hold a project's own global.json.
                if (name.StartsWith('.') || s_skipped.Contains(name) || IsLink(child))
                {
                    continue;
                }

                pending.Push((child, depth + 1));
            }
        }

        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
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
