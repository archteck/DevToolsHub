using System.Text.Json;
using DevToolsHub.Packages.Core.Models;

namespace DevToolsHub.Packages.Core.Services;

/// <summary>Versions between two ends, as NuGet writes them: [1.0.0, 2.0.0), (, 4.3.1), [1.2.3], 1.0.0 (or later).</summary>
public sealed record NuGetVersionRange(NuGetVersion? Min, bool MinIncluded, NuGetVersion? Max, bool MaxIncluded)
{
    public bool Contains(NuGetVersion version) =>
        (Min is null || (MinIncluded ? version >= Min : version > Min)) && (Max is null || (MaxIncluded ? version <= Max : version < Max));

    public static NuGetVersionRange? TryParse(string? text)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return null;
        }

        if (text[0] is not ('[' or '('))
        {
            return NuGetVersion.TryParse(text, out var from) ? new(from, true, null, false) : null;
        }

        if (text[^1] is not (']' or ')'))
        {
            return null;
        }

        var ends = text[1..^1].Split(',');
        if (ends.Length > 2 || !End(ends[0], out var min) || !End(ends[^1], out var max) || (min is null && max is null))
        {
            return null;
        }

        return new(min, text[0] == '[', max, text[^1] == ']');

        static bool End(string end, out NuGetVersion? version)
        {
            version = null;
            return string.IsNullOrWhiteSpace(end) || NuGetVersion.TryParse(end.Trim(), out version);
        }
    }
}

/// <summary>
/// The list of vulnerable packages that a feed publishes (nuget.org does; it is the one dotnet restore uses). The feed sends
/// all of it, so it isn't told which packages the projects have.
/// </summary>
/// <param name="Sources">The feeds that have one.</param>
public sealed record KnownVulnerabilities(
    IReadOnlyDictionary<string, IReadOnlyList<(NuGetVersionRange Range, VulnerabilityInfo Info)>> Packages,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> Errors)
{
    public static KnownVulnerabilities None { get; } = Merge([], []);

    /// <summary>What is known about a version, the worst first, and the lowest version without any of it.</summary>
    public (IReadOnlyList<VulnerabilityInfo> Found, NuGetVersion? FixedIn) Find(string id, NuGetVersion version)
    {
        if (!Packages.TryGetValue(id, out var known))
        {
            return ([], null);
        }

        var found = known.Where(k => k.Range.Contains(version)).Select(k => k.Info).DistinctBy(v => v.AdvisoryUrl).OrderByDescending(v => v.Severity).ToList();
        var candidate = version;
        for (var i = 0; i <= known.Count; i++)
        {
            var hits = known.Where(k => k.Range.Contains(candidate)).ToList();
            if (hits.Count == 0)
            {
                return (found, found.Count == 0 ? null : candidate);
            }

            // "Up to 4.3.0, that one too" doesn't say which one fixes it.
            if (hits.Exists(h => h.Range is { Max: null } or { MaxIncluded: true }))
            {
                break;
            }

            candidate = hits.Max(h => h.Range.Max)!;
        }

        return (found, null);
    }

    internal static KnownVulnerabilities Merge(IEnumerable<(string Source, IEnumerable<(string Id, NuGetVersionRange Range, VulnerabilityInfo Info)> Items)> feeds, IReadOnlyList<string> errors)
    {
        var all = feeds.ToList();
        return new(
            all.SelectMany(f => f.Items).GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, IReadOnlyList<(NuGetVersionRange, VulnerabilityInfo)> (g) => [.. g.Select(i => (i.Range, i.Info)).Distinct()], StringComparer.OrdinalIgnoreCase),
            [.. all.Select(f => f.Source)], errors);
    }

    /// <summary>One page of the list: { "package": [ { "url", "severity", "versions" } ] }.</summary>
    internal static List<(string Id, NuGetVersionRange Range, VulnerabilityInfo Info)> ReadPage(JsonElement page)
    {
        var items = new List<(string, NuGetVersionRange, VulnerabilityInfo)>();
        foreach (var package in page.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array))
        {
            foreach (var entry in package.Value.EnumerateArray())
            {
                if (NuGetVersionRange.TryParse(entry.GetProperty("versions").GetString()) is { } range)
                {
                    items.Add((package.Name, range, new VulnerabilityInfo(entry.GetProperty("url").GetString() ?? string.Empty,
                        entry.TryGetProperty("severity", out var severity) && severity.TryGetInt32(out var number) ? number : -1)));
                }
            }
        }

        return items;
    }
}
