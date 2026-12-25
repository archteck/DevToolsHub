using System.Globalization;
using System.Xml.Linq;
using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.Packages.Core.Services;

/// <summary>A package that another one asks for.</summary>
/// <param name="Range">As the author wrote it: "3.1.0" is that one or later.</param>
public sealed record PackageDependency(string Id, string Range);

/// <summary>What a package asks for in one target framework.</summary>
/// <param name="Framework">net8.0 or .NETStandard2.0; empty for all of them.</param>
public sealed record DependencyGroup(string Framework, IReadOnlyList<PackageDependency> Packages);

/// <summary>What the feeds say that a version of a package asks for.</summary>
/// <param name="Groups">Null when no feed has that version, or none answered.</param>
/// <param name="Errors">The feeds that failed, when it wasn't found in another.</param>
public sealed record DependencyLookup(IReadOnlyList<DependencyGroup>? Groups, IReadOnlyList<string> Errors)
{
    public static DependencyLookup NotFound { get; } = new(null, []);

    /// <summary>Feeds that answered "sign in first" and a credential provider can sign in to.</summary>
    public IReadOnlyList<FeedSource> NeedsSignIn { get; init; } = [];
}

/// <summary>Reads the dependencies of a .nuspec, and chooses the ones of a target framework the way NuGet does.</summary>
public static class PackageDependencies
{
    private enum Family
    {
        Any,
        Core,
        Standard,
        Framework,
        Other,
    }

    private sealed record Moniker(Family Family, Version Version, string Platform);

    public static IReadOnlyList<DependencyGroup> Read(XDocument nuspec)
    {
        ArgumentNullException.ThrowIfNull(nuspec);
        var dependencies = nuspec.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata")?.Elements().FirstOrDefault(e => e.Name.LocalName == "dependencies");
        if (dependencies is null)
        {
            return [];
        }

        var groups = dependencies.Elements().Where(e => e.Name.LocalName == "group").Select(g => new DependencyGroup((string?)g.Attribute("targetFramework") ?? string.Empty, Packages(g))).ToList();
        return groups.Count > 0 ? groups : Packages(dependencies) is { Count: > 0 } old ? [new(string.Empty, old)] : [];

        static List<PackageDependency> Packages(XElement holder) =>
            [.. holder.Elements().Where(e => e.Name.LocalName == "dependency" && !string.IsNullOrWhiteSpace((string?)e.Attribute("id")))
                // Without a version, any does.
                .Select(e => new PackageDependency(((string)e.Attribute("id")!).Trim(), (string?)e.Attribute("version") is { } v && !string.IsNullOrWhiteSpace(v) ? v.Trim() : "0.0.0"))];
    }

    /// <summary>
    /// The packages that a project of this framework gets. When the framework isn't known, the ones of every group: it is
    /// better to show one that isn't used than to miss one.
    /// </summary>
    public static IReadOnlyList<PackageDependency> For(IReadOnlyList<DependencyGroup> groups, string? framework)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (Parse(framework) is not { Family: Family.Core or Family.Standard or Family.Framework } project)
        {
            return [.. groups.SelectMany(g => g.Packages).Distinct()];
        }

        var fits = groups.Select(g => (Group: g, Score: Score(project, Parse(g.Framework)))).Where(g => g.Score is not null).ToList();
        return fits.Count == 0 ? [] : fits.MaxBy(g => g.Score!.Value).Group.Packages;
    }

    /// <summary>How near a group is to the project; null when the project can't use it.</summary>
    private static (int Kind, Version Version, int Platform)? Score(Moniker project, Moniker? group)
    {
        if (group is null || group.Family == Family.Other || (group.Platform.Length > 0 && group.Platform != project.Platform))
        {
            return null;
        }

        var kind = group.Family == Family.Any ? 1
            : group.Family == project.Family ? group.Version <= project.Version ? 4 : 0
            : group.Family == Family.Standard ? new Version(group.Version.Major, group.Version.Minor) <= NewestStandard(project) ? 3 : 0
            // A project of .NET takes the ones of .NET Framework when there is nothing else, with a warning.
            : group.Family == Family.Framework && project.Family == Family.Core ? 2 : 0;
        return kind == 0 ? null : (kind, group.Version, group.Platform.Length > 0 ? 1 : 0);
    }

    private static Version NewestStandard(Moniker project) => project.Family == Family.Core
        ? project.Version.Major >= 3 ? new Version(2, 1) : project.Version.Major == 2 ? new(2, 0) : new(1, 6)
        : project.Version >= new Version(4, 6, 1) ? new Version(2, 0) : project.Version >= new Version(4, 6) ? new(1, 3) : project.Version >= new Version(4, 5, 1) ? new(1, 2) : project.Version >= new Version(4, 5) ? new(1, 1) : new(0, 0);

    /// <summary>net8.0-windows, net48, netstandard2.0, and the long names: .NETFramework4.6.2, .NETCoreApp3.1.</summary>
    private static Moniker? Parse(string? framework)
    {
        var text = (framework ?? string.Empty).Trim().ToLowerInvariant().Replace(",version=v", string.Empty, StringComparison.Ordinal);
        if (text.Length == 0)
        {
            return framework is null ? null : new(Family.Any, new(0, 0), string.Empty);
        }

        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var platform = dash < 0 ? string.Empty : new string([.. text[(dash + 1)..].TakeWhile(char.IsAsciiLetter)]);
        text = (dash < 0 ? text : text[..dash]).TrimStart('.');
        foreach (var (prefix, family) in ((string, Family)[])[("netcoreapp", Family.Core), ("netstandard", Family.Standard), ("netframework", Family.Framework), ("net", Family.Core)])
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var number = text[prefix.Length..];
            if (prefix == "net" && !number.Contains('.', StringComparison.Ordinal))
            {
                // net48 and net472.
                return number.Length is >= 2 and <= 3 && number.All(char.IsAsciiDigit) ? new(Family.Framework, Number(string.Join('.', number.AsEnumerable())), platform) : new(Family.Other, new(0, 0), platform);
            }

            return Version.TryParse(number, out _) ? new(prefix == "net" && Number(number).Major < 5 ? Family.Framework : family, Number(number), platform) : new(Family.Other, new(0, 0), platform);
        }

        return new(Family.Other, new(0, 0), platform);

        // 4.6 is before 4.6.0 for .NET, and here they are the same.
        static Version Number(string number)
        {
            var parts = number.Split('.').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToList();
            return new(parts[0], parts.ElementAtOrDefault(1), parts.ElementAtOrDefault(2));
        }
    }
}
