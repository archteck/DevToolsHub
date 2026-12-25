using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DevToolsHub.Repos.Core;

/// <summary>A file of a commit on GitHub.</summary>
/// <param name="Id">The same id is the same text, in any branch.</param>
/// <param name="Text">Null when it couldn't be read: too big, not text, or no answer.</param>
public sealed record RemoteFile(string Path, string Id, string? Text);

/// <summary>Reads some files of many commits on GitHub, without cloning.</summary>
internal sealed class RemoteFiles(IGitHubCli gh)
{
    private const int FilesAtOnce = 40;
    private const int FewFiles = 5;
    private const int RequestsAtOnce = 6;
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    private readonly GitHubGraph _graph = new(gh);

    public static bool IsId(string? id) => id is { Length: >= 40 } && id.All(char.IsAsciiHexDigit);

    /// <summary>The texts of files by their id, as b0, b1... The ids are checked to be only hexadecimal.</summary>
    private static string FilesQuery(string[] ids)
    {
        var query = new StringBuilder("query($owner: String!, $name: String!) { repository(owner: $owner, name: $name) {");
        for (var i = 0; i < ids.Length; i++)
        {
            query.Append(CultureInfo.InvariantCulture, $" b{i}: object(oid: \"{ids[i]}\") {{ ... on Blob {{ text isTruncated }} }}");
        }

        return query.Append(" } }").ToString();
    }

    /// <summary>
    /// What <paramref name="read"/> makes of the wanted files of each commit. The branches of a repository share most of their
    /// files, so each text is asked once. A commit GitHub gave nothing about comes back as <paramref name="unread"/>.
    /// </summary>
    /// <param name="read">Gets the files, and whether the list of them is incomplete. Several run at the same time.</param>
    /// <param name="progress">How many repositories are done.</param>
    public async Task<(IReadOnlyDictionary<string, T> ByCommit, GitHubProblem? Problem)> ReadAsync<T>(
        IReadOnlyList<(string Repository, IReadOnlyList<string> Commits)> wanted, Func<string, bool> isWanted, T unread, Func<IReadOnlyList<RemoteFile>, bool, T> read,
        IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        var found = new Dictionary<string, T>(StringComparer.Ordinal);
        GitHubProblem? stopped = null;
        var done = 0;
        using var slots = new SemaphoreSlim(RequestsAtOnce);
        await Task.WhenAll(wanted.Select(async w =>
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref stopped) is not null)
                {
                    return;
                }

                var commits = w.Commits.Distinct(StringComparer.Ordinal).Where(IsId).ToList();
                var (files, problem) = await OneAsync(w.Repository, commits, isWanted, cancellationToken).ConfigureAwait(false);
                if (problem is { StopsEverything: true })
                {
                    Volatile.Write(ref stopped, problem);
                }

                var results = commits.ConvertAll(c => (Commit: c, Result: files.TryGetValue(c, out var f) ? read(f.Files, f.IsPartial) : unread));
                lock (found)
                {
                    foreach (var (commit, result) in results)
                    {
                        found[commit] = result;
                    }

                    progress?.Report(++done);
                }
            }
            finally
            {
                slots.Release();
            }
        })).ConfigureAwait(false);
        return (found, stopped);
    }

    private async Task<(Dictionary<string, (List<RemoteFile> Files, bool IsPartial)> Read, GitHubProblem? Problem)> OneAsync(
        string repository, List<string> commits, Func<string, bool> isWanted, CancellationToken cancellationToken)
    {
        var trees = new Dictionary<string, (List<(string Path, string Id)> Files, bool IsPartial)>(StringComparer.Ordinal);
        foreach (var commit in commits)
        {
            var result = await gh.RunAsync(["api", $"repos/{repository}/git/trees/{commit}?recursive=1"], s_timeout, cancellationToken).ConfigureAwait(false);
            if (result is not { Success: true } || GitHubGraph.Parse(result.Output) is not { ValueKind: JsonValueKind.Object } tree || !tree.TryGetProperty("tree", out var entries))
            {
                var problem = GitHubProblem.Of(result);
                if (problem.StopsEverything)
                {
                    return ([], problem);
                }

                continue;
            }

            var files = entries.EnumerateArray().Where(e => PullRequestReader.Text(e, "type") == "blob")
                .Select(e => (Path: PullRequestReader.Text(e, "path") ?? string.Empty, Id: PullRequestReader.Text(e, "sha") ?? string.Empty))
                .Where(f => IsId(f.Id) && isWanted(f.Path)).ToList();
            trees[commit] = (files, PullRequestReader.Flag(tree, "truncated"));
        }

        var texts = new Dictionary<string, string?>(StringComparer.Ordinal);
        var waiting = new Queue<string[]>(trees.Values.SelectMany(t => t.Files).Select(f => f.Id).Distinct(StringComparer.Ordinal).Chunk(FilesAtOnce));
        while (waiting.TryDequeue(out var chunk))
        {
            var (data, _, problem) = await _graph.QueryAsync(FilesQuery(chunk), ["-f", "owner=" + repository.Split('/')[0], "-f", "name=" + repository.Split('/')[1]], cancellationToken).ConfigureAwait(false);
            if (data is not { } answer || PullRequestReader.Object(answer, "repository") is not { } holder)
            {
                // GitHub gives up on an answer that is too big, such as many lock files at once: fewer at a time may do.
                var isTooMuch = problem is { Status: >= 500 };
                if (isTooMuch && chunk.Length > FewFiles)
                {
                    foreach (var few in chunk.Chunk(FewFiles))
                    {
                        waiting.Enqueue(few);
                    }
                }
                else if (!isTooMuch && problem is { StopsEverything: true })
                {
                    return ([], problem);
                }

                continue;
            }

            for (var i = 0; i < chunk.Length; i++)
            {
                texts[chunk[i]] = PullRequestReader.Object(holder, $"b{i}") is { } file && !PullRequestReader.Flag(file, "isTruncated") ? PullRequestReader.Text(file, "text") : null;
            }
        }

        return (trees.ToDictionary(t => t.Key, t => (t.Value.Files.ConvertAll(f => new RemoteFile(f.Path, f.Id, texts.GetValueOrDefault(f.Id))), t.Value.IsPartial), StringComparer.Ordinal), null);
    }
}
