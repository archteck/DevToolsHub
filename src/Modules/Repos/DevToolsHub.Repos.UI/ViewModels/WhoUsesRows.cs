using System.Globalization;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A line of a file, below the list.</summary>
/// <param name="Url">The file at that line, on GitHub; null when it isn't about a file.</param>
public sealed record PackagePlaceRow(string Title, string Text, string? Url)
{
    public bool HasUrl => Url is not null;
}

/// <summary>A repository with a package at one version, or one where nobody can tell.</summary>
public sealed class WhoUsesRow
{
    private WhoUsesRow(string repository, string version, IReadOnlyList<string> branches, PackageState state)
    {
        (Repository, Version, Branches, State) = (repository, version, branches, state);
        SortVersion = NuGetVersion.TryParse(version, out var exact) ? exact : null;
    }

    public string Repository { get; }

    public string Version { get; }

    public IReadOnlyList<string> Branches { get; }

    public PackageState State { get; }

    public string VersionText => Version.Length > 0 ? Version : "?";

    /// <summary>Where it comes from: the projects, or another package.</summary>
    public string Source { get; private init; } = string.Empty;

    public string SourceInfo { get; private init; } = string.Empty;

    public string? SourceTip { get; private init; }

    public IReadOnlyList<PackagePlaceRow> Places { get; private init; } = [];

    /// <summary>What to look for in the files.</summary>
    internal string Words { get; private init; } = string.Empty;

    private NuGetVersion? SortVersion { get; }

    /// <summary>By what the feeds say, not by the files.</summary>
    public bool IsEstimate => State is PackageState.ProbablyBefore or PackageState.ProbablyUses or PackageState.ProbablySolved;

    internal string Key => $"{Repository} {Version} {IsEstimate} {State is PackageState.Unread or PackageState.Unknown && Version.Length == 0}";

    public string BranchesText => string.Join(", ", Branches);

    public string StateText => State switch
    {
        PackageState.Before => "before the fix",
        PackageState.Solved => "solved",
        PackageState.Uses => "uses it",
        PackageState.ProbablyBefore => "probably before",
        PackageState.ProbablySolved => "probably solved",
        PackageState.ProbablyUses => "probably",
        PackageState.Unread => "not read",
        _ => "can't tell",
    };

    public bool IsBefore => State == PackageState.Before;

    public bool IsSolved => State == PackageState.Solved;

    public bool IsUses => State == PackageState.Uses;

    public bool IsUnknown => State is PackageState.Unread or PackageState.Unknown;

    /// <summary>Drawn as something to look at, without being as certain as the others.</summary>
    public bool IsDoubtful => IsUnknown || State == PackageState.ProbablyBefore;

    public bool IsQuiet => State is PackageState.ProbablyUses or PackageState.ProbablySolved;

    public bool IsMissing { get; private init; }

    internal static IComparable? SortKey(WhoUsesRow row, string column) => column switch
    {
        "repository" => row.Repository,
        "version" => (row.SortVersion is null, row.SortVersion ?? s_none, row.Version),
        "branches" => row.BranchesText,
        "source" => row.Source,
        "state" => row.State,
        _ => null,
    };

    private static readonly NuGetVersion s_none = NuGetVersion.Parse("0.0.0");

    /// <summary>One for each version, the branches where it is together.</summary>
    public static IEnumerable<WhoUsesRow> Of(RepositoryPackages repository, string package, SolvedVersions? solved, bool withEstimates = false)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var uses = repository.Branches.SelectMany(b => b.Packages.Find(package, withEstimates).Select(u => (Branch: b.Name, Use: u))).ToList();
        foreach (var version in uses.GroupBy(u => (Version: u.Use.Version.ToUpperInvariant(), IsEstimate: u.Use.Kind == PackageUseKind.Estimated)))
        {
            var text = version.First().Use.Version;
            var branches = version.Select(u => u.Branch).Distinct().ToList();
            var best = version.Min(u => u.Use.Kind);
            var projects = version.Where(u => u.Use.Kind == PackageUseKind.Project).SelectMany(u => u.Use.Places).Where(p => ProjectInventory.IsProjectFile(p.Path)).Select(p => p.Path).Distinct().Count();
            var through = version.SelectMany(u => u.Use.Through).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            yield return new(repository.Name, text, branches, StateOf(text, solved, version.Key.IsEstimate))
            {
                Source = best switch
                {
                    PackageUseKind.Project => "In the project",
                    PackageUseKind.Central => "Only a central version",
                    _ => through.Count == 0 ? "Through another package" : $"Through {through[0]}{(through.Count > 1 ? $" and {through.Count - 1} more" : string.Empty)}",
                },
                SourceInfo = text.Length == 0 ? "no version found in the files" : best switch
                {
                    PackageUseKind.Project => projects > 0 ? SolutionRowViewModel.Plural(projects, "project") : Path.GetFileName(version.First(u => u.Use.Kind == best).Use.Places[0].Path),
                    PackageUseKind.Central => "no project names it",
                    PackageUseKind.Estimated => "an estimate, by NuGet",
                    _ => "from packages.lock.json",
                },
                SourceTip = through.Count > 0 ? "Brought by " + string.Join(", ", through) : null,
                Places =
                [
                    .. version.SelectMany(u => u.Use.Places.Select(p => (u.Branch, Place: p, u.Use.Through))).GroupBy(p => p.Place).Select(g =>
                    {
                        var into = g.Select(p => p.Branch).Distinct().ToList();
                        var by = g.SelectMany(p => p.Through).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        return new PackagePlaceRow(g.Key.Path + (g.Key.Line is { } line ? string.Create(CultureInfo.InvariantCulture, $", line {line}") : string.Empty),
                            $"{(by.Count > 0 ? "brought by " + string.Join(", ", by) : g.Key.Text)} · {string.Join(", ", into)}", UrlOf(repository.Name, into[0], g.Key));
                    }),
                ],
                Words = string.Join(' ', version.SelectMany(u => u.Use.Places).Select(p => p.Path).Concat(through).Distinct()),
            };
        }
    }

    private static PackageState StateOf(string version, SolvedVersions? solved, bool isEstimate) =>
        (version.Length == 0 ? PackageState.Unknown : solved?.StateOf(version) ?? PackageState.Uses) switch
        {
            PackageState.Before when isEstimate => PackageState.ProbablyBefore,
            PackageState.Uses when isEstimate => PackageState.ProbablyUses,
            PackageState.Solved when isEstimate => PackageState.ProbablySolved,
            var certain => certain,
        };

    /// <summary>The branches that weren't read, and the ones where another package may bring it without anyone knowing.</summary>
    public static IEnumerable<WhoUsesRow> Missing(RepositoryPackages repository, string package, bool withEstimates = false)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var unread = repository.Branches.Where(b => b.Packages.IsPartial).ToList();
        if (unread.Count > 0)
        {
            var files = unread.SelectMany(b => b.Packages.UnreadFiles.Select(f => (b.Name, File: f))).GroupBy(f => f.File, StringComparer.Ordinal).ToList();
            yield return new(repository.Name, string.Empty, [.. unread.Select(b => b.Name)], PackageState.Unread)
            {
                IsMissing = true,
                Source = unread.Exists(b => b.Packages.IsListPartial) ? "Not every file came" : SolutionRowViewModel.Plural(files.Count, "file") + " not read",
                SourceInfo = unread.Exists(b => b.Packages.IsListPartial) ? "GitHub didn't give the whole branch" : "too big, or not valid",
                Places =
                [
                    .. files.Select(f => new PackagePlaceRow(f.Key, "couldn't be read · " + string.Join(", ", f.Select(x => x.Name)), UrlOf(repository.Name, f.First().Name, new(f.Key, null, string.Empty)))),
                    .. unread.Exists(b => b.Packages.IsListPartial) ? [new PackagePlaceRow("GitHub didn't give every file of the branch. Refresh to ask again, or look at the repository.", string.Empty, null)] : (PackagePlaceRow[])[],
                ],
            };
        }

        var silent = repository.Branches.Where(b => b.Packages is { IsPartial: false, KnowsIndirect: false } && !(withEstimates && b.Packages.IsEstimated && b.Packages.Unresolved.Count == 0)
            && b.Packages.Find(package, withEstimates).Count == 0).ToList();
        if (silent.Count > 0)
        {
            var unresolved = withEstimates ? silent.SelectMany(b => b.Packages.Unresolved).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList() : [];
            yield return new(repository.Name, string.Empty, [.. silent.Select(b => b.Name)], PackageState.Unknown)
            {
                IsMissing = true,
                Source = "Not in the projects",
                SourceInfo = unresolved.Count > 0 ? $"{SolutionRowViewModel.Plural(unresolved.Count, "package")} the feeds don't have" : "no packages.lock.json",
                Places = [new PackagePlaceRow(unresolved.Count > 0 ? $"No project names it, and no feed said what these bring: {string.Join(", ", unresolved)}." : "No project names it. Without a packages.lock.json for every project, only a restore says what the other packages bring.", string.Empty, null)],
            };
        }
    }

    private static string UrlOf(string repository, string branch, PackagePlace place) =>
        $"https://github.com/{repository}/blob/{Escaped(branch)}/{Escaped(place.Path)}{(place.Line is { } line ? string.Create(CultureInfo.InvariantCulture, $"#L{line}") : string.Empty)}";

    private static string Escaped(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
}
