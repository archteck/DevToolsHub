using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Repos.Core;

/// <summary>How a source signs in, as the file has it. The values themselves are never read out.</summary>
public enum SourceCredentials
{
    None,

    /// <summary>A password encrypted for one Windows user.</summary>
    Encrypted,

    /// <summary>A password from an environment variable (%NAME%).</summary>
    FromEnvironment,

    /// <summary>The password itself, readable in the file.</summary>
    ClearText,
}

/// <summary>A package source of a nuget.config, with the packages that may come from it.</summary>
public sealed record NuGetSource(string Name, string Url)
{
    /// <summary>The name the source has in the file, to follow a rename; null for a new one.</summary>
    public string? OriginalName { get; init; }

    public bool IsDisabled { get; init; }

    /// <summary>http:// without a warning.</summary>
    public bool AllowInsecure { get; init; }

    /// <summary>Hours a version must have been public before NuGet picks it by itself (.NET SDK 11 and later); 0 for none.</summary>
    public int MinPublishAgeHours { get; init; }

    /// <summary>Package source mapping: exact IDs, or prefixes ending in *.</summary>
    public IReadOnlyList<string> Patterns { get; init; } = [];

    public SourceCredentials Credentials { get; init; }

    public bool IgnoresCertificateErrors { get; init; }

    public bool IsNuGetOrg => Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Host.EndsWith("nuget.org", StringComparison.OrdinalIgnoreCase);

    public bool IsAzureArtifacts => Uri.TryCreate(Url, UriKind.Absolute, out var u)
                                    && (u.Host.EndsWith("pkgs.dev.azure.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".pkgs.visualstudio.com", StringComparison.OrdinalIgnoreCase));

    public bool IsHttp => Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Something to look at in a nuget.config: a problem (restore fails, or a real risk) or advice.</summary>
public sealed record NuGetFinding(bool IsProblem, string Text);

/// <summary>Where a package of the repository comes from under the mapping.</summary>
public sealed record PackageOrigin(string Id, IReadOnlyList<string> Sources, string? Pattern);

/// <summary>
/// Reads and edits a nuget.config: package sources, which packages each may bring (package source mapping), and the
/// minimum age of a version. The rest of the file, comments and passwords included, stays as it was.
/// </summary>
public sealed class NuGetConfigFile
{
    public const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    /// <summary>.NET SDK 11.0.100 is the first one that reads minPublishAgeHours.</summary>
    public const int MaxAgeHours = 256204778;

    private static readonly string[] s_names = ["nuget.config", "NuGet.config", "NuGet.Config"];

    private readonly string _text;

    private NuGetConfigFile(string text) => _text = text;

    public IReadOnlyList<NuGetSource> Sources { get; private init; } = [];

    /// <summary>The file starts from nothing (&lt;clear /&gt;) instead of adding to the sources of the computer.</summary>
    public bool ClearsSources { get; private init; }

    /// <summary>Mapped names that no source of the file has.</summary>
    public IReadOnlyList<string> UnknownMappings { get; private init; } = [];

    /// <summary>The nuget.config of a folder, whatever its capitals, or null.</summary>
    public static string? PathIn(string folder) => s_names.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists);

    /// <summary>A file with only nuget.org, for a repository that has none.</summary>
    public static string NewFile { get; } =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <packageSources>\n    <clear />\n"
        + $"    <add key=\"nuget.org\" value=\"{NuGetOrg}\" protocolVersion=\"3\" />\n  </packageSources>\n"
        + "  <packageSourceMapping>\n    <clear />\n    <packageSource key=\"nuget.org\">\n      <package pattern=\"*\" />\n    </packageSource>\n  </packageSourceMapping>\n</configuration>\n";

    /// <exception cref="XmlException">The text isn't a nuget.config.</exception>
    public static NuGetConfigFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var root = Load(text).Root!;
        var declared = Section(root, "packageSources")?.Elements().ToList() ?? [];
        var disabled = Section(root, "disabledPackageSources")?.Elements("add").Where(e => Same((string?)e.Attribute("value"), "true"))
            .Select(e => (string?)e.Attribute("key")).ToList() ?? [];
        var mapped = Section(root, "packageSourceMapping")?.Elements("packageSource").ToList() ?? [];
        var credentials = Section(root, "packageSourceCredentials")?.Elements().ToList() ?? [];

        // What comes before a <clear /> is dropped by NuGet too; a repeated name keeps its last definition.
        var sources = new List<NuGetSource>();
        foreach (var add in declared.Skip(declared.FindLastIndex(e => e.Name.LocalName == "clear") + 1).Where(e => e.Name.LocalName == "add"))
        {
            var name = ((string?)add.Attribute("key"))?.Trim() ?? string.Empty;
            sources.RemoveAll(s => Same(s.Name, name));
            sources.Add(new NuGetSource(name, ((string?)add.Attribute("value"))?.Trim() ?? string.Empty)
            {
                OriginalName = name,
                IsDisabled = disabled.Any(d => Same(d, name)),
                AllowInsecure = Same((string?)add.Attribute("allowInsecureConnections"), "true"),
                IgnoresCertificateErrors = Same((string?)add.Attribute("disableTLSCertificateValidation"), "true"),
                MinPublishAgeHours = int.TryParse((string?)add.Attribute("minPublishAgeHours"), NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ? hours : 0,
                Patterns = [.. mapped.Where(m => Same((string?)m.Attribute("key"), name)).Elements("package").Select(p => ((string?)p.Attribute("pattern"))?.Trim()).OfType<string>().Where(p => p.Length > 0)],
                Credentials = CredentialsOf(credentials.LastOrDefault(c => Same(XmlConvert.DecodeName(c.Name.LocalName), name))),
            });
        }

        return new NuGetConfigFile(text)
        {
            Sources = sources,
            ClearsSources = declared.Any(e => e.Name.LocalName == "clear"),
            UnknownMappings = [.. mapped.Select(m => (string?)m.Attribute("key")).OfType<string>().Where(k => !sources.Any(s => Same(s.Name, k)))],
        };
    }

    private static SourceCredentials CredentialsOf(XElement? element)
    {
        string? Value(string key) => (string?)element?.Elements("add").LastOrDefault(a => Same((string?)a.Attribute("key"), key))?.Attribute("value");
        if (Value("ClearTextPassword") is { Length: > 0 } clear)
        {
            return clear.StartsWith('%') && clear.EndsWith('%') ? SourceCredentials.FromEnvironment : SourceCredentials.ClearText;
        }

        return Value("Password") is { Length: > 0 } ? SourceCredentials.Encrypted : SourceCredentials.None;
    }

    /// <summary>The file with these sources: what isn't in the list goes (with its login and mapping), the rest of the file stays.</summary>
    public string With(IReadOnlyList<NuGetSource> sources, bool clear)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var doc = Load(_text);
        var root = doc.Root!;
        // Unchanged parts aren't touched, so the diff only shows what the user did.
        var kept = sources.Select(s => s.OriginalName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var gone = Sources.Select(s => s.Name).Where(n => !kept.Contains(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var section = Section(root, "packageSources") ?? CentralPackages.AddChild(root, new XElement("packageSources"));
        if (clear != ClearsSources)
        {
            if (clear)
            {
                var first = section.Elements().FirstOrDefault();
                if (first is null)
                {
                    CentralPackages.AddChild(section, new XElement("clear"));
                }
                else
                {
                    first.AddBeforeSelf(new XElement("clear"), new XText("\n" + CentralPackages.IndentOf(first)));
                }
            }
            else
            {
                section.Elements("clear").ToList().ForEach(CentralPackages.RemoveWithIndent);
            }
        }

        foreach (var add in section.Elements("add").Where(e => gone.Contains(KeyOf(e))).ToList())
        {
            CentralPackages.RemoveWithIndent(add);
        }

        foreach (var source in sources)
        {
            var add = source.OriginalName is null ? null : section.Elements("add").LastOrDefault(e => Same(KeyOf(e), source.OriginalName));
            add ??= CentralPackages.AddChild(section, new XElement("add"));
            Set(add, "key", source.Name.Trim());
            Set(add, "value", source.Url.Trim());
            if (source.OriginalName is null && source.Url.TrimEnd().EndsWith("index.json", StringComparison.OrdinalIgnoreCase))
            {
                Set(add, "protocolVersion", "3");
            }

            SetFlag(add, "allowInsecureConnections", source.AllowInsecure);
            if (source.MinPublishAgeHours > 0)
            {
                Set(add, "minPublishAgeHours", source.MinPublishAgeHours.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                add.Attribute("minPublishAgeHours")?.Remove();
            }
        }

        Logins(root, sources, gone);
        Disabled(root, sources, gone);
        Mapping(root, sources, gone);
        return CentralPackages.Write(doc, _text);
    }

    private static void Logins(XElement root, IReadOnlyList<NuGetSource> sources, HashSet<string> gone)
    {
        if (Section(root, "packageSourceCredentials") is not { } section)
        {
            return;
        }

        foreach (var login in section.Elements().ToList())
        {
            var name = XmlConvert.DecodeName(login.Name.LocalName);
            if (gone.Contains(name))
            {
                CentralPackages.RemoveWithIndent(login);
            }
            else if (sources.FirstOrDefault(s => Same(s.OriginalName, name)) is { } source && source.Name.Trim() != name)
            {
                login.Name = XmlConvert.EncodeLocalName(source.Name.Trim());
            }
        }

        RemoveIfEmpty(section);
    }

    private static void Disabled(XElement root, IReadOnlyList<NuGetSource> sources, HashSet<string> gone)
    {
        var section = Section(root, "disabledPackageSources");
        foreach (var add in section?.Elements("add").ToList() ?? [])
        {
            var source = sources.FirstOrDefault(s => Same(s.OriginalName, KeyOf(add)));
            if (gone.Contains(KeyOf(add)) || (source is { IsDisabled: false } && Same((string?)add.Attribute("value"), "true")))
            {
                CentralPackages.RemoveWithIndent(add);
            }
            else if (source is not null)
            {
                Set(add, "key", source.Name.Trim());
            }
        }

        foreach (var source in sources.Where(s => s.IsDisabled))
        {
            if (section?.Elements("add").FirstOrDefault(e => Same(KeyOf(e), source.Name.Trim())) is { } existing)
            {
                Set(existing, "value", "true");
                continue;
            }

            section ??= CentralPackages.AddChild(root, new XElement("disabledPackageSources"));
            CentralPackages.AddChild(section, new XElement("add", new XAttribute("key", source.Name.Trim()), new XAttribute("value", "true")));
        }

        if (section is not null)
        {
            RemoveIfEmpty(section);
        }
    }

    private static void Mapping(XElement root, IReadOnlyList<NuGetSource> sources, HashSet<string> gone)
    {
        var section = Section(root, "packageSourceMapping");
        foreach (var mapped in section?.Elements("packageSource").Where(e => gone.Contains(KeyOf(e))).ToList() ?? [])
        {
            CentralPackages.RemoveWithIndent(mapped);
        }

        foreach (var source in sources)
        {
            var element = source.OriginalName is null ? null : section?.Elements("packageSource").LastOrDefault(e => Same(KeyOf(e), source.OriginalName));
            var patterns = source.Patterns.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (patterns.Count == 0)
            {
                if (element is not null)
                {
                    CentralPackages.RemoveWithIndent(element);
                }

                continue;
            }

            if (element is null)
            {
                section ??= CentralPackages.AddChild(root, new XElement("packageSourceMapping"));
                element = CentralPackages.AddChild(section, new XElement("packageSource", new XAttribute("key", source.Name.Trim())));
            }

            Set(element, "key", source.Name.Trim());
            foreach (var package in element.Elements("package").Where(p => !patterns.Contains(((string?)p.Attribute("pattern"))?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                CentralPackages.RemoveWithIndent(package);
            }

            foreach (var pattern in patterns.Where(p => !element.Elements("package").Any(e => Same(((string?)e.Attribute("pattern"))?.Trim(), p))))
            {
                CentralPackages.AddChild(element, new XElement("package", new XAttribute("pattern", pattern)));
            }
        }

        if (section is not null && !section.Elements("packageSource").Any())
        {
            CentralPackages.RemoveWithIndent(section);
        }
    }

    /// <summary>What to look at with these sources, for the packages the repository uses.</summary>
    public static IReadOnlyList<NuGetFinding> Check(IReadOnlyList<NuGetSource> sources, bool clear, IReadOnlyList<string> packages, IReadOnlyList<string>? unknownMappings = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(packages);
        var findings = new List<NuGetFinding>();
        var active = sources.Where(s => !s.IsDisabled).ToList();
        var mapped = sources.Any(s => s.Patterns.Any(p => p.Trim().Length > 0));
        void Problem(string text) => findings.Add(new(true, text));
        void Advice(string text) => findings.Add(new(false, text));

        foreach (var source in sources)
        {
            var name = source.Name.Trim();
            if (name.Length == 0 || source.Url.Trim().Length == 0)
            {
                Problem(name.Length == 0 ? "A source has no name." : $"{name} has no address.");
                continue;
            }

            if (source.Credentials == SourceCredentials.ClearText)
            {
                Problem($"{name} has its password readable in the file. If git keeps this file, change the password, and use an environment variable (%NAME%) here instead.");
            }

            if (source.IgnoresCertificateErrors)
            {
                Problem($"{name} ignores certificate errors: someone on the network could answer in its place.");
            }

            if (source.IsHttp)
            {
                Problem($"{name} uses http, so packages can be changed on the way." + (source.AllowInsecure ? string.Empty : " Newer SDKs refuse it."));
            }

            foreach (var pattern in source.Patterns.Select(p => p.Trim()).Where(p => p.TrimEnd('*').Contains('*', StringComparison.Ordinal) || p.EndsWith("**", StringComparison.Ordinal)))
            {
                Problem($"{pattern} ({name}) isn't a valid pattern: * can only be the last character.");
            }

            if (mapped && !source.IsDisabled && source.Patterns.Count == 0)
            {
                Advice($"{name} has no packages mapped to it, so nothing comes from it.");
            }
        }

        foreach (var twice in sources.Where(s => s.Name.Trim().Length > 0).GroupBy(s => s.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            Problem($"Two sources are called {twice.Key}: only the last one counts.");
        }

        foreach (var unknown in unknownMappings ?? [])
        {
            Advice($"The mapping has {unknown}, which isn't a source of this file.");
        }

        if (active.Count > 1 && !mapped)
        {
            Problem("Any package can come from any of the sources: someone can publish a package with the name of one of yours on nuget.org. Say which packages come from each one.");
        }

        if (mapped)
        {
            foreach (var pattern in active.SelectMany(s => s.Patterns.Select(p => (Pattern: p.Trim(), s.Name))).Where(p => p.Pattern.Length > 0)
                         .GroupBy(p => p.Pattern, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
            {
                Advice($"{pattern.Key} is mapped to {string.Join(" and ", pattern.Select(p => p.Name))}: NuGet takes it from whichever answers.");
            }

            var lost = packages.Where(id => OriginOf(id, sources).Sources.Count == 0).ToList();
            if (lost.Count > 0)
            {
                Problem($"No source brings {Some(lost)}: restore fails. Add a pattern, or * to nuget.org.");
            }
            else if (!active.Any(s => s.Patterns.Any(p => p.Trim() == "*")))
            {
                Advice("No source has *: a package brought by another package fails to restore when no pattern covers it.");
            }
        }

        if (!clear)
        {
            Advice("The sources of each computer (its user NuGet.Config) are added to these. Start from an empty list so everyone restores from the same places.");
        }

        if (active.Any(s => s.IsNuGetOrg && s.MinPublishAgeHours == 0))
        {
            Advice("New versions from nuget.org are picked the minute they are published. A minimum age of 72 hours leaves time for a bad one to be found and taken down (.NET SDK 11 and later).");
        }

        return [.. findings.OrderByDescending(f => f.IsProblem)];
    }

    /// <summary>The sources a package may come from: the longest pattern wins, as in NuGet.</summary>
    public static PackageOrigin OriginOf(string id, IReadOnlyList<NuGetSource> sources)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(sources);
        var active = sources.Where(s => !s.IsDisabled).ToList();
        if (!sources.Any(s => s.Patterns.Any(p => p.Trim().Length > 0)))
        {
            return new PackageOrigin(id, [.. active.Select(s => s.Name)], null);
        }

        // A disabled source still has its patterns: a package only it maps has nowhere to come from.
        var matches = sources.SelectMany(s => s.Patterns.Select(p => (Source: s, Pattern: p.Trim(), Score: Score(p.Trim(), id)))).Where(m => m.Score >= 0).ToList();
        if (matches.Count == 0)
        {
            return new PackageOrigin(id, [], null);
        }

        var best = matches.Max(m => m.Score);
        var winners = matches.Where(m => m.Score == best).ToList();
        return new PackageOrigin(id, [.. winners.Where(m => !m.Source.IsDisabled).Select(m => m.Source.Name).Distinct(StringComparer.OrdinalIgnoreCase)], winners[0].Pattern);
    }

    private static int Score(string pattern, string id)
    {
        if (pattern.EndsWith('*'))
        {
            return id.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase) ? pattern.Length - 1 : -1;
        }

        return Same(pattern, id) ? int.MaxValue : -1;
    }

    /// <summary>The packages of the repository's projects and props files, each once.</summary>
    public static IReadOnlyList<string> PackagesOf(string root, CancellationToken cancellationToken = default)
    {
        var ids = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in FolderWalker.Files(root, n => ProjectInventory.IsProjectFile(n) || n.EndsWith(".props", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".targets", StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken))
        {
            try
            {
                foreach (var item in XDocument.Load(path).Descendants().Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion" or "GlobalPackageReference"))
                {
                    if ((string?)item.Attribute("Include") is { Length: > 0 } id && !id.Contains("$(", StringComparison.Ordinal))
                    {
                        ids.UnionWith(id.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
            {
                // One broken project doesn't hide the packages of the others.
            }
        }

        return [.. ids];
    }

    private static string Some(List<string> names) => names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more";

    private static XDocument Load(string text)
    {
        var doc = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
        return doc.Root?.Name.LocalName == "configuration" ? doc : throw new XmlException("a nuget.config starts with <configuration>.");
    }

    private static XElement? Section(XElement root, string name) => root.Elements().FirstOrDefault(e => Same(e.Name.LocalName, name));

    private static string KeyOf(XElement element) => ((string?)element.Attribute("key"))?.Trim() ?? string.Empty;

    private static void Set(XElement element, string attribute, string value)
    {
        if (((string?)element.Attribute(attribute))?.Trim() != value)
        {
            element.SetAttributeValue(attribute, value);
        }
    }

    private static void SetFlag(XElement element, string attribute, bool on)
    {
        if (on != Same((string?)element.Attribute(attribute), "true"))
        {
            element.SetAttributeValue(attribute, on ? "true" : null);
        }
    }

    private static void RemoveIfEmpty(XElement section)
    {
        if (!section.Elements().Any() && !section.Nodes().OfType<XComment>().Any())
        {
            CentralPackages.RemoveWithIndent(section);
        }
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
