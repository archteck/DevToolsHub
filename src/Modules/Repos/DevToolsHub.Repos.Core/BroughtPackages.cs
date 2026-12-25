using System.Collections.Concurrent;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.Repos.Core;

/// <summary>What a project asks for, to find out what comes with it.</summary>
/// <param name="Frameworks">Its target frameworks; null inside when they aren't in the files.</param>
/// <param name="Own">The packages it names, which are taken at the version it says.</param>
/// <param name="FromProjects">The ones of the projects it uses.</param>
/// <param name="IsWeb">It has ASP.NET Core too.</param>
/// <param name="LeavesOut">A restore leaves out what .NET itself has, as usual from .NET 10 on.</param>
/// <param name="Pinned">The central versions, when they count for what others bring too.</param>
internal sealed record PackageRequest(string Path, bool IsWeb, bool LeavesOut, IReadOnlyList<string?> Frameworks, IReadOnlyList<PackageDependency> Own, IReadOnlyList<PackageDependency> FromProjects,
    IReadOnlyList<PackageDependency> Pinned, IReadOnlyList<(string Path, string Text)> Feeds)
{
    /// <summary>Equal for projects that get the same: most of them don't change from branch to branch.</summary>
    public string Key => string.Join('\n',
        [$"{IsWeb} {LeavesOut} {string.Join(';', Frameworks)}", Text(Own), Text(FromProjects), Text(Pinned), .. Feeds.Select(f => f.Text)]);

    private static string Text(IEnumerable<PackageDependency> packages) => string.Join(';', packages.Select(p => p.Id + " " + p.Range).Order(StringComparer.OrdinalIgnoreCase));
}

/// <summary>A package that comes with others.</summary>
/// <param name="Through">The packages the project names that bring it.</param>
internal sealed record BroughtPackage(string Version, IReadOnlyList<string> Through);

/// <summary>What comes with the packages of a project, by what the feeds say.</summary>
/// <param name="Unresolved">The packages that no feed knew, or whose version isn't in the files: what those bring isn't known.</param>
internal sealed record BroughtByProject(IReadOnlyDictionary<string, IReadOnlyList<BroughtPackage>> Packages, IReadOnlyList<string> Unresolved);

/// <summary>What the feeds didn't answer.</summary>
public sealed record BroughtProblems(IReadOnlyList<string> Errors, IReadOnlyList<FeedSource> NeedsSignIn);

/// <summary>
/// Estimates which packages come inside others in the branches without a packages.lock.json. It follows what NuGet does in a
/// restore: the version that a project names wins, and any other package gets the lowest version that is enough for everyone.
/// It is an estimate because only a restore sees everything that MSBuild and the SDK add or take out.
/// </summary>
public sealed class BroughtPackages(IPackageSource source, NuGetConfigReader? feeds = null)
{
    private const int MostRounds = 60;

    private readonly NuGetConfigReader _feeds = feeds ?? new NuGetConfigReader();
    private readonly ConcurrentDictionary<string, BroughtByProject> _known = new(StringComparer.Ordinal);

    /// <summary>Fills in every branch that needs it. The names and versions of the packages go to the feeds, like in a restore.</summary>
    public async Task<BroughtProblems> FillAsync(IReadOnlyList<RepositoryPackages> repositories, IProgress<(int Done, int Total)>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(repositories);
        var branches = repositories.SelectMany(r => r.Branches).Select(b => b.Packages).Distinct().Where(p => p.NeedsEstimate).Select(p => (Packages: p, Requests: p.Requests())).ToList();
        var different = branches.SelectMany(b => b.Requests).DistinctBy(r => r.Key).Where(r => !_known.ContainsKey(r.Key)).ToList();
        var errors = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        var needsSignIn = new ConcurrentDictionary<string, FeedSource>(StringComparer.OrdinalIgnoreCase);
        var sets = new ConcurrentDictionary<string, FeedSet>(StringComparer.Ordinal);
        var answers = new ConcurrentDictionary<string, BroughtByProject>(StringComparer.Ordinal);
        var done = 0;
        await Parallel.ForEachAsync(different, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken }, async (request, ct) =>
        {
            var set = sets.GetOrAdd(string.Join('\n', request.Feeds.Select(f => f.Path + f.Text)), _ => _feeds.ForRepository(request.Feeds));
            var answer = await new Restore(this, set, errors, needsSignIn, ct).RunAsync(request).ConfigureAwait(false);
            answers[request.Key] = answer;
            if (answer.Unresolved.Count == 0)
            {
                _known[request.Key] = answer;
            }

            progress?.Report((Interlocked.Increment(ref done), different.Count));
        }).ConfigureAwait(false);

        foreach (var (packages, requests) in branches)
        {
            packages.Brought = [.. requests.Select(r => (r.Path, answers.GetValueOrDefault(r.Key) ?? _known[r.Key]))];
        }

        return new([.. errors.Keys.Order(StringComparer.Ordinal)], [.. needsSignIn.Values]);
    }

    /// <summary>One project, in each of its frameworks.</summary>
    private sealed class Restore(BroughtPackages owner, FeedSet feeds, ConcurrentDictionary<string, bool> errors, ConcurrentDictionary<string, FeedSource> needsSignIn, CancellationToken cancellationToken)
    {
        private readonly HashSet<string> _unresolved = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<BroughtPackage>> _found = new(StringComparer.OrdinalIgnoreCase);

        public async Task<BroughtByProject> RunAsync(PackageRequest request)
        {
            foreach (var framework in request.Frameworks)
            {
                await RunAsync(request, framework).ConfigureAwait(false);
            }

            return new(_found.ToDictionary(f => f.Key, f => (IReadOnlyList<BroughtPackage>)f.Value, StringComparer.OrdinalIgnoreCase), [.. _unresolved.Order(StringComparer.OrdinalIgnoreCase)]);
        }

        private async Task RunAsync(PackageRequest request, string? framework)
        {
            var chosen = new Dictionary<string, NuGetVersion>(StringComparer.OrdinalIgnoreCase);
            var needs = new Dictionary<string, IReadOnlyList<PackageDependency>>(StringComparer.OrdinalIgnoreCase);
            var own = request.Own.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pinned = request.Pinned.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(p => p.Key, p => p.Last().Range, StringComparer.OrdinalIgnoreCase);
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var versions = await Task.WhenAll(request.Own.Select(VersionAsync)).ConfigureAwait(false);
            foreach (var (package, found) in request.Own.Zip(versions))
            {
                // Under conditions it can be several: the lowest one brings the oldest packages.
                if (found is { } version && (!chosen.TryGetValue(package.Id, out var other) || version < other))
                {
                    chosen[package.Id] = version;
                    changed.Add(package.Id);
                }
            }

            await WantAsync(request.FromProjects, false).ConfigureAwait(false);
            for (var round = 0; changed.Count > 0 && round < MostRounds; round++)
            {
                var now = changed.ToList();
                changed.Clear();
                var answers = await Task.WhenAll(now.Select(id => NeedsAsync(id, chosen[id], framework))).ConfigureAwait(false);
                foreach (var (id, answer) in now.Zip(answers))
                {
                    needs[id] = answer;
                }

                await WantAsync(answers.SelectMany(a => a), request.LeavesOut).ConfigureAwait(false);
            }

            Collect(request, own, chosen, needs);

            async Task WantAsync(IEnumerable<PackageDependency> wanted, bool leavesOut)
            {
                var asked = wanted.Where(p => !own.Contains(p.Id)).Select(p => pinned.TryGetValue(p.Id, out var pin) ? p with { Range = pin } : p).Distinct().ToList();
                var versions = await Task.WhenAll(asked.Select(VersionAsync)).ConfigureAwait(false);
                foreach (var (package, found) in asked.Zip(versions))
                {
                    if (found is { } version && !(leavesOut && FrameworkPackages.Has(package.Id, version, framework, request.IsWeb))
                        && (!chosen.TryGetValue(package.Id, out var other) || version > other))
                    {
                        chosen[package.Id] = version;
                        changed.Add(package.Id);
                    }
                }
            }
        }

        /// <summary>Goes down from each package that the project names, as what an older version asked for may be gone.</summary>
        private void Collect(PackageRequest request, HashSet<string> own, Dictionary<string, NuGetVersion> chosen, Dictionary<string, IReadOnlyList<PackageDependency>> needs)
        {
            var through = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var fromProjects = request.FromProjects.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var root in own.Concat(fromProjects).Where(chosen.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { root };
                var next = new Queue<string>([root]);
                while (next.TryDequeue(out var id))
                {
                    foreach (var need in needs.GetValueOrDefault(id) ?? [])
                    {
                        if (chosen.ContainsKey(need.Id) && seen.Add(need.Id))
                        {
                            next.Enqueue(need.Id);
                            if (!through.TryGetValue(need.Id, out var roots))
                            {
                                through[need.Id] = roots = [];
                            }

                            roots.Add(root);
                        }
                    }
                }
            }

            foreach (var (id, roots) in through)
            {
                var version = chosen[id].ToString();

                // What a project it uses names, at that version, is already said there.
                if (own.Contains(id) || request.FromProjects.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && NuGetVersion.TryParse(p.Range, out var same) && same == chosen[id]))
                {
                    continue;
                }

                if (!_found.TryGetValue(id, out var list))
                {
                    _found[id] = list = [];
                }

                if (!list.Exists(b => b.Version == version))
                {
                    list.Add(new(version, [.. roots.Order(StringComparer.OrdinalIgnoreCase)]));
                }
            }
        }

        private async Task<IReadOnlyList<PackageDependency>> NeedsAsync(string id, NuGetVersion version, string? framework)
        {
            var lookup = await owner.Source.GetDependenciesAsync(id, version, feeds.For(id), cancellationToken).ConfigureAwait(false);
            Note(lookup.Errors, lookup.NeedsSignIn);
            if (lookup.Groups is null)
            {
                lock (_unresolved)
                {
                    _unresolved.Add(id);
                }
            }

            return lookup.Groups is null ? [] : PackageDependencies.For(lookup.Groups, framework);
        }

        /// <summary>The version a restore takes: the lowest one there is in the range, or the newest one of 3.*.</summary>
        private async Task<NuGetVersion?> VersionAsync(PackageDependency package)
        {
            var range = package.Range.Length == 0 ? null : NuGetVersionRange.TryParse(package.Range);
            if (range is { MinIncluded: true, Min: { } lowest })
            {
                var direct = await owner.Source.GetDependenciesAsync(package.Id, lowest, feeds.For(package.Id), cancellationToken).ConfigureAwait(false);
                if (direct.Groups is not null)
                {
                    return lowest;
                }
            }

            // From a dependency, no version at all means any.
            var floats = package.Range.EndsWith('*') && !package.Range.Contains('-', StringComparison.Ordinal) && !package.Range.Contains(',', StringComparison.Ordinal);
            if (range is not null || floats)
            {
                var lookup = await owner.Source.GetPackageAsync(package.Id, feeds.For(package.Id), cancellationToken).ConfigureAwait(false);
                Note(lookup.Errors, lookup.NeedsSignIn);
                var versions = lookup.Info?.Versions.Select(v => v.Version) ?? [];
                var version = floats
                    ? versions.Where(v => !v.IsPrerelease && (v + ".").StartsWith(package.Range[..^1], StringComparison.Ordinal)).Max()
                    : versions.Where(range!.Contains).OrderBy(v => v.IsPrerelease && range.Min?.IsPrerelease != true).ThenBy(v => v).FirstOrDefault();
                if (version is not null)
                {
                    return version;
                }
            }

            lock (_unresolved)
            {
                _unresolved.Add(package.Id);
            }

            return null;
        }

        private void Note(IReadOnlyList<string> problems, IReadOnlyList<FeedSource> signIn)
        {
            foreach (var problem in problems)
            {
                errors.TryAdd(problem, true);
            }

            foreach (var feed in signIn)
            {
                needsSignIn.TryAdd(feed.Url, feed);
            }
        }
    }

    private IPackageSource Source => source;
}
