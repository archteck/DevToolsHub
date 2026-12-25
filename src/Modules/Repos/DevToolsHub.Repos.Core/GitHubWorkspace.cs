namespace DevToolsHub.Repos.Core;

/// <summary>A repository in the workspace folder and what it is called on GitHub.</summary>
public sealed record LocalRepository(string Path, string Repository);

/// <summary>Which repositories of the workspace come from GitHub.</summary>
public static class GitHubWorkspace
{
    public static async Task<IReadOnlyList<LocalRepository>> FindAsync(string? folder, IGitRunner git, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(git);
        if (folder is null || !Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            var paths = await Task.Run(() => FolderWalker.Repositories(folder, cancellationToken: cancellationToken), cancellationToken).ConfigureAwait(false);
            var found = new List<LocalRepository>();
            foreach (var chunk in paths.Chunk(8))
            {
                var names = await Task.WhenAll(chunk.Select(async path =>
                    await git.RunAsync(path, ["remote", "get-url", "origin"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false) is { Success: true } r
                        ? PullRequestReader.RepositoryOf(r.Output) : null)).ConfigureAwait(false);
                found.AddRange(chunk.Zip(names).Where(x => x.Second is not null).Select(x => new LocalRepository(x.First, x.Second!)));
            }

            return found;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
