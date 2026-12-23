using System.Formats.Tar;

namespace DevToolsHub.Repos.Core;

/// <summary>
/// The code of a folder as it was where its branches left the main one, in a temporary folder that Dispose deletes. Only the
/// repositories with changes are there, in the same places. The repositories themselves aren't touched: git reads the old files
/// into an archive (rev-parse, for-each-ref, merge-base, diff, ls-files, ls-tree and archive).
/// </summary>
/// <param name="Folder">Stands for the folder that was asked for.</param>
/// <param name="Changed">The repositories that are there.</param>
/// <param name="Same">The ones where this code didn't change.</param>
/// <param name="Bases">What they are compared with, such as "origin/main".</param>
/// <param name="Notices">What couldn't be compared.</param>
public sealed record CodeAtMain(string Folder, IReadOnlyList<string> Changed, IReadOnlyList<string> Same, IReadOnlyList<string> Bases, IReadOnlyList<string> Notices) : IDisposable
{
    private const string LastCommit = "the last commit";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);
    private static readonly HashSet<string> s_wanted = new(StringComparer.OrdinalIgnoreCase) { ".cs", ".razor", ".cshtml", ".csproj", ".props", ".targets" };

    private string Temporary { get; init; } = string.Empty;

    public static async Task<CodeAtMain> ReadAsync(IGitRunner git, string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(git);
        folder = Path.GetFullPath(folder);
        var around = FolderWalker.RepositoryOf(folder);
        var repositories = around is null ? await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false) : [around];
        var top = around ?? folder;
        var temporary = Directory.CreateTempSubdirectory("DevToolsHub-main-").FullName;
        List<string> changed = [], same = [], bases = [], notices = [];
        try
        {
            foreach (var repository in repositories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (commit, name) = await BaseAsync(git, repository, cancellationToken).ConfigureAwait(false);
                if (commit is null)
                {
                    notices.Add($"{Path.GetFileName(repository)} can't be compared: {name}");
                }
                else if (!await HasChangesAsync(git, repository, commit, cancellationToken).ConfigureAwait(false))
                {
                    same.Add(repository);
                }
                else if (await CopyAsync(git, repository, commit, Path.Combine(temporary, "code", Path.GetRelativePath(top, repository)), temporary, cancellationToken).ConfigureAwait(false) is { } problem)
                {
                    notices.Add($"{Path.GetFileName(repository)} can't be compared: {problem}");
                }
                else
                {
                    changed.Add(repository);
                    bases.Add(name);
                    if (name == LastCommit)
                    {
                        notices.Add($"{Path.GetFileName(repository)} has no main branch: it is compared with its last commit.");
                    }
                }
            }

            var stands = Path.GetFullPath(Path.Combine(temporary, "code", Path.GetRelativePath(top, folder)));
            Directory.CreateDirectory(stands);
            return new CodeAtMain(stands, changed, same, [.. bases.Distinct(StringComparer.Ordinal)], notices) { Temporary = temporary };
        }
        catch
        {
            Delete(temporary);
            throw;
        }
    }

    public void Dispose() => Delete(Temporary);

    private static void Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An antivirus may have a file open: the system cleans its temporary folder.
        }
    }

    /// <summary>The commit to compare with and what to call it; without a commit, why there is none.</summary>
    private static async Task<(string? Commit, string Name)> BaseAsync(IGitRunner git, string repository, CancellationToken cancellationToken)
    {
        var head = await git.RunAsync(repository, ["rev-parse", "--verify", "--quiet", "HEAD^{commit}"], s_timeout, cancellationToken).ConfigureAwait(false);
        if (head is not { Success: true })
        {
            return (null, head is null ? "git isn't installed, or isn't on PATH." : "it has no commits yet.");
        }

        var branches = await new GitRepositories(git).BranchesAsync(repository, cancellationToken).ConfigureAwait(false);
        if (branches.Branches.FirstOrDefault(b => b.Name == branches.DefaultBranch) is { } main)
        {
            var common = await git.RunAsync(repository, ["merge-base", "HEAD", main.FullRef], s_timeout, cancellationToken).ConfigureAwait(false);
            if (common is { Success: true })
            {
                return (common.Output.Trim(), main.Name);
            }
        }

        return (head.Output.Trim(), LastCommit);
    }

    private static async Task<bool> HasChangesAsync(IGitRunner git, string repository, string commit, CancellationToken cancellationToken)
    {
        var diff = await git.RunAsync(repository, ["diff", "--name-only", "--no-ext-diff", "--no-renames", "-z", commit, "--"], s_timeout, cancellationToken).ConfigureAwait(false);
        var added = await git.RunAsync(repository, ["ls-files", "--others", "--exclude-standard", "-z"], s_timeout, cancellationToken).ConfigureAwait(false);

        // A submodule shows by its folder, which has no extension: it may have code.
        return diff is not { Success: true } || added is not { Success: true }
            || (diff.Output + added.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries).Any(f => s_wanted.Contains(Path.GetExtension(f)) || Directory.Exists(Path.Combine(repository, f)));
    }

    /// <summary>Writes the code of a commit in <paramref name="target"/>. Null when it worked, or why not.</summary>
    private static async Task<string?> CopyAsync(IGitRunner git, string repository, string commit, string target, string temporary, CancellationToken cancellationToken)
    {
        var tree = await git.RunAsync(repository, ["ls-tree", "-r", "-z", "--full-tree", commit], s_timeout, cancellationToken).ConfigureAwait(false);
        if (tree is not { Success: true })
        {
            return tree?.FirstLine ?? "git didn't answer.";
        }

        // "100644 blob <hash>\tsrc/Program.cs"; 160000 is a submodule.
        var entries = tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('\t', 2)).Where(e => e.Length == 2).Select(e => (Mode: e[0].Split(' ')[0], Name: e[1])).ToList();
        var files = entries.Where(e => e.Mode.StartsWith("100", StringComparison.Ordinal) && s_wanted.Contains(Path.GetExtension(e.Name))).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        Directory.CreateDirectory(target);
        if (files.Count > 0)
        {
            // git doesn't accept a pattern that finds nothing.
            var patterns = files.Select(f => ":(icase)*" + Path.GetExtension(f).ToLowerInvariant()).Distinct(StringComparer.Ordinal);
            var archive = Path.Combine(temporary, "archive.tar");
            var made = await git.RunAsync(repository, ["archive", "--format=tar", "--output=" + archive, commit, "--", .. patterns], s_timeout, cancellationToken).ConfigureAwait(false);
            if (made is not { Success: true })
            {
                return made?.FirstLine ?? "git didn't answer.";
            }

            await ExtractAsync(archive, target, files, cancellationToken).ConfigureAwait(false);
            File.Delete(archive);
            if (files.Count > 0)
            {
                return $".gitattributes leaves {files.First()} out of what git exports.";
            }
        }

        // The archive has no submodules: the code they have now stands for what they had.
        foreach (var module in entries.Where(e => e.Mode == "160000").Select(e => Path.Combine(repository, e.Name)).Where(Directory.Exists))
        {
            foreach (var file in FolderWalker.Files(module, f => s_wanted.Contains(Path.GetExtension(f)), cancellationToken: cancellationToken))
            {
                var copy = Path.Combine(target, Path.GetRelativePath(repository, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy, overwrite: true);
            }
        }

        return null;
    }

    /// <summary>Writes the files of the archive, and takes them out of <paramref name="files"/>.</summary>
    private static async Task ExtractAsync(string archive, string target, HashSet<string> files, CancellationToken cancellationToken)
    {
        var inside = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        using var stream = File.OpenRead(archive);
        using var reader = new TarReader(stream);
        while (await reader.GetNextEntryAsync(cancellationToken: cancellationToken).ConfigureAwait(false) is { } entry)
        {
            var path = Path.GetFullPath(Path.Combine(target, entry.Name));
            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && files.Contains(entry.Name) && path.StartsWith(inside, StringComparison.Ordinal))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await entry.ExtractToFileAsync(path, overwrite: true, cancellationToken).ConfigureAwait(false);
                files.Remove(entry.Name);
            }
        }
    }
}
