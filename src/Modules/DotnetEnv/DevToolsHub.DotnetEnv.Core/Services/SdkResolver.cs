using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>
/// Works out which installed SDK the dotnet muxer picks for a global.json, following the documented
/// roll-forward rules (https://learn.microsoft.com/dotnet/core/tools/global-json).
/// </summary>
public static class SdkResolver
{
    public static readonly IReadOnlyList<string> Policies =
    [
        "patch", "feature", "minor", "major", "latestPatch", "latestFeature", "latestMinor", "latestMajor", "disable",
    ];

    public static SdkResolution Resolve(GlobalJsonFile? file, IEnumerable<DotnetVersion> installedSdks)
    {
        ArgumentNullException.ThrowIfNull(installedSdks);
        var installed = installedSdks.Distinct().OrderBy(v => v).ToList();
        var warnings = new List<string>();

        // Outside Visual Studio prereleases are allowed unless global.json says otherwise.
        var allowPrerelease = file?.AllowPrerelease ?? true;

        if (file?.ParseError is { } parseError)
        {
            warnings.Add(parseError);
        }

        if (file is { Paths.Count: > 0 } && !file.Paths.Contains("$host$", StringComparer.Ordinal))
        {
            warnings.Add("sdk.paths doesn't include $host$: the SDK is looked for only in " +
                         string.Join(", ", file.Paths) + ", which this list may not show.");
        }

        var policy = file?.RollForward;
        if (policy is not null)
        {
            var known = Policies.FirstOrDefault(p => string.Equals(p, policy, StringComparison.OrdinalIgnoreCase));
            if (known is null)
            {
                return new SdkResolution(null, policy, allowPrerelease,
                    $"rollForward '{policy}' is not a valid value. Valid values: {string.Join(", ", Policies)}.",
                    warnings);
            }

            policy = known;
        }

        var requested = file?.Version;
        if (requested is null)
        {
            if (policy is not null && policy != "latestMajor")
            {
                warnings.Add($"rollForward '{policy}' needs sdk.version; without it the newest SDK is used.");
            }

            var newest = Candidates(installed, allowPrerelease, null).LastOrDefault();
            var why = file is null || !file.HasSdkSection
                ? "No sdk version is set, so the newest installed SDK is used"
                : "global.json sets no sdk.version, so the newest installed SDK is used";
            why += allowPrerelease ? "." : " (prereleases excluded).";
            return Done(newest, "latestMajor", allowPrerelease, why, "No SDK is installed.", warnings);
        }

        policy ??= "patch";
        var candidates = Candidates(installed, allowPrerelease, requested);
        var atLeast = candidates.Where(v => v >= requested).ToList();
        var sameBand = atLeast.Where(v => SameBand(v, requested)).ToList();

        DotnetVersion? selected;
        string explanation;
        switch (policy)
        {
            case "disable":
                selected = installed.Contains(requested) ? requested : null;
                explanation = $"rollForward 'disable' needs exactly {requested}.";
                break;
            case "patch":
                selected = installed.Contains(requested) ? requested : sameBand.LastOrDefault();
                explanation = $"rollForward 'patch' uses {requested}, or else the newest patch of the {requested.FeatureBandLabel} band.";
                break;
            case "latestPatch":
                selected = sameBand.LastOrDefault();
                explanation = $"rollForward 'latestPatch' uses the newest patch of the {requested.FeatureBandLabel} band, at least {requested}.";
                break;
            case "latestFeature":
                selected = atLeast.LastOrDefault(v => v.Major == requested.Major && v.Minor == requested.Minor);
                explanation = $"rollForward 'latestFeature' uses the newest {requested.Channel} SDK, at least {requested}.";
                break;
            case "latestMinor":
                selected = atLeast.LastOrDefault(v => v.Major == requested.Major);
                explanation = $"rollForward 'latestMinor' uses the newest {requested.Major}.x SDK, at least {requested}.";
                break;
            case "latestMajor":
                selected = atLeast.LastOrDefault();
                explanation = $"rollForward 'latestMajor' uses the newest SDK, at least {requested}.";
                break;
            default:
                // feature, minor and major: the newest patch of the requested band; failing that, the newest patch of
                // the next band up that the policy allows.
                selected = sameBand.LastOrDefault() ?? NextBand(atLeast, requested, policy);
                var scope = policy switch
                {
                    "feature" => $"a higher {requested.Channel} band",
                    "minor" => $"a higher {requested.Major}.x band or minor version",
                    _ => "any higher band, minor or major version",
                };
                explanation = $"rollForward '{policy}' uses the newest patch of the {requested.FeatureBandLabel} band, or else of {scope}.";
                break;
        }

        if (!allowPrerelease)
        {
            explanation += " Prereleases are excluded.";
        }

        var failure = $"No installed SDK satisfies {requested} with rollForward '{policy}'."
                      + (file?.ErrorMessage is { Length: > 0 } custom ? $" The project says: {custom}" : string.Empty);
        return Done(selected, policy, allowPrerelease, explanation, failure, warnings);
    }

    private static SdkResolution Done(DotnetVersion? selected, string policy, bool allowPrerelease, string explanation,
        string failure, List<string> warnings) =>
        new(selected, policy, allowPrerelease, selected is null ? $"{explanation} {failure}" : explanation, warnings);

    private static List<DotnetVersion> Candidates(List<DotnetVersion> installed, bool allowPrerelease,
        DotnetVersion? requested) =>
        // A prerelease the file names itself is always acceptable.
        installed.Where(v => allowPrerelease || !v.IsPrerelease || v == requested).ToList();

    private static bool SameBand(DotnetVersion v, DotnetVersion requested) =>
        v.Major == requested.Major && v.Minor == requested.Minor && v.FeatureBand == requested.FeatureBand;

    private static DotnetVersion? NextBand(List<DotnetVersion> atLeast, DotnetVersion requested, string policy)
    {
        var allowed = atLeast.Where(v => policy switch
        {
            "feature" => v.Major == requested.Major && v.Minor == requested.Minor,
            "minor" => v.Major == requested.Major,
            _ => true,
        }).ToList();
        var first = allowed.FirstOrDefault();
        return first is null ? null : allowed.LastOrDefault(v => v.Major == first.Major && v.Minor == first.Minor && v.FeatureBand == first.FeatureBand);
    }
}
