using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public enum SettingDifferenceKind
{
    Same,
    Changed,

    /// <summary>Only the left file has the key: on top of it, the right file leaves it as it is.</summary>
    OnlyLeft,

    /// <summary>Only the right file has the key: it adds it.</summary>
    OnlyRight,
}

public sealed record SettingDifference(string Key, string? Left, string? Right, SettingDifferenceKind Kind);

public sealed record SettingsComparison(IReadOnlyList<SettingDifference> Rows, string? Error)
{
    public bool Success => Error is null;

    public int Count(SettingDifferenceKind kind) => Rows.Count(r => r.Kind == kind);
}

/// <summary>Compares two appsettings files key by key, and finds what an environment file really changes.</summary>
public static partial class SettingsComparer
{
    /// <summary>
    /// Every key of both files with its two values. Keys are compared ignoring case, like .NET
    /// configuration; the order is the left file's, then the keys only the right file has.
    /// </summary>
    public static SettingsComparison Compare(string left, string right)
    {
        var a = SettingsFlattener.Flatten(left);
        if (!a.Success)
        {
            return new([], "Left file: " + a.Error);
        }

        var b = SettingsFlattener.Flatten(right);
        if (!b.Success)
        {
            return new([], "Right file: " + b.Error);
        }

        var rightValues = b.Entries.ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);
        var leftKeys = new HashSet<string>(a.Entries.Select(e => e.Key), StringComparer.OrdinalIgnoreCase);
        var rows = new List<SettingDifference>(a.Entries.Count + b.Entries.Count);
        foreach (var entry in a.Entries)
        {
            rows.Add(rightValues.TryGetValue(entry.Key, out var value)
                ? new(entry.Key, entry.Value, value, string.Equals(entry.Value, value, StringComparison.Ordinal) ? SettingDifferenceKind.Same : SettingDifferenceKind.Changed)
                : new(entry.Key, entry.Value, null, SettingDifferenceKind.OnlyLeft));
        }

        rows.AddRange(b.Entries.Where(e => !leftKeys.Contains(e.Key)).Select(e => new SettingDifference(e.Key, null, e.Value, SettingDifferenceKind.OnlyRight)));
        return new(rows, null);
    }

    /// <summary>
    /// The settings the environment file sets to something the base file doesn't already have:
    /// what has to go into the environment's variable group, and nothing more.
    /// </summary>
    public static FlattenResult Changes(string baseJson, string environmentJson)
    {
        var comparison = Compare(baseJson, environmentJson);
        if (!comparison.Success)
        {
            return new([], comparison.Error!.Replace("Left file", "Base file", StringComparison.Ordinal).Replace("Right file", "Environment file", StringComparison.Ordinal));
        }

        return new([.. comparison.Rows
            .Where(r => r.Kind is SettingDifferenceKind.Changed or SettingDifferenceKind.OnlyRight)
            .Select(r => new SettingEntry(r.Key, r.Right!))], null);
    }

    /// <summary>"Production" for appsettings.Production.json; null for appsettings.json or any other name.</summary>
    public static string? EnvironmentOf(string fileName)
    {
        var match = EnvironmentFile().Match(Path.GetFileName(fileName));
        return match.Success ? match.Groups["env"].Value : null;
    }

    /// <summary>The appsettings.&lt;Environment&gt;.json files next to a base file, by environment name.</summary>
    public static IReadOnlyList<string> EnvironmentFilesNextTo(string basePath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(basePath));
        if (folder is null || !Directory.Exists(folder))
        {
            return [];
        }

        var stem = Path.GetFileNameWithoutExtension(basePath);
        try
        {
            return [.. Directory.EnumerateFiles(folder, stem + ".*.json")
                .Where(p => EnvironmentOf(p) is not null && string.Equals(BaseNameOf(p), Path.GetFileName(basePath), StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>appsettings.json for appsettings.Production.json (the name of the file it goes on top of).</summary>
    public static string? BaseNameOf(string environmentFile)
    {
        var match = EnvironmentFile().Match(Path.GetFileName(environmentFile));
        return match.Success ? match.Groups["stem"].Value + ".json" : null;
    }

    // appsettings.Production.json, appsettings.Development.json; also secrets.Staging.json and the like.
    // Not appsettings.json, and not a name with more than one part between (they aren't environments).
    [GeneratedRegex(@"^(?<stem>[^.]+)\.(?<env>[^.]+)\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentFile();
}
