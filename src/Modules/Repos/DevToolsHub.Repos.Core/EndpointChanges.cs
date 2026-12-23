namespace DevToolsHub.Repos.Core;

/// <summary>What happened to an endpoint. In the order of what needs a look first.</summary>
public enum EndpointChangeKind
{
    /// <summary>It is there in both, and now it asks for less.</summary>
    LessProtected,
    New,
    Removed,

    /// <summary>It asks for something else: another role, another policy, or a login where there was none.</summary>
    Changed,
}

/// <param name="App">The app it is in, or was in.</param>
/// <param name="Endpoint">As it is now; as it was when it was removed.</param>
/// <param name="Before">As it was; null when it is new or was removed.</param>
public sealed record EndpointChange(EndpointChangeKind Kind, EndpointApp App, EndpointInfo Endpoint, EndpointInfo? Before);

/// <summary>The endpoints a branch adds, removes, or protects in another way.</summary>
/// <param name="Bases">What the code is compared with, such as "origin/main". Empty when no code changed.</param>
/// <param name="Notices">What couldn't be compared, or to keep in mind.</param>
/// <param name="Root">The folder that the files of the removed endpoints were read from. It isn't there any more.</param>
public sealed record EndpointChanges(IReadOnlyList<EndpointChange> Changes, IReadOnlyList<string> Bases, IReadOnlyList<string> Notices, string Root)
{
    /// <summary>Compares what a scan found with the same folder where the branches left the main one.</summary>
    public static async Task<EndpointChanges> ReadAsync(IGitRunner git, string folder, EndpointScan now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(now);
        using var main = await CodeAtMain.ReadAsync(git, folder, cancellationToken).ConfigureAwait(false);
        var before = await Task.Run(() => EndpointMap.Scan(main.Folder, cancellationToken), cancellationToken).ConfigureAwait(false);
        var notices = main.Notices.ToList();

        // An app outside git, or in a repository that couldn't be read, isn't new: nothing is known about it.
        var compared = new EndpointScan([.. now.Apps.Where(a => FolderWalker.RepositoryOf(a.ProjectPath) is { } repository && main.Changed.Contains(repository, StringComparer.OrdinalIgnoreCase))], []);
        var outside = now.Apps.Count(a => FolderWalker.RepositoryOf(a.ProjectPath) is null);
        if (outside > 0)
        {
            notices.Add($"{outside} {(outside == 1 ? "app isn't" : "apps aren't")} in a git repository: not compared.");
        }

        return new EndpointChanges(Compare(compared, Path.GetFullPath(folder), before, main.Folder, notices), main.Bases, notices, main.Folder);
    }

    internal static IReadOnlyList<EndpointChange> Compare(EndpointScan now, string nowRoot, EndpointScan before, string beforeRoot, List<string> notices)
    {
        var changes = new List<EndpointChange>();
        var old = before.Apps.ToList();
        var pairs = new List<(EndpointApp Now, EndpointApp? Before)>();
        foreach (var app in now.Apps)
        {
            var path = FolderWalker.Relative(nowRoot, app.ProjectPath);
            pairs.Add((app, Take(a => string.Equals(FolderWalker.Relative(beforeRoot, a.ProjectPath), path, StringComparison.OrdinalIgnoreCase))));
        }

        foreach (var (app, same) in pairs)
        {
            // A project that moved to another folder keeps its name.
            var was = same ?? (now.Apps.Count(a => a.Name == app.Name) == 1 && old.Count(a => a.Name == app.Name) == 1 ? Take(a => a.Name == app.Name) : null);
            changes.AddRange(Compare(app, was));
            if (was is not null && was.Notices.Any(n => n.EndsWith("isn't a C# project of this folder: it isn't read.", StringComparison.Ordinal) && !app.Notices.Contains(n)))
            {
                notices.Add($"{app.Name} uses projects of another repository, which weren't read as they were: some of its changes may not be real.");
            }
        }

        changes.AddRange(old.SelectMany(a => a.Endpoints.Select(e => new EndpointChange(EndpointChangeKind.Removed, a, e, null))));
        return [.. changes.OrderBy(c => c.Kind)];

        EndpointApp? Take(Func<EndpointApp, bool> isIt)
        {
            var found = old.FirstOrDefault(isIt);
            if (found is not null)
            {
                old.Remove(found);
            }

            return found;
        }
    }

    private static IEnumerable<EndpointChange> Compare(EndpointApp app, EndpointApp? before)
    {
        var old = (before?.Endpoints ?? []).ToList();
        var left = new List<EndpointInfo>();
        foreach (var endpoint in app.Endpoints)
        {
            // Two with the same address are told apart by their code.
            if (Take(endpoint, sameCode: true) is { } same)
            {
                if (Difference(same, endpoint) is { } kind)
                {
                    yield return new(kind, app, endpoint, same);
                }
            }
            else
            {
                left.Add(endpoint);
            }
        }

        foreach (var endpoint in left)
        {
            var was = Take(endpoint, sameCode: false);
            if (was is null)
            {
                yield return new(EndpointChangeKind.New, app, endpoint, null);
            }
            else if (Difference(was, endpoint) is { } kind)
            {
                yield return new(kind, app, endpoint, was);
            }
        }

        foreach (var endpoint in old)
        {
            yield return new(EndpointChangeKind.Removed, app, endpoint, null);
        }

        EndpointInfo? Take(EndpointInfo endpoint, bool sameCode)
        {
            var found = old.FindIndex(e => e.Method == endpoint.Method && string.Equals(e.Route, endpoint.Route, StringComparison.OrdinalIgnoreCase) && (!sameCode || e.Handler == endpoint.Handler));
            if (found < 0)
            {
                return null;
            }

            var was = old[found];
            old.RemoveAt(found);
            return was;
        }
    }

    private static EndpointChangeKind? Difference(EndpointInfo before, EndpointInfo now) =>
        now.Access != before.Access ? Openness(now.Access) > Openness(before.Access) ? EndpointChangeKind.LessProtected : EndpointChangeKind.Changed
        : now.Reasons.ToHashSet(StringComparer.Ordinal).SetEquals(before.Reasons) ? null : EndpointChangeKind.Changed;

    private static int Openness(EndpointAccess access) => access switch
    {
        EndpointAccess.Protected => 0,
        EndpointAccess.BrowserOnly => 1,
        EndpointAccess.Unknown => 2,
        EndpointAccess.Anonymous => 3,
        _ => 4,
    };
}
