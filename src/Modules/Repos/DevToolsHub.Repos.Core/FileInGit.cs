using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Repos.Core;

/// <summary>A file as it is in a branch, a tag or a commit, written as git writes it: "main:docs/openapi.json".</summary>
/// <param name="Path">From the folder of the repository, with forward slashes.</param>
public sealed partial record FileInGit(string Version, string Path)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    public override string ToString() => $"{Version}:{Path}";

    /// <summary>Null for paths (C:\openapi.json too) and addresses.</summary>
    public static FileInGit? TryParse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Pattern().Match(text.Trim()) is { Success: true } match ? new(match.Groups["version"].Value, match.Groups["path"].Value) : null;
    }

    /// <summary>The same file in the main branch of its repository.</summary>
    /// <exception cref="InvalidDataException">There is no such thing: the message says why.</exception>
    public static async Task<FileInGit> OnMainAsync(IGitRunner git, string file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(git);
        file = System.IO.Path.GetFullPath(file);
        var repository = FolderWalker.RepositoryOf(file) ?? throw new InvalidDataException($"{System.IO.Path.GetFileName(file)} isn't in a git repository.");
        var branches = await new GitRepositories(git).BranchesAsync(repository, cancellationToken).ConfigureAwait(false);
        return branches.DefaultBranch is { } main ? new(main, System.IO.Path.GetRelativePath(repository, file).Replace('\\', '/'))
            : throw new InvalidDataException(branches.Error ?? $"{System.IO.Path.GetFileName(repository)} has no main branch.");
    }

    /// <summary>What the file has in that version. It is only read: the files on disk stay as they are.</summary>
    /// <param name="near">A file or folder of the repository.</param>
    /// <exception cref="InvalidDataException">It isn't there: the message says why.</exception>
    public async Task<byte[]> ReadAsync(IGitRunner git, string near, int maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(git);
        var repository = FolderWalker.RepositoryOf(near) ?? throw new InvalidDataException($"{near} isn't in a git repository.");
        var found = await git.RunAsync(repository, ["rev-parse", "--verify", "--quiet", $"{Version}^{{commit}}"], s_timeout, cancellationToken).ConfigureAwait(false);
        if (found is not { Success: true })
        {
            throw new InvalidDataException(found is null ? "git isn't installed, or isn't on PATH." : $"{System.IO.Path.GetFileName(repository)} has no branch, tag or commit called {Version}.");
        }

        var text = await git.RunLimitedAsync(repository, ["cat-file", "blob", $"{found.Output.Trim()}:{Path}"], s_timeout, maxBytes, cancellationToken).ConfigureAwait(false);
        return text is not { Success: true } ? throw new InvalidDataException($"{Path} isn't in git in {Version}.")
            : text.Truncated ? throw new InvalidDataException($"{Path} is too large in {Version}.")
            : Encoding.UTF8.GetBytes(text.Output);
    }

    // At least two characters before the colon, or it is a drive; no "//" after it, or it is an address; no "-" first, or git takes it as an option.
    [GeneratedRegex(@"^(?<version>[^\s:\\\-][^\s:\\]+):(?<path>[^/\\\s:][^:]*)$")]
    private static partial Regex Pattern();
}
