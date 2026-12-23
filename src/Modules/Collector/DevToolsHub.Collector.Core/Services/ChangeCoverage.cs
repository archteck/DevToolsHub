using System.Globalization;
using System.Xml.Linq;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Collector.Core.Services;

/// <summary>Lines one after the other that no test runs.</summary>
public sealed record LineRange(string File, int From, int To)
{
    public string Text => From == To ? From.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{From}–{To}");
}

/// <summary>A changed file: how many of its changed lines run, how many of those a test runs, and the others.</summary>
public sealed record ChangedFileCoverage(string File, string Name, int Covered, int Measured, IReadOnlyList<LineRange> Untested)
{
    public int Missing => Measured - Covered;

    public bool HasUntested => Untested.Count > 0;

    public string CoveredText => string.Create(CultureInfo.InvariantCulture, $"{Covered:N0} of {Measured:N0}");
}

/// <summary>The changed lines of a branch against what the tests ran.</summary>
/// <param name="NotMeasured">Changed files that no report has.</param>
public sealed record ChangeCoverage(IReadOnlyList<ChangedFileCoverage> Files, IReadOnlyList<ChangedFile> NotMeasured)
{
    public int Measured => Files.Sum(f => f.Measured);

    public int Missing => Files.Sum(f => f.Missing);

    /// <summary>A line counts as tested when any of the reports says a test ran it.</summary>
    /// <param name="testFolders">Where the test projects are: their own code isn't measured.</param>
    public static ChangeCoverage Of(ChangedCode changes, IEnumerable<string> coberturaPaths, IReadOnlyCollection<string> testFolders)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(coberturaPaths);
        ArgumentNullException.ThrowIfNull(testFolders);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var hits = changes.Files.ToDictionary(f => f.Path, _ => new Dictionary<int, bool>(), comparer);
        var inReport = new HashSet<string>(comparer);
        foreach (var report in coberturaPaths)
        {
            var root = XDocument.Load(report).Root;
            var sources = root?.Element("sources")?.Elements("source").Select(s => s.Value).ToList() ?? [];
            foreach (var type in root?.Descendants("class") ?? [])
            {
                if (type.Attribute("filename")?.Value is not { Length: > 0 } name || Find(name, sources) is not { } file)
                {
                    continue;
                }

                inReport.Add(file);
                foreach (var line in type.Element("lines")?.Elements("line") ?? [])
                {
                    if (int.TryParse(line.Attribute("number")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                    {
                        hits[file][number] = hits[file].GetValueOrDefault(number) || line.Attribute("hits")?.Value is not (null or "0");
                    }
                }
            }
        }

        var files = new List<ChangedFileCoverage>();
        foreach (var file in changes.Files.Where(f => inReport.Contains(f.Path)))
        {
            var measured = hits[file.Path].Where(h => file.Lines.Contains(h.Key)).OrderBy(h => h.Key).ToList();
            if (measured.Count > 0)
            {
                files.Add(new(file.Path, file.Name, measured.Count(m => m.Value), measured.Count, Ranges(file.Path, measured)));
            }
        }

        return new ChangeCoverage(
            [.. files.OrderByDescending(f => f.Missing).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)],
            [.. changes.Files.Where(f => !inReport.Contains(f.Path) && !testFolders.Any(t => f.Path.StartsWith(Path.GetFullPath(t).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison)))]);

        string? Find(string name, List<string> sources)
        {
            foreach (var path in sources.Select(s => Path.Combine(s, name)).Prepend(name).Where(Path.IsPathFullyQualified))
            {
                if (Path.GetFullPath(path) is var full && hits.ContainsKey(full))
                {
                    return changes.Files.First(f => comparer.Equals(f.Path, full)).Path;
                }
            }

            // A build with ContinuousIntegrationBuild writes /_/src/Shop/Price.cs.
            var normal = name.Replace('\\', '/');
            return normal.StartsWith("/_/", StringComparison.Ordinal) || normal.StartsWith("_/", StringComparison.Ordinal)
                ? changes.Files.FirstOrDefault(f => normal[(normal.IndexOf("_/", StringComparison.Ordinal) + 2)..].Equals(f.Name, comparison))?.Path
                : null;
        }
    }

    // Blank lines and braces that don't run don't cut a block in two.
    private static List<LineRange> Ranges(string file, List<KeyValuePair<int, bool>> measured)
    {
        const int Gap = 3;
        var ranges = new List<LineRange>();
        var joins = false;
        foreach (var (line, covered) in measured)
        {
            if (covered)
            {
                joins = false;
                continue;
            }

            if (joins && line - ranges[^1].To <= Gap)
            {
                ranges[^1] = ranges[^1] with { To = line };
            }
            else
            {
                ranges.Add(new(file, line, line));
            }

            joins = true;
        }

        return ranges;
    }
}
