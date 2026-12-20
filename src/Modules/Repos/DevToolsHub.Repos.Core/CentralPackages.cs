using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Repos.Core;

/// <summary>A package as one project references it.</summary>
public sealed record ProjectPackage(string Project, string Id, string Version);

/// <summary>A package of the repository: the version that goes to Directory.Packages.props and who uses what.</summary>
public sealed record CentralPackage(string Id, string Version, IReadOnlyList<ProjectPackage> Uses, bool AlreadyCentral)
{
    /// <summary>Projects asked for another version than <see cref="Version"/>.</summary>
    public IReadOnlyList<ProjectPackage> Conflicts { get; } = [.. Uses.Where(u => !u.Version.Equals(Version, StringComparison.OrdinalIgnoreCase))];

    public bool HasConflict => Conflicts.Count > 0;
}

/// <summary>A property every project sets to the same value: it can move to Directory.Build.props.</summary>
public sealed record CommonProperty(string Name, string Value);

/// <summary>A file the migration writes: <see cref="Before"/> is null for a new file.</summary>
public sealed record FileChange(string Path, string? Before, string After)
{
    public bool IsNew => Before is null;
}

/// <summary>What a repository has, before it moves to central package management.</summary>
public sealed record CentralPackagesAnalysis(
    string Root,
    IReadOnlyList<string> Projects,
    IReadOnlyList<CentralPackage> Packages,
    IReadOnlyList<CommonProperty> CommonProperties,
    IReadOnlyList<string> Warnings,
    bool HasPackagesProps,
    bool HasBuildProps)
{
    public string PackagesPropsPath => Path.Combine(Root, "Directory.Packages.props");

    public string BuildPropsPath => Path.Combine(Root, "Directory.Build.props");
}

/// <summary>
/// Moves the package versions of every project of a repository to one Directory.Packages.props
/// (central package management: <c>ManagePackageVersionsCentrally</c>), and the properties every project
/// repeats (TargetFramework, Nullable...) to Directory.Build.props. Projects keep their own layout: only
/// the moved attributes and elements go.
/// </summary>
public static class CentralPackages
{
    /// <summary>Properties that name one project: never common, even when two projects agree.</summary>
    private static readonly HashSet<string> s_perProject = new(StringComparer.OrdinalIgnoreCase)
    {
        "AssemblyName", "RootNamespace", "OutputType", "ProjectGuid", "UserSecretsId", "PackageId", "ApplicationIcon",
        "ApplicationManifest", "StartupObject", "Description", "Title", "Product", "AssemblyTitle", "DocumentationFile",
        "IsPackable", "IsTestProject", "IsPublishable", "PackageTags", "ToolCommandName", "PackAsTool",
        "ManagePackageVersionsCentrally",
    };

    public static CentralPackagesAnalysis Analyse(string root)
    {
        root = Path.GetFullPath(root);
        var warnings = new List<string>();
        var projects = new List<(string Path, XDocument Doc)>();
        foreach (var path in FolderWalker.Files(root, IsProjectFile))
        {
            try
            {
                var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
                if (doc.Root?.Attribute("Sdk") is null && !doc.Root!.Elements().Any(e => e.Name.LocalName == "Sdk"))
                {
                    warnings.Add($"{FolderWalker.Relative(root, path)} is an old-style project: left as it is.");
                    continue;
                }

                projects.Add((path, doc));
            }
            catch (XmlException ex)
            {
                warnings.Add($"{FolderWalker.Relative(root, path)} isn't valid XML: {ex.Message}");
            }
        }

        var packagesProps = Path.Combine(root, "Directory.Packages.props");
        var central = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(packagesProps) && TryLoad(packagesProps, warnings, root) is { } existing)
        {
            foreach (var item in Elements(existing, "PackageVersion"))
            {
                if (item.Attribute("Include")?.Value is { } id && ReadVersion(item) is { } version)
                {
                    central[id] = version;
                }
            }
        }

        var buildProps = Path.Combine(root, "Directory.Build.props");
        var existingProperties = File.Exists(buildProps) && TryLoad(buildProps, warnings, root) is { } build
            ? PlainProperties(build)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var nested in FolderWalker.Files(root, n => n.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase)
                                                             || n.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)))
        {
            if (!string.Equals(Path.GetDirectoryName(nested), root, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{FolderWalker.Relative(root, nested)} sits below the root: the projects under it don't see the root's file unless it imports it.");
            }
        }

        var uses = new List<ProjectPackage>();
        foreach (var (path, doc) in projects)
        {
            foreach (var reference in Elements(doc, "PackageReference"))
            {
                if (reference.Attribute("Include")?.Value is { Length: > 0 } id && ReadVersion(reference) is { } version)
                {
                    uses.Add(new ProjectPackage(path, id, version));
                }
            }
        }

        var packages = uses
            .GroupBy(u => u.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => central.TryGetValue(g.Key, out var set)
                ? new CentralPackage(g.First().Id, set, [.. g], AlreadyCentral: true)
                : new CentralPackage(g.First().Id, Highest(g.Select(u => u.Version)), [.. g], AlreadyCentral: false))
            .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var common = new List<CommonProperty>();
        if (projects.Count >= 2)
        {
            var perProject = projects.Select(p => PlainProperties(p.Doc)).ToList();
            foreach (var (name, value) in perProject[0])
            {
                if (s_perProject.Contains(name) || !perProject.TrueForAll(p => p.TryGetValue(name, out var other) && other == value))
                {
                    continue;
                }

                if (existingProperties.TryGetValue(name, out var already) && already != value)
                {
                    warnings.Add($"Every project sets {name} to {value}, but Directory.Build.props says {already}: left in the projects.");
                    continue;
                }

                common.Add(new CommonProperty(name, value));
            }
        }

        return new CentralPackagesAnalysis(root, [.. projects.Select(p => p.Path)], packages, common, warnings,
            File.Exists(packagesProps), File.Exists(buildProps));
    }

    /// <summary>
    /// The files to write: every project without its versions (and without the moved properties),
    /// Directory.Packages.props with every version, and Directory.Build.props with the moved properties.
    /// </summary>
    /// <param name="keepOwnVersions">A project that asked for another version keeps it, as VersionOverride.</param>
    public static IReadOnlyList<FileChange> Plan(CentralPackagesAnalysis analysis, IReadOnlyCollection<string> propertiesToMove, bool keepOwnVersions)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(propertiesToMove);
        var moving = analysis.CommonProperties.Where(p => propertiesToMove.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var versions = analysis.Packages.ToDictionary(p => p.Id, p => p.Version, StringComparer.OrdinalIgnoreCase);
        var changes = new List<FileChange>();

        foreach (var path in analysis.Projects)
        {
            var before = File.ReadAllText(path);
            var doc = XDocument.Parse(before, LoadOptions.PreserveWhitespace);
            foreach (var reference in Elements(doc, "PackageReference").ToList())
            {
                if (reference.Attribute("Include")?.Value is not { } id || ReadVersion(reference) is not { } own || !versions.TryGetValue(id, out var version))
                {
                    continue;
                }

                reference.Attribute("Version")?.Remove();
                if (reference.Elements().FirstOrDefault(e => e.Name.LocalName == "Version") is { } element)
                {
                    RemoveWithIndent(element);
                }

                if (keepOwnVersions && !own.Equals(version, StringComparison.OrdinalIgnoreCase))
                {
                    reference.SetAttributeValue("VersionOverride", own);
                }
            }

            foreach (var group in PlainPropertyGroups(doc).ToList())
            {
                foreach (var property in group.Elements().Where(e => e.Attribute("Condition") is null && moving.Exists(m => m.Name.Equals(e.Name.LocalName, StringComparison.OrdinalIgnoreCase))).ToList())
                {
                    RemoveWithIndent(property);
                }

                if (!group.Elements().Any() && !group.Nodes().OfType<XComment>().Any())
                {
                    RemoveWithIndent(group);
                }
            }

            var after = Write(doc, before);
            if (after != before)
            {
                changes.Add(new FileChange(path, before, after));
            }
        }

        if (analysis.Packages.Count > 0 || analysis.HasPackagesProps)
        {
            changes.Add(PackagesProps(analysis));
        }

        if (moving.Count > 0)
        {
            changes.Add(BuildProps(analysis, moving));
        }

        return [.. changes.Where(c => c.After != c.Before)];
    }

    public static async Task ApplyAsync(IEnumerable<FileChange> changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        foreach (var change in changes)
        {
            var bom = change.Before is not null && File.Exists(change.Path) && HasBom(change.Path);
            await File.WriteAllTextAsync(change.Path, change.After, new UTF8Encoding(bom), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The highest of the versions: 1.10.0 over 1.9.2, a release over its previews.</summary>
    public static string Highest(IEnumerable<string> versions) =>
        versions.Distinct(StringComparer.OrdinalIgnoreCase).Order(Comparer<string>.Create(CompareVersions)).Last();

    public static int CompareVersions(string? left, string? right)
    {
        var (leftNumber, leftLabel) = Split(left ?? string.Empty);
        var (rightNumber, rightLabel) = Split(right ?? string.Empty);
        if (leftNumber is not null && rightNumber is not null)
        {
            var byNumber = leftNumber.CompareTo(rightNumber);
            if (byNumber != 0)
            {
                return byNumber;
            }

            // 1.0.0-preview < 1.0.0
            return (leftLabel.Length == 0, rightLabel.Length == 0) switch
            {
                (true, false) => 1,
                (false, true) => -1,
                _ => string.Compare(leftLabel, rightLabel, StringComparison.OrdinalIgnoreCase),
            };
        }

        // A range or an MSBuild property can't be compared: a number wins over it.
        return (leftNumber is null, rightNumber is null) switch
        {
            (true, false) => -1,
            (false, true) => 1,
            _ => string.Compare(left, right, StringComparison.OrdinalIgnoreCase),
        };

        static (Version? Number, string Label) Split(string text)
        {
            var dash = text.IndexOf('-', StringComparison.Ordinal);
            var number = dash < 0 ? text : text[..dash];
            var label = dash < 0 ? string.Empty : text[(dash + 1)..];
            var plus = label.IndexOf('+', StringComparison.Ordinal);
            label = plus < 0 ? label : label[..plus];
            if (!number.Contains('.', StringComparison.Ordinal))
            {
                number += ".0";
            }

            return (Version.TryParse(number, out var parsed) ? parsed : null, label);
        }
    }

    private static bool IsProjectFile(string name) =>
        name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);

    private static XDocument? TryLoad(string path, List<string> warnings, string root)
    {
        try
        {
            return XDocument.Load(path, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            warnings.Add($"{FolderWalker.Relative(root, path)} isn't valid XML: {ex.Message}");
            return null;
        }
    }

    private static IEnumerable<XElement> Elements(XDocument doc, string name) =>
        doc.Descendants().Where(e => e.Name.LocalName == name);

    private static string? ReadVersion(XElement item)
    {
        var version = item.Attribute("Version")?.Value ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value;
        return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
    }

    private static IEnumerable<XElement> PlainPropertyGroups(XDocument doc) =>
        doc.Root?.Elements().Where(e => e.Name.LocalName == "PropertyGroup" && e.Attribute("Condition") is null) ?? [];

    /// <summary>Properties set outside any condition, last one wins (as MSBuild reads them).</summary>
    private static Dictionary<string, string> PlainProperties(XDocument doc)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in PlainPropertyGroups(doc).SelectMany(g => g.Elements()))
        {
            if (property.Attribute("Condition") is null && !property.HasElements)
            {
                properties[property.Name.LocalName] = property.Value.Trim();
            }
        }

        return properties;
    }

    /// <summary>Removes the node and the line it was on.</summary>
    private static void RemoveWithIndent(XNode node)
    {
        if (node.PreviousNode is XText { Value: var space } text && string.IsNullOrWhiteSpace(space))
        {
            text.Remove();
        }

        node.Remove();
    }

    private static FileChange PackagesProps(CentralPackagesAnalysis analysis)
    {
        var path = analysis.PackagesPropsPath;
        var missing = analysis.Packages.Where(p => !p.AlreadyCentral).ToList();
        if (!analysis.HasPackagesProps)
        {
            var text = new StringBuilder();
            text.Append("<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n  <ItemGroup>\n");
            foreach (var package in missing)
            {
                text.Append(CultureInfo.InvariantCulture, $"    <PackageVersion Include=\"{Escape(package.Id)}\" Version=\"{Escape(package.Version)}\" />\n");
            }

            text.Append("  </ItemGroup>\n</Project>\n");
            return new FileChange(path, null, text.ToString());
        }

        var before = File.ReadAllText(path);
        var doc = XDocument.Parse(before, LoadOptions.PreserveWhitespace);
        var root = doc.Root!;
        var ns = root.Name.Namespace;
        if (!Elements(doc, "ManagePackageVersionsCentrally").Any())
        {
            var group = PlainPropertyGroups(doc).FirstOrDefault() ?? AddChild(root, new XElement(ns + "PropertyGroup"), first: true);
            AddChild(group, new XElement(ns + "ManagePackageVersionsCentrally", "true"));
        }

        if (missing.Count > 0)
        {
            var items = Elements(doc, "PackageVersion").FirstOrDefault()?.Parent ?? AddChild(root, new XElement(ns + "ItemGroup"));
            foreach (var package in missing)
            {
                AddChild(items, new XElement(ns + "PackageVersion", new XAttribute("Include", package.Id), new XAttribute("Version", package.Version)));
            }
        }

        return new FileChange(path, before, Write(doc, before));
    }

    private static FileChange BuildProps(CentralPackagesAnalysis analysis, IReadOnlyList<CommonProperty> moving)
    {
        var path = analysis.BuildPropsPath;
        if (!analysis.HasBuildProps)
        {
            var text = new StringBuilder("<Project>\n  <PropertyGroup>\n");
            foreach (var property in moving)
            {
                text.Append(CultureInfo.InvariantCulture, $"    <{property.Name}>{Escape(property.Value)}</{property.Name}>\n");
            }

            text.Append("  </PropertyGroup>\n</Project>\n");
            return new FileChange(path, null, text.ToString());
        }

        var before = File.ReadAllText(path);
        var doc = XDocument.Parse(before, LoadOptions.PreserveWhitespace);
        var root = doc.Root!;
        var existing = PlainProperties(doc);
        var group = PlainPropertyGroups(doc).FirstOrDefault() ?? AddChild(root, new XElement(root.Name.Namespace + "PropertyGroup"), first: true);
        foreach (var property in moving.Where(p => !existing.ContainsKey(p.Name)))
        {
            AddChild(group, new XElement(root.Name.Namespace + property.Name, property.Value));
        }

        return new FileChange(path, before, Write(doc, before));
    }

    /// <summary>Adds a child on its own line, indented like its siblings (two spaces deeper than the parent).</summary>
    private static XElement AddChild(XElement parent, XElement child, bool first = false)
    {
        var parentIndent = IndentOf(parent);
        var unit = parentIndent.Contains('\t', StringComparison.Ordinal) ? "\t" : "  ";
        var indent = parent.Elements().FirstOrDefault() is { } sibling ? IndentOf(sibling) : parentIndent + unit;
        if (first && parent.FirstNode is { } head)
        {
            head.AddBeforeSelf(new XText("\n" + indent), child);
            return child;
        }

        if (parent.LastNode is XText { Value: var tail } closing && string.IsNullOrWhiteSpace(tail))
        {
            closing.AddBeforeSelf(new XText("\n" + indent), child);
        }
        else
        {
            parent.Add(new XText("\n" + indent), child, new XText("\n" + parentIndent));
        }

        return child;
    }

    private static string IndentOf(XElement element)
    {
        if (element.PreviousNode is XText { Value: var space } && string.IsNullOrWhiteSpace(space))
        {
            var newline = space.LastIndexOf('\n');
            return newline < 0 ? space : space[(newline + 1)..];
        }

        return string.Empty;
    }

    /// <summary>The document as text, keeping the original's declaration, line endings and last newline.</summary>
    private static string Write(XDocument doc, string original)
    {
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = doc.Declaration is null,
            NewLineHandling = NewLineHandling.None,
            Indent = false,
            Encoding = new UTF8Encoding(false),
        };
        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(new StringWriter(builder, CultureInfo.InvariantCulture), settings))
        {
            doc.Save(writer);
        }

        var text = builder.ToString();
        if (doc.Declaration is not null)
        {
            // XmlWriter writes the declaration of the StringWriter (utf-16): put the file's own back.
            var end = text.IndexOf("?>", StringComparison.Ordinal);
            var start = original.IndexOf("<?xml", StringComparison.Ordinal);
            var originalEnd = original.IndexOf("?>", StringComparison.Ordinal);
            if (end > 0 && start >= 0 && originalEnd > start)
            {
                var next = original.IndexOf('<', originalEnd + 2);
                var gap = next < 0 ? "\n" : original[(originalEnd + 2)..next];
                text = original[start..(originalEnd + 2)] + gap + text[(end + 2)..].TrimStart();
            }
        }

        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var trailing = original[(original.TrimEnd().Length)..];
        text = text.TrimEnd() + trailing.Replace("\r\n", "\n", StringComparison.Ordinal);
        return original.Contains("\r\n", StringComparison.Ordinal) ? text.Replace("\n", "\r\n", StringComparison.Ordinal) : text;
    }

    private static string Escape(string text) =>
        text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal);

    private static bool HasBom(string path)
    {
        Span<byte> head = stackalloc byte[3];
        using var stream = File.OpenRead(path);
        return stream.Read(head) == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
    }
}
