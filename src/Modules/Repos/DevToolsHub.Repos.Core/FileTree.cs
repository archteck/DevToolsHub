namespace DevToolsHub.Repos.Core;

/// <summary>A line of a tree of files: a folder, or the file at <see cref="Index"/> of the list it was made from.</summary>
/// <param name="Path">The whole path of the folder, or of the file.</param>
/// <param name="Name">What the line shows: the folders that only have another folder come together, as "src/Shop/Cart".</param>
/// <param name="Index">-1 for a folder.</param>
public sealed record FileTreeLine(string Path, string Name, int Depth, int Index)
{
    public bool IsFolder => Index < 0;
}

/// <summary>Files by folder, as GitHub shows them: in each folder the folders first, then the files, both by name.</summary>
public static class FileTree
{
    public static IReadOnlyList<FileTreeLine> Build(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var root = new Folder(string.Empty);
        for (var i = 0; i < paths.Count; i++)
        {
            var parts = paths[i].Split('/');
            var folder = root;
            foreach (var part in parts[..^1])
            {
                if (!folder.Folders.TryGetValue(part, out var next))
                {
                    folder.Folders[part] = next = new Folder(folder.Path.Length == 0 ? part : $"{folder.Path}/{part}");
                }

                folder = next;
            }

            folder.Files.Add((parts[^1], i));
        }

        var lines = new List<FileTreeLine>();
        Write(root, 0);
        return lines;

        void Write(Folder folder, int depth)
        {
            foreach (var (first, child) in folder.Folders.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Key, StringComparer.Ordinal))
            {
                var (name, inner) = (first, child);
                while (inner is { Files.Count: 0, Folders.Count: 1 })
                {
                    (var part, inner) = inner.Folders.First();
                    name += "/" + part;
                }

                lines.Add(new FileTreeLine(inner.Path, name, depth, -1));
                Write(inner, depth + 1);
            }

            lines.AddRange(folder.Files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Index).Select(f => new FileTreeLine(paths[f.Index], f.Name, depth, f.Index)));
        }
    }

    private sealed class Folder(string path)
    {
        public string Path { get; } = path;

        public Dictionary<string, Folder> Folders { get; } = new(StringComparer.Ordinal);

        public List<(string Name, int Index)> Files { get; } = [];
    }
}
