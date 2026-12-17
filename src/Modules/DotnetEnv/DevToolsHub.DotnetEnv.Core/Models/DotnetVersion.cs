using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace DevToolsHub.DotnetEnv.Core.Models;

/// <summary>
/// A .NET SDK or runtime version: <c>major.minor.patch[-prerelease]</c>.
/// For SDKs the patch number holds the feature band and the patch level: 10.0.116 is band 1 (100), patch 16.
/// </summary>
public sealed record DotnetVersion(int Major, int Minor, int Patch, string? Prerelease = null)
    : IComparable<DotnetVersion>
{
    /// <summary>SDK feature band number: 1 for 10.0.1xx, 2 for 10.0.2xx.</summary>
    public int FeatureBand => Patch / 100;

    /// <summary>SDK patch level inside its feature band: 16 for 10.0.116.</summary>
    public int PatchLevel => Patch % 100;

    public bool IsPrerelease => !string.IsNullOrEmpty(Prerelease);

    /// <summary>"10.0.1xx": the feature band an SDK belongs to.</summary>
    public string FeatureBandLabel => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{FeatureBand}xx");

    /// <summary>"10.0": the channel a runtime belongs to.</summary>
    public string Channel => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");

    public static bool TryParse(string? text, [NotNullWhen(true)] out DotnetVersion? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        var plus = value.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
        {
            value = value[..plus];
        }

        string? prerelease = null;
        var dash = value.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            prerelease = value[(dash + 1)..];
            value = value[..dash];
            if (prerelease.Length == 0)
            {
                return false;
            }
        }

        var parts = value.Split('.');
        if (parts.Length != 3
            || !TryNumber(parts[0], out var major)
            || !TryNumber(parts[1], out var minor)
            || !TryNumber(parts[2], out var patch))
        {
            return false;
        }

        version = new DotnetVersion(major, minor, patch, prerelease);
        return true;
    }

    public static DotnetVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"Not a .NET version: '{text}'");

    public int CompareTo(DotnetVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var c = Major.CompareTo(other.Major);
        if (c != 0)
        {
            return c;
        }

        c = Minor.CompareTo(other.Minor);
        if (c != 0)
        {
            return c;
        }

        c = Patch.CompareTo(other.Patch);
        if (c != 0)
        {
            return c;
        }

        return ComparePrerelease(Prerelease, other.Prerelease);
    }

    public static bool operator <(DotnetVersion left, DotnetVersion right) => Compare(left, right) < 0;
    public static bool operator >(DotnetVersion left, DotnetVersion right) => Compare(left, right) > 0;
    public static bool operator <=(DotnetVersion left, DotnetVersion right) => Compare(left, right) <= 0;
    public static bool operator >=(DotnetVersion left, DotnetVersion right) => Compare(left, right) >= 0;

    public override string ToString() => IsPrerelease
        ? string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}-{Prerelease}")
        : string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");

    private static int Compare(DotnetVersion? left, DotnetVersion? right) =>
        left is null ? (right is null ? 0 : -1) : left.CompareTo(right);

    // Semantic versioning rules: a release is newer than any prerelease of the same version,
    // and prerelease labels compare part by part (numbers as numbers).
    private static int ComparePrerelease(string? left, string? right)
    {
        var leftEmpty = string.IsNullOrEmpty(left);
        var rightEmpty = string.IsNullOrEmpty(right);
        if (leftEmpty || rightEmpty)
        {
            return leftEmpty == rightEmpty ? 0 : leftEmpty ? 1 : -1;
        }

        var a = left!.Split('.');
        var b = right!.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var aNumber = TryNumber(a[i], out var x);
            var bNumber = TryNumber(b[i], out var y);
            var c = (aNumber, bNumber) switch
            {
                (true, true) => x.CompareTo(y),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a[i], b[i]),
            };
            if (c != 0)
            {
                return c;
            }
        }

        return a.Length.CompareTo(b.Length);
    }

    private static bool TryNumber(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
