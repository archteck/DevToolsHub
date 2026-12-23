using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>
/// Finds projects that use EF Core under a folder, and reads their DbContexts and migrations from the source
/// files. Nothing is built or run: what the database has applied comes later, from <c>dotnet ef</c>.
/// </summary>
public static partial class ProjectScanner
{
    private const long MaxSourceFileBytes = 2 * 1024 * 1024;

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", "packages", "TestResults", "artifacts",
    };

    private static readonly string[] TestPackages =
    [
        "Microsoft.NET.Test.Sdk", "xunit", "xunit.v3", "NUnit", "MSTest.TestFramework", "MSTest", "TUnit",
    ];

    /// <summary>Scans <paramref name="root"/> and returns the projects that use EF Core, by path.</summary>
    public static IReadOnlyList<EfProject> Scan(string root, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        root = Path.GetFullPath(root);
        var projectFiles = FindProjectFiles(root, ct);
        var projectDirs = projectFiles.Select(Path.GetDirectoryName).ToHashSet(PathComparer)!;

        var raw = new List<RawProject>();
        foreach (var file in projectFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadProject(file, root) is { } project)
            {
                project.Sources = ReadSources(project.Directory, projectDirs!, ct);
                raw.Add(project);
            }
        }

        return Assemble(raw);
    }

    // ---------------------------------------------------------------- project files

    private static List<string> FindProjectFiles(string root, CancellationToken ct)
    {
        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                result.AddRange(Directory.EnumerateFiles(dir, "*.csproj"));
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (!name.StartsWith('.') && !SkippedFolders.Contains(name) && !IsLink(sub))
                    {
                        pending.Push(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable folder: skip it.
            }
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static bool IsLink(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).LinkTarget is not null;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static RawProject? ReadProject(string path, string scanRoot)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }

        var dir = Path.GetDirectoryName(path)!;
        var packages = PackageReferences(doc).ToList();
        if (FindUp(dir, "Directory.Build.props", scanRoot) is { } buildProps && TryLoad(buildProps) is { } props)
        {
            packages.AddRange(PackageReferences(props));
        }

        string? centralVersions = null;
        string? VersionOf(string id, string? version)
        {
            if (!string.IsNullOrWhiteSpace(version))
            {
                return version.Contains("$(", StringComparison.Ordinal) ? null : version.Trim();
            }

            centralVersions ??= FindUp(dir, "Directory.Packages.props", scanRoot) ?? string.Empty;
            if (centralVersions.Length == 0 || TryLoad(centralVersions) is not { } central)
            {
                return null;
            }

            var match = Elements(central, "PackageVersion")
                .FirstOrDefault(e => string.Equals(Attr(e, "Include"), id, StringComparison.OrdinalIgnoreCase));
            var value = match is null ? null : Attr(match, "Version") ?? Child(match, "Version");
            return value is null || value.Contains("$(", StringComparison.Ordinal) ? null : value.Trim();
        }

        var efPackages = packages.Where(p => p.Id.Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)).ToList();
        var msEf = efPackages.FirstOrDefault(p => p.Id.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));
        var sdk = Attr(doc.Root!, "Sdk") ?? Elements(doc, "Sdk").Select(e => Attr(e, "Name")).FirstOrDefault() ?? string.Empty;
        var outputType = Elements(doc, "OutputType").Select(e => e.Value.Trim()).LastOrDefault();
        var isTest = packages.Any(p => TestPackages.Contains(p.Id, StringComparer.OrdinalIgnoreCase))
                     || Elements(doc, "IsTestProject").Any(e => e.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
                     || sdk.StartsWith("MSTest.Sdk", StringComparison.OrdinalIgnoreCase);
        var isExe = !isTest && (
            outputType is not null
                ? outputType.Equals("Exe", StringComparison.OrdinalIgnoreCase) || outputType.Equals("WinExe", StringComparison.OrdinalIgnoreCase)
                : sdk.StartsWith("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)
                  || sdk.StartsWith("Microsoft.NET.Sdk.Worker", StringComparison.OrdinalIgnoreCase));

        var frameworks = Elements(doc, "TargetFrameworks").Select(e => e.Value).LastOrDefault()
                         ?? Elements(doc, "TargetFramework").Select(e => e.Value).LastOrDefault()
                         ?? string.Empty;

        return new RawProject
        {
            ProjectPath = Path.GetFullPath(path),
            RepoRoot = RepoRootOf(dir, scanRoot),
            IsExecutable = isExe,
            ReferencesEf = efPackages.Count > 0,
            ReferencesEfDesign = packages.Any(p =>
                p.Id.Equals("Microsoft.EntityFrameworkCore.Design", StringComparison.OrdinalIgnoreCase)
                || p.Id.Equals("Microsoft.EntityFrameworkCore.Tools", StringComparison.OrdinalIgnoreCase)),
            EfVersion = msEf.Id is null ? null : VersionOf(msEf.Id, msEf.Version),
            TargetFrameworks = frameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(f => !f.Contains("$(", StringComparison.Ordinal)).ToList(),
            ProjectReferences = Elements(doc, "ProjectReference")
                .Select(e => Attr(e, "Include"))
                .Where(i => !string.IsNullOrWhiteSpace(i))
                .Select(i => Path.GetFullPath(Path.Combine(dir, i!.Replace('\\', Path.DirectorySeparatorChar))))
                .ToList(),
        };
    }

    private static IEnumerable<(string Id, string? Version)> PackageReferences(XDocument doc) =>
        Elements(doc, "PackageReference")
            .Select(e => (Id: Attr(e, "Include") ?? Attr(e, "Update") ?? string.Empty, Version: Attr(e, "Version") ?? Child(e, "Version")))
            .Where(p => p.Id.Length > 0);

    private static IEnumerable<XElement> Elements(XDocument doc, string localName) =>
        doc.Descendants().Where(e => e.Name.LocalName == localName);

    private static string? Attr(XElement e, string name) => e.Attribute(name)?.Value;

    private static string? Child(XElement e, string localName) =>
        e.Elements().FirstOrDefault(c => c.Name.LocalName == localName)?.Value;

    private static XDocument? TryLoad(string path)
    {
        try
        {
            return XDocument.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    /// <summary>The nearest <paramref name="fileName"/> from <paramref name="dir"/> up, staying inside the scan.</summary>
    private static string? FindUp(string dir, string fileName, string scanRoot)
    {
        for (var current = dir; current is not null; current = Path.GetDirectoryName(current))
        {
            var candidate = Path.Combine(current, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (PathComparer.Equals(current, scanRoot) || Directory.Exists(Path.Combine(current, ".git")))
            {
                break;
            }
        }

        return null;
    }

    private static string RepoRootOf(string dir, string scanRoot)
    {
        for (var current = dir; current is not null; current = Path.GetDirectoryName(current))
        {
            var git = Path.Combine(current, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return current;
            }

            if (PathComparer.Equals(current, scanRoot))
            {
                break;
            }
        }

        return scanRoot;
    }

    // ---------------------------------------------------------------- source files

    private static SourceFacts ReadSources(string projectDir, HashSet<string> projectDirs, CancellationToken ct)
    {
        var facts = new SourceFacts();
        var pending = new Stack<string>();
        pending.Push(projectDir);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.cs"))
                {
                    ReadSource(file, facts);
                }

                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    // A folder with its own project file belongs to that project.
                    if (!name.StartsWith('.') && !SkippedFolders.Contains(name) && !projectDirs.Contains(sub) && !IsLink(sub))
                    {
                        pending.Push(sub);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip what can't be read.
            }
        }

        return facts;
    }

    private static void ReadSource(string file, SourceFacts facts)
    {
        string text;
        try
        {
            if (new FileInfo(file).Length > MaxSourceFileBytes)
            {
                return;
            }

            text = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (!text.Contains("Context", StringComparison.Ordinal))
        {
            return;
        }

        var contextAttribute = DbContextAttributeRegex().Match(text);
        if (contextAttribute.Success)
        {
            var contextName = contextAttribute.Groups[1].Value.Replace("global::", string.Empty, StringComparison.Ordinal);
            var migration = MigrationAttributeRegex().Match(text);
            if (migration.Success)
            {
                facts.Migrations.Add(new MigrationFile(migration.Groups[1].Value, contextName, file, CodeFileFor(file)));
                return;
            }

            if (SnapshotRegex().IsMatch(text))
            {
                facts.Snapshots[ShortName(contextName)] = file;
                return;
            }
        }

        var ns = NamespaceRegex().Match(text) is { Success: true } n ? n.Groups[1].Value : null;
        foreach (Match m in ClassRegex().Matches(text))
        {
            var isAbstract = m.Groups["mods"].Value.Contains("abstract", StringComparison.Ordinal);
            var name = m.Groups["name"].Value;
            facts.Classes.Add(new ClassFact(name, ns is null ? name : $"{ns}.{name}", ShortName(m.Groups["base"].Value), isAbstract, file));
        }
    }

    /// <summary>The migration's code file next to its .Designer.cs (or the same file when there is no designer split).</summary>
    private static string? CodeFileFor(string designerPath)
    {
        const string suffix = ".Designer.cs";
        if (!designerPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return designerPath;
        }

        var code = designerPath[..^suffix.Length] + ".cs";
        return File.Exists(code) ? code : null;
    }

    private static string ShortName(string typeName)
    {
        var withoutGenerics = typeName.Split('<')[0];
        var dot = withoutGenerics.LastIndexOf('.');
        return dot < 0 ? withoutGenerics : withoutGenerics[(dot + 1)..];
    }

    // ---------------------------------------------------------------- putting it together

    /// <summary>A project it references, directly or not, references EF Core.</summary>
    private static bool UsesEf(RawProject project, Dictionary<string, RawProject> byPath)
    {
        var seen = new HashSet<string>(PathComparer);
        var pending = new Stack<string>(project.ProjectReferences);
        while (pending.TryPop(out var path))
        {
            if (!seen.Add(path) || !byPath.TryGetValue(path, out var next))
            {
                continue;
            }

            if (next.ReferencesEf)
            {
                return true;
            }

            foreach (var reference in next.ProjectReferences)
            {
                pending.Push(reference);
            }
        }

        return false;
    }

    private static List<EfProject> Assemble(List<RawProject> raw)
    {
        // Which classes are DbContexts: the base is a known EF context type, or another context class.
        var allClasses = raw.SelectMany(p => p.Sources!.Classes).ToList();
        var contextNames = new HashSet<string>(StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var c in allClasses)
            {
                if (!contextNames.Contains(c.Name) && (IsEfContextBase(c.BaseName) || contextNames.Contains(c.BaseName)))
                {
                    contextNames.Add(c.Name);
                    changed = true;
                }
            }
        }
        while (changed);

        // Contexts whose migrations live in another project are shown under that project only.
        var migratedElsewhere = raw
            .SelectMany(p => p.Sources!.Migrations.Select(m => (Context: ShortName(m.ContextName), p.ProjectPath)))
            .ToLookup(x => x.Context, x => x.ProjectPath, StringComparer.Ordinal);

        var byPath = raw.GroupBy(p => p.ProjectPath, PathComparer).ToDictionary(g => g.Key, g => g.First(), PathComparer);
        var result = new List<EfProject>();
        foreach (var p in raw)
        {
            var contexts = new Dictionary<string, DbContextInfo>(StringComparer.Ordinal);
            foreach (var c in p.Sources!.Classes.Where(c => !c.IsAbstract && contextNames.Contains(c.Name)))
            {
                var elsewhere = migratedElsewhere[c.Name].ToList();
                if (elsewhere.Count > 0 && !elsewhere.Contains(p.ProjectPath, PathComparer))
                {
                    continue;
                }

                contexts.TryAdd(c.Name, new DbContextInfo { Name = c.Name, FullName = c.FullName, SourcePath = c.File });
            }

            foreach (var group in p.Sources.Migrations.GroupBy(m => ShortName(m.ContextName), StringComparer.Ordinal))
            {
                var declared = contexts.TryGetValue(group.Key, out var existing) ? existing : null;
                var qualified = group.Select(m => m.ContextName).FirstOrDefault(n => n.Contains('.', StringComparison.Ordinal));
                var known = allClasses.FirstOrDefault(c => c.Name == group.Key && !c.IsAbstract);
                contexts[group.Key] = new DbContextInfo
                {
                    Name = group.Key,
                    FullName = declared?.FullName ?? qualified ?? known?.FullName ?? group.Key,
                    SourcePath = declared?.SourcePath ?? known?.File,
                    Migrations = group.OrderBy(m => m.Id, StringComparer.Ordinal).ToList(),
                    SnapshotPath = p.Sources.Snapshots.GetValueOrDefault(group.Key),
                };
            }

            foreach (var (name, snapshot) in p.Sources.Snapshots)
            {
                if (contexts.TryGetValue(name, out var info) && info.SnapshotPath is null)
                {
                    contexts[name] = new DbContextInfo
                    {
                        Name = info.Name, FullName = info.FullName, SourcePath = info.SourcePath,
                        Migrations = info.Migrations, SnapshotPath = snapshot,
                    };
                }
            }

            // An app that only has EF Core through its data project is still the one to start with.
            if (!p.ReferencesEf && contexts.Count == 0 && !(p.IsExecutable && UsesEf(p, byPath)))
            {
                continue;
            }

            result.Add(new EfProject
            {
                ProjectPath = p.ProjectPath,
                RepoRoot = p.RepoRoot,
                IsExecutable = p.IsExecutable,
                EfVersion = p.EfVersion,
                ReferencesEf = p.ReferencesEf,
                ReferencesEfDesign = p.ReferencesEfDesign,
                TargetFrameworks = p.TargetFrameworks,
                ProjectReferences = p.ProjectReferences,
                Contexts = contexts.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            });
        }

        return result;
    }

    private static bool IsEfContextBase(string baseName) =>
        baseName.EndsWith("DbContext", StringComparison.Ordinal) || baseName == "IdentityUserContext";

    internal static StringComparer PathComparer =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    [GeneratedRegex("""\[\s*(?:[\w.]+\.)?Migration(?:Attribute)?\s*\(\s*"([^"]+)"\s*\)\s*\]""")]
    private static partial Regex MigrationAttributeRegex();

    [GeneratedRegex("""\[\s*(?:[\w.]+\.)?DbContext(?:Attribute)?\s*\(\s*typeof\s*\(\s*([\w.:]+)\s*\)\s*\)\s*\]""")]
    private static partial Regex DbContextAttributeRegex();

    [GeneratedRegex(@":\s*(?:global::)?(?:[\w.]+\.)?ModelSnapshot\b")]
    private static partial Regex SnapshotRegex();

    [GeneratedRegex(@"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline)]
    private static partial Regex NamespaceRegex();

    [GeneratedRegex(@"(?<mods>(?:\b(?:public|internal|private|protected|sealed|abstract|partial|file)\s+)*)\bclass\s+(?<name>\w+)\s*(?:<[^>{]*>)?\s*(?:\((?:[^()]|\([^()]*\))*\))?\s*:\s*(?:global::)?(?<base>[\w.]+)")]
    private static partial Regex ClassRegex();

    private sealed record ClassFact(string Name, string FullName, string BaseName, bool IsAbstract, string File);

    private sealed class SourceFacts
    {
        public List<MigrationFile> Migrations { get; } = [];

        public Dictionary<string, string> Snapshots { get; } = new(StringComparer.Ordinal);

        public List<ClassFact> Classes { get; } = [];
    }

    private sealed class RawProject
    {
        public required string ProjectPath { get; init; }

        public string Directory => Path.GetDirectoryName(ProjectPath)!;

        public required string RepoRoot { get; init; }

        public bool IsExecutable { get; init; }

        public bool ReferencesEf { get; init; }

        public bool ReferencesEfDesign { get; init; }

        public string? EfVersion { get; init; }

        public IReadOnlyList<string> TargetFrameworks { get; init; } = [];

        public IReadOnlyList<string> ProjectReferences { get; init; } = [];

        public SourceFacts? Sources { get; set; }
    }
}
