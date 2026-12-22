namespace DevToolsHub.Repos.Core;

/// <summary>A bin or obj folder of a project, with how much it holds.</summary>
public sealed record BuildFolder(string Path, string Project, long Bytes, int Files, DateTime LastWrite)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

public sealed record BuildFolderScan(IReadOnlyList<BuildFolder> Folders, IReadOnlyList<string> KeptByGit);

/// <summary>
/// Finds and deletes the bin and obj folders of the workspace's projects. Only a folder right next to a project file
/// counts, never a link, and never one with files git keeps (old projects with their DLLs in bin).
/// </summary>
public sealed class BuildOutput(IGitRunner git)
{
    private static readonly string[] s_names = ["bin", "obj"];

    private static bool IsProject(string name) => Path.GetExtension(name).ToUpperInvariant() is ".CSPROJ" or ".FSPROJ" or ".VBPROJ";

    public async Task<BuildFolderScan> ScanAsync(string root, CancellationToken cancellationToken = default)
    {
        var folders = new List<BuildFolder>();
        var kept = new List<string>();
        var projects = await Task.Run(() => FolderWalker.Files(root, IsProject, cancellationToken: cancellationToken)
            .DistinctBy(p => Path.GetDirectoryName(p), StringComparer.Ordinal).ToList(), cancellationToken).ConfigureAwait(false);
        foreach (var project in projects)
        {
            var home = Path.GetDirectoryName(project)!;
            foreach (var path in Candidates(home))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await HasTrackedFilesAsync(path, cancellationToken).ConfigureAwait(false)
                    || await Task.Run(() => HasRepository(path), cancellationToken).ConfigureAwait(false))
                {
                    kept.Add(path);
                    continue;
                }

                folders.Add(await Task.Run(() => Measure(path, project, cancellationToken), cancellationToken).ConfigureAwait(false));
            }
        }

        return new BuildFolderScan([.. folders.OrderByDescending(f => f.Bytes)], kept);
    }

    /// <summary>
    /// Deletes one folder. Everything is checked again first, since the scan may be old. Null when it is gone,
    /// otherwise why not (a file in use: the app or Visual Studio is open).
    /// </summary>
    public async Task<string?> DeleteAsync(BuildFolder folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!Directory.Exists(folder.Path))
        {
            return null;
        }

        var home = Path.GetDirectoryName(folder.Path);
        if (home is null || !s_names.Contains(folder.Name, StringComparer.OrdinalIgnoreCase) || FolderWalker.IsLink(folder.Path)
            || !Directory.EnumerateFiles(home).Any(f => IsProject(Path.GetFileName(f))))
        {
            return "it isn't the output of a project any more";
        }

        if (await HasTrackedFilesAsync(folder.Path, cancellationToken).ConfigureAwait(false))
        {
            return "git keeps files in it";
        }

        if (await Task.Run(() => HasRepository(folder.Path), cancellationToken).ConfigureAwait(false))
        {
            return "it has a git repository of its own inside";
        }

        try
        {
            await Task.Run(() => Directory.Delete(folder.Path, recursive: true), cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    private static IEnumerable<string> Candidates(string home)
    {
        try
        {
            return [.. Directory.GetDirectories(home).Where(d => s_names.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase) && !FolderWalker.IsLink(d))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>True when git keeps a file in the folder, or can't say so inside a repository.</summary>
    private async Task<bool> HasTrackedFilesAsync(string path, CancellationToken cancellationToken)
    {
        if (FolderWalker.RepositoryOf(path) is null)
        {
            return false;
        }

        var result = await git.RunAsync(Path.GetDirectoryName(path)!, ["ls-files", "--", Path.GetFileName(path)], TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
        return result is not { Success: true } || result.Output.Trim().Length > 0;
    }

    /// <summary>True when a repository was cloned inside the folder: the one around it doesn't list those files.</summary>
    private static bool HasRepository(string path)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateFileSystemEntries(path, ".git", options).Any();
    }

    private static BuildFolder Measure(string path, string project, CancellationToken cancellationToken)
    {
        long bytes = 0;
        var files = 0;
        var last = DateTime.MinValue;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                bytes += file.Length;
                files++;
                last = file.LastWriteTime > last ? file.LastWriteTime : last;
            }
            catch (IOException)
            {
                // Gone while counting: a build is running.
            }
        }

        return new BuildFolder(path, project, bytes, files, files == 0 ? Directory.GetLastWriteTime(path) : last);
    }
}
