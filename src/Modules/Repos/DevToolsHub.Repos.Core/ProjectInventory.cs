using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Repos.Core;

public enum SupportState
{
    Supported,

    /// <summary>Support ends within six months.</summary>
    EndingSoon,

    OutOfSupport,

    /// <summary>netstandard, or a moniker this table doesn't know.</summary>
    Unknown,
}

/// <summary>A target framework and where it stands with Microsoft's support.</summary>
public sealed record FrameworkInfo(string Moniker, string Name, SupportState State, DateOnly? EndOfSupport)
{
    public string StateText => State switch
    {
        SupportState.Supported => EndOfSupport is { } end ? $"Supported until {end:MMM yyyy}" : "Supported",
        SupportState.EndingSoon => $"Support ends {EndOfSupport:d MMM yyyy}",
        SupportState.OutOfSupport => EndOfSupport is { } ended ? $"Out of support since {ended:MMM yyyy}" : "Out of support",
        _ => "No end date (a standard, or unknown)",
    };

    /// <summary>A few words for a table cell; <see cref="StateText"/> has the date.</summary>
    public string ShortText => State switch
    {
        SupportState.Supported => EndOfSupport is { } end ? $"Until {end:MMM yyyy}" : "Supported",
        SupportState.EndingSoon => $"Ends {EndOfSupport:d MMM}",
        SupportState.OutOfSupport => "Out of support",
        _ => "No end date",
    };
}

/// <summary>
/// End-of-support dates of .NET and .NET Framework, from Microsoft's support policy. Update this table when
/// a version ships (every November). .NET Framework 4.6.2 and later follow Windows: no fixed date.
/// </summary>
public static class DotnetSupport
{
    private static readonly Dictionary<string, (string Name, DateOnly? End)> s_known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["net11.0"] = (".NET 11", new DateOnly(2028, 11, 14)),
        ["net10.0"] = (".NET 10 (LTS)", new DateOnly(2028, 11, 14)),
        ["net9.0"] = (".NET 9", new DateOnly(2026, 11, 10)),
        ["net8.0"] = (".NET 8 (LTS)", new DateOnly(2026, 11, 10)),
        ["net7.0"] = (".NET 7", new DateOnly(2024, 5, 14)),
        ["net6.0"] = (".NET 6 (LTS)", new DateOnly(2024, 11, 12)),
        ["net5.0"] = (".NET 5", new DateOnly(2022, 5, 10)),
        ["netcoreapp3.1"] = (".NET Core 3.1", new DateOnly(2022, 12, 13)),
        ["netcoreapp3.0"] = (".NET Core 3.0", new DateOnly(2020, 3, 3)),
        ["netcoreapp2.2"] = (".NET Core 2.2", new DateOnly(2019, 12, 23)),
        ["netcoreapp2.1"] = (".NET Core 2.1", new DateOnly(2021, 8, 21)),
        ["netcoreapp2.0"] = (".NET Core 2.0", new DateOnly(2018, 10, 1)),
        ["netcoreapp1.1"] = (".NET Core 1.1", new DateOnly(2019, 6, 27)),
        ["netcoreapp1.0"] = (".NET Core 1.0", new DateOnly(2019, 6, 27)),
        ["net481"] = (".NET Framework 4.8.1", null),
        ["net48"] = (".NET Framework 4.8", null),
        ["net472"] = (".NET Framework 4.7.2", null),
        ["net471"] = (".NET Framework 4.7.1", null),
        ["net47"] = (".NET Framework 4.7", null),
        ["net462"] = (".NET Framework 4.6.2", null),
        ["net461"] = (".NET Framework 4.6.1", new DateOnly(2022, 4, 26)),
        ["net46"] = (".NET Framework 4.6", new DateOnly(2022, 4, 26)),
        ["net452"] = (".NET Framework 4.5.2", new DateOnly(2022, 4, 26)),
        ["net451"] = (".NET Framework 4.5.1", new DateOnly(2016, 1, 12)),
        ["net45"] = (".NET Framework 4.5", new DateOnly(2016, 1, 12)),
        ["net40"] = (".NET Framework 4.0", new DateOnly(2016, 1, 12)),
        ["net35"] = (".NET Framework 3.5", new DateOnly(2029, 1, 9)),
    };

    /// <summary>What a moniker is ("net8.0-windows" is .NET 8) and how long it's supported, seen from <paramref name="today"/>.</summary>
    public static FrameworkInfo Describe(string moniker, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(moniker);
        var tfm = moniker.Trim();
        var baseTfm = tfm.Split('-')[0];
        if (baseTfm.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase))
        {
            return new FrameworkInfo(tfm, ".NET Standard " + baseTfm["netstandard".Length..], SupportState.Unknown, null);
        }

        if (baseTfm.StartsWith('v') && baseTfm.Length > 1 && char.IsDigit(baseTfm[1]))
        {
            // Old-style projects: <TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion>.
            baseTfm = "net" + baseTfm[1..].Replace(".", string.Empty, StringComparison.Ordinal);
        }

        if (!s_known.TryGetValue(baseTfm, out var known))
        {
            // A newer .NET than the table knows is supported.
            if (baseTfm.StartsWith("net", StringComparison.OrdinalIgnoreCase) && baseTfm.Contains('.', StringComparison.Ordinal)
                && int.TryParse(baseTfm[3..baseTfm.IndexOf('.', StringComparison.Ordinal)], NumberStyles.None, CultureInfo.InvariantCulture, out var major) && major > 11)
            {
                return new FrameworkInfo(tfm, $".NET {major}", SupportState.Supported, null);
            }

            return new FrameworkInfo(tfm, tfm, SupportState.Unknown, null);
        }

        var name = tfm.Length > baseTfm.Length && tfm.Contains('-', StringComparison.Ordinal) ? $"{known.Name} ({tfm[(tfm.IndexOf('-', StringComparison.Ordinal) + 1)..]})" : known.Name;
        var state = known.End switch
        {
            null => SupportState.Supported,
            { } end when end < today => SupportState.OutOfSupport,
            { } end when end <= today.AddMonths(6) => SupportState.EndingSoon,
            _ => SupportState.Supported,
        };
        return new FrameworkInfo(tfm, name, state, known.End);
    }
}

/// <summary>One project: what it targets, what kind of project it is, and what it references.</summary>
public sealed record ProjectInfo(
    string Path,
    string Name,
    string? Repository,
    IReadOnlyList<string> TargetFrameworks,
    string Sdk,
    bool SdkStyle,
    string OutputType,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<PackageInfo> Packages,
    string? GlobalJsonSdk,
    string? Error)
{
    public bool IsTestProject => Packages.Any(p => p.Id.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                                                   || p.Id.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
                                                   || p.Id.Equals("NUnit", StringComparison.OrdinalIgnoreCase)
                                                   || p.Id.Equals("MSTest", StringComparison.OrdinalIgnoreCase)
                                                   || p.Id.Equals("MSTest.TestFramework", StringComparison.OrdinalIgnoreCase));
}

public sealed record PackageInfo(string Id, string? Version);

/// <summary>
/// Reads the .csproj, .fsproj and .vbproj files under a folder. It reads the XML (no MSBuild evaluation), and
/// follows what most repositories use: TargetFramework(s) from the project or the Directory.Build.props above
/// it, versions from Directory.Packages.props, and the SDK from the nearest global.json.
/// </summary>
public static class ProjectInventory
{
    public static bool IsProjectFile(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        return fileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
               || fileName.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<ProjectInfo> Scan(string root, CancellationToken cancellationToken = default)
    {
        var projects = new List<ProjectInfo>();
        var props = new Dictionary<string, XDocument?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in FolderWalker.Files(root, IsProjectFile, cancellationToken: cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            projects.Add(Read(file, props));
        }

        return projects;
    }

    /// <summary>Reads one project file; <paramref name="cache"/> keeps the .props files read so far.</summary>
    public static ProjectInfo Read(string path, Dictionary<string, XDocument?>? cache = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        cache ??= new Dictionary<string, XDocument?>(StringComparer.OrdinalIgnoreCase);
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var repository = FolderWalker.RepositoryOf(path);
        XDocument document;
        try
        {
            document = XDocument.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return new ProjectInfo(path, name, repository, [], string.Empty, false, string.Empty, [], [], null, ex.Message);
        }

        var root = document.Root!;
        var sdk = (string?)root.Attribute("Sdk")
                  ?? root.Elements().FirstOrDefault(e => e.Name.LocalName == "Sdk")?.Attribute("Name")?.Value
                  ?? root.Elements().FirstOrDefault(e => e.Name.LocalName == "Import" && ((string?)e.Attribute("Sdk"))?.Length > 0)?.Attribute("Sdk")?.Value;
        var sdkStyle = sdk is not null;
        var chain = PropsChain(path, cache).ToList();

        string? Property(string property) =>
            Value(root, property) ?? chain.Select(p => p is null ? null : Value(p.Root!, property)).FirstOrDefault(v => v is not null);

        var frameworks = (Property("TargetFrameworks") ?? Property("TargetFramework") ?? Property("TargetFrameworkVersion") ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(f => !f.Contains("$(", StringComparison.Ordinal))
            .ToList();
        var outputType = Property("OutputType") ?? (sdk?.EndsWith(".Web", StringComparison.OrdinalIgnoreCase) == true ? "Exe" : "Library");

        var references = root.Descendants().Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => (string?)e.Attribute("Include"))
            .OfType<string>()
            .Select(r => System.IO.Path.GetFileNameWithoutExtension(r.Replace('\\', System.IO.Path.DirectorySeparatorChar)))
            .ToList();

        var central = CentralVersions(path, cache);
        var packages = root.Descendants().Where(e => e.Name.LocalName == "PackageReference")
            .Select(e => (Id: (string?)e.Attribute("Include") ?? (string?)e.Attribute("Update"),
                Version: (string?)e.Attribute("Version") ?? (string?)e.Attribute("VersionOverride")
                         ?? e.Elements().FirstOrDefault(c => c.Name.LocalName == "Version")?.Value))
            .Where(p => p.Id is not null)
            .Select(p => new PackageInfo(p.Id!, p.Version ?? central.GetValueOrDefault(p.Id!)))
            .Concat(root.Descendants().Where(e => e.Name.LocalName == "Reference" && ((string?)e.Attribute("Include"))?.Contains("Version=", StringComparison.Ordinal) == true)
                .Select(e => ((string)e.Attribute("Include")!).Split(',', StringSplitOptions.TrimEntries))
                .Select(parts => new PackageInfo(parts[0], parts.FirstOrDefault(p => p.StartsWith("Version=", StringComparison.Ordinal))?["Version=".Length..])))
            .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ProjectInfo(path, name, repository, frameworks, sdk ?? "(old-style project)", sdkStyle, outputType, references, packages,
            GlobalJsonSdk(path, repository), null);
    }

    private static string? Value(XElement root, string property) =>
        root.Elements().Where(e => e.Name.LocalName == "PropertyGroup")
            .SelectMany(g => g.Elements().Where(e => e.Name.LocalName == property))
            .Select(e => e.Value.Trim())
            .FirstOrDefault(v => v.Length > 0);

    // Directory.Build.props files from the project's folder up to its repository (MSBuild imports the nearest one;
    // a props file that imports its parent is common, so all of them are read, nearest first).
    private static IEnumerable<XDocument?> PropsChain(string project, Dictionary<string, XDocument?> cache)
    {
        var stop = FolderWalker.RepositoryOf(project);
        var folder = System.IO.Path.GetDirectoryName(project);
        while (!string.IsNullOrEmpty(folder))
        {
            var props = System.IO.Path.Combine(folder, "Directory.Build.props");
            if (File.Exists(props))
            {
                yield return Load(props, cache);
            }

            if (stop is not null && string.Equals(folder, stop, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }

            folder = System.IO.Path.GetDirectoryName(folder);
        }
    }

    private static Dictionary<string, string> CentralVersions(string project, Dictionary<string, XDocument?> cache)
    {
        var folder = System.IO.Path.GetDirectoryName(project);
        var stop = FolderWalker.RepositoryOf(project);
        while (!string.IsNullOrEmpty(folder))
        {
            var props = System.IO.Path.Combine(folder, "Directory.Packages.props");
            if (File.Exists(props) && Load(props, cache) is { Root: { } root })
            {
                return root.Descendants().Where(e => e.Name.LocalName == "PackageVersion")
                    .Select(e => (Id: (string?)e.Attribute("Include"), Version: (string?)e.Attribute("Version")))
                    .Where(p => p.Id is not null && p.Version is not null)
                    .DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(p => p.Id!, p => p.Version!, StringComparer.OrdinalIgnoreCase);
            }

            if (stop is not null && string.Equals(folder, stop, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            folder = System.IO.Path.GetDirectoryName(folder);
        }

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    private static string? GlobalJsonSdk(string project, string? repository)
    {
        var folder = System.IO.Path.GetDirectoryName(project);
        while (!string.IsNullOrEmpty(folder))
        {
            var file = System.IO.Path.Combine(folder, "global.json");
            if (File.Exists(file))
            {
                try
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (json.RootElement.TryGetProperty("sdk", out var sdk) && sdk.TryGetProperty("version", out var version))
                    {
                        var roll = sdk.TryGetProperty("rollForward", out var r) ? $" ({r.GetString()})" : string.Empty;
                        return version.GetString() + roll;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    return null;
                }

                return null;
            }

            if (repository is not null && string.Equals(folder, repository, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            folder = System.IO.Path.GetDirectoryName(folder);
        }

        return null;
    }

    private static XDocument? Load(string path, Dictionary<string, XDocument?> cache)
    {
        if (!cache.TryGetValue(path, out var document))
        {
            try
            {
                document = XDocument.Load(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                document = null;
            }

            cache[path] = document;
        }

        return document;
    }

    /// <summary>The inventory as CSV (Excel opens it): one row per project.</summary>
    public static string ToCsv(IEnumerable<ProjectInfo> projects, string root, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(projects);
        var lines = new List<string> { "Project,Repository,Path,Target frameworks,Support,SDK,Output,global.json SDK,Project references,Packages" };
        foreach (var p in projects)
        {
            var support = string.Join(" / ", p.TargetFrameworks.Select(f => DotnetSupport.Describe(f, today).StateText).Distinct());
            lines.Add(string.Join(',', new[]
            {
                p.Name, p.Repository is null ? string.Empty : System.IO.Path.GetFileName(p.Repository), FolderWalker.Relative(root, p.Path),
                string.Join(';', p.TargetFrameworks), support, p.Sdk, p.OutputType, p.GlobalJsonSdk ?? string.Empty,
                p.ProjectReferences.Count.ToString(CultureInfo.InvariantCulture), p.Packages.Count.ToString(CultureInfo.InvariantCulture),
            }.Select(Csv)));
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\n', ';']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
}
