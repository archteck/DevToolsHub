using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>Looks for the version of each package in the feeds of a repository, and knows the feeds that want a login first.</summary>
internal sealed class UpgradeFeeds(IPackageSource source)
{
    private volatile IReadOnlyList<FeedSource> _needSignIn = [];

    /// <summary>The feeds that asked for a login the last time.</summary>
    public IReadOnlyList<FeedSource> NeedSignIn => _needSignIn;

    public async Task<UpgradeVersions> FindAsync(string folder, IReadOnlyList<string> packages, int target, CancellationToken cancellationToken)
    {
        _needSignIn = [];
        var feeds = await Task.Run(() => new NuGetConfigReader().ForDirectory(folder), cancellationToken).ConfigureAwait(false);
        var lookups = await Task.WhenAll(packages.Select(async id => (Id: id, Lookup: await source.GetPackageAsync(id, feeds.For(id), cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();
        var unknown = new List<(string Id, PackageLookup Lookup)>();
        foreach (var (id, lookup) in lookups)
        {
            if (lookup.Info?.Versions.Where(v => v.Listed && !v.Version.IsPrerelease && v.Version.Major == target).Select(v => v.Version).Max() is { } newest)
            {
                found[id] = newest.ToString();
            }
            else if (lookup.Errors.Count > 0 || lookup.NeedsSignIn.Count > 0)
            {
                unknown.Add((id, lookup));
            }
            else
            {
                missing.Add(id);
            }
        }

        if (unknown.Count == 0)
        {
            return new(found, missing, null);
        }

        _needSignIn = [.. unknown.SelectMany(u => u.Lookup.NeedsSignIn).DistinctBy(f => f.Url)];
        return new(found, missing, _needSignIn.Count > 0
            ? $"The feed {string.Join(", ", _needSignIn.Select(f => f.Name))} wants a login before it says which versions it has."
            : $"The feeds didn't say which versions of {unknown[0].Id} there are: {unknown[0].Lookup.Errors[0]}");
    }

    public async Task<IReadOnlyList<string>> SignInAsync(Action<string> message, CancellationToken cancellationToken)
    {
        var failed = new List<string>();
        foreach (var feed in _needSignIn)
        {
            if (!await source.SignInAsync(feed, message, cancellationToken).ConfigureAwait(true))
            {
                failed.Add(feed.Name);
            }
        }

        source.ClearCache();
        return failed;
    }
}
