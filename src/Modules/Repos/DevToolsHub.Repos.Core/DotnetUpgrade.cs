using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Repos.Core;

/// <summary>The kinds of change an upgrade makes, each one to take or leave.</summary>
public enum UpgradeArea
{
    Frameworks,
    Sdk,
    Packages,
    Tools,
    Pipelines,
    Containers,
}

/// <summary>A line of a file that matters: shown as "Program.cs:12".</summary>
public sealed record FileSpot(string Path, int Line);

/// <summary>One value the upgrade changes: net8.0 to net11.0 in Api.csproj.</summary>
public sealed record UpgradeEdit(UpgradeArea Area, string Path, string What, string From, string To);

/// <summary>Something to do by hand, with the places that made it show up.</summary>
public sealed record UpgradeTask(string Title, string Advice, string? Url, IReadOnlyList<string> Because, IReadOnlyList<FileSpot> Spots)
{
    /// <summary>The version that brought it, or 0 for something in the repository itself.</summary>
    public int Major { get; init; }
}

/// <summary>A package that follows the version of .NET, with the version the upgrade gives it.</summary>
public sealed record UpgradePackage(string Id, string Version);

public sealed record UpgradeOptions(int Target)
{
    public IReadOnlySet<UpgradeArea> Areas { get; init; } = Enum.GetValues<UpgradeArea>().ToHashSet();

    /// <summary>Projects with several frameworks get the new one next to the ones they have.</summary>
    public bool KeepOlderFrameworks { get; init; } = true;

    /// <summary>The SDK for global.json; null for the first one of the version.</summary>
    public string? SdkVersion { get; init; }

    /// <summary>The newest version of each package, when the feeds were asked; 11.0.0 for the others.</summary>
    public IReadOnlyDictionary<string, string> PackageVersions { get; init; } = new Dictionary<string, string>();

    /// <summary>Packages that stay as they are: no feed has a version of them for the target.</summary>
    public IReadOnlySet<string> LeftAlone { get; init; } = new HashSet<string>();
}

public sealed record UpgradePlan(IReadOnlyList<UpgradeEdit> Edits, IReadOnlyList<FileChange> Changes, IReadOnlyList<UpgradeTask> Tasks);

/// <summary>What a repository has that an upgrade cares about, read once.</summary>
public sealed class UpgradeRepository
{
    internal UpgradeRepository(string root, IReadOnlyList<ProjectInfo> projects)
    {
        Root = root;
        Projects = projects;
    }

    public string Root { get; }

    public IReadOnlyList<ProjectInfo> Projects { get; }

    internal List<(UpgradeFileKind Kind, string Path, string Text)> Files { get; } = [];

    /// <summary>Where the code of each note was found.</summary>
    internal Dictionary<UpgradeNote, List<FileSpot>> CodeSpots { get; } = [];

    /// <summary>The frameworks in use, oldest first: net8.0, net8.0-windows, net48...</summary>
    public IReadOnlyList<string> Frameworks => [.. Projects.SelectMany(p => p.TargetFrameworks).Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(f => CentralPackages.FrameworkVersion(f) ?? new Version(0, 0)).ThenBy(f => f, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The oldest .NET (Core) version a project is on, or null when none is.</summary>
    public int? Oldest => Frameworks.Select(CentralPackages.FrameworkVersion).OfType<Version>().Select(v => (int?)v.Major).Min();

    /// <summary>The oldest among the newest framework of each project: what decides whether there is something to upgrade.</summary>
    public int? Current => Projects.Select(p => p.TargetFrameworks.Select(CentralPackages.FrameworkVersion).OfType<Version>().Select(v => (int?)v.Major).Max()).Where(m => m is not null).Min();
}

internal enum UpgradeFileKind
{
    MsBuild,
    GlobalJson,
    ToolManifest,
    Pipeline,
    Workflow,
    Dockerfile,
    Script,
}

/// <summary>
/// Plans moving a repository to a newer .NET: the framework of every project, global.json, the Microsoft packages that
/// follow the version, local tools, pipelines and Dockerfiles, and the breaking changes that touch what the code uses.
/// </summary>
public static partial class DotnetUpgrade
{
    private const int LargestFile = 2_000_000;

    /// <summary>The packages of .NET itself, versioned with it. Names that only look alike (System.IdentityModel...) aren't here.</summary>
    private static readonly string[] s_alignedPrefixes = ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore.", "Microsoft.Extensions.", "Microsoft.Bcl.", "System.DirectoryServices", "System.Composition"];

    private static readonly HashSet<string> s_aligned = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Data.Sqlite", "Microsoft.Data.Sqlite.Core", "Microsoft.Win32.SystemEvents",
        "System.CodeDom", "System.Collections.Immutable", "System.ComponentModel.Composition", "System.Configuration.ConfigurationManager",
        "System.Data.Odbc", "System.Data.OleDb", "System.Diagnostics.DiagnosticSource", "System.Diagnostics.EventLog", "System.Diagnostics.PerformanceCounter",
        "System.Drawing.Common", "System.Formats.Asn1", "System.Formats.Cbor", "System.IO.Packaging", "System.IO.Pipelines", "System.IO.Ports",
        "System.Linq.AsyncEnumerable", "System.Management", "System.Net.Http.Json", "System.Net.Http.WinHttpHandler", "System.Net.ServerSentEvents",
        "System.Reflection.Metadata", "System.Reflection.MetadataLoadContext", "System.Resources.Extensions", "System.Runtime.Caching",
        "System.Security.Cryptography.Pkcs", "System.Security.Cryptography.ProtectedData", "System.Security.Cryptography.Xml", "System.Security.Permissions",
        "System.ServiceProcess.ServiceController", "System.Speech", "System.Text.Encoding.CodePages", "System.Text.Encodings.Web", "System.Text.Json",
        "System.Threading.Channels", "System.Threading.RateLimiting", "System.Threading.Tasks.Dataflow", "System.Windows.Extensions",
    };

    /// <summary>Microsoft packages with a version of their own, under a prefix that follows .NET.</summary>
    private static readonly string[] s_ownVersion = ["Microsoft.AspNetCore.OData", "Microsoft.AspNetCore.Mvc.Versioning", "Microsoft.AspNetCore.SystemWebAdapters", "Microsoft.Extensions.AI", "Microsoft.Extensions.VectorData"];

    public static UpgradeRepository Scan(string root, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        var repository = new UpgradeRepository(root, ProjectInventory.Scan(root, cancellationToken));
        var pipelines = AzurePipelines.FindPipelines(root, cancellationToken).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in FolderWalker.Files(root, _ => true, cancellationToken: cancellationToken))
        {
            var name = Path.GetFileName(path);
            var code = name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
            var settings = name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            var kind = KindOf(name, FolderWalker.Relative(root, path), pipelines);
            if (!code && !settings && kind is null)
            {
                continue;
            }

            string text;
            try
            {
                if (new FileInfo(path).Length > LargestFile)
                {
                    continue;
                }

                text = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (kind is { } known)
            {
                repository.Files.Add((known, path, text));
            }
            else
            {
                FindCode(repository, path, text, settings);
            }
        }

        return repository;
    }

    private static UpgradeFileKind? KindOf(string name, string relative, HashSet<string> pipelines)
    {
        bool Ends(params ReadOnlySpan<string> endings)
        {
            foreach (var ending in endings)
            {
                if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        return Ends(".csproj", ".fsproj", ".vbproj", ".props", ".targets", ".pubxml") ? UpgradeFileKind.MsBuild
            : name.Equals("global.json", StringComparison.OrdinalIgnoreCase) ? UpgradeFileKind.GlobalJson
            : name.Equals("dotnet-tools.json", StringComparison.OrdinalIgnoreCase) ? UpgradeFileKind.ToolManifest
            : pipelines.Contains(relative) ? UpgradeFileKind.Pipeline
            : relative.StartsWith(".github/", StringComparison.OrdinalIgnoreCase) && Ends(".yml", ".yaml") ? UpgradeFileKind.Workflow
            : name.StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase) || Ends(".Dockerfile") ? UpgradeFileKind.Dockerfile
            : Ends(".ps1", ".sh", ".cmd", ".bat", ".yml", ".yaml") ? UpgradeFileKind.Script
            : null;
    }

    private static void FindCode(UpgradeRepository repository, string path, string text, bool settings)
    {
        foreach (var note in DotnetUpgradeNotes.All.Where(n => n.Code is not null && n.InSettings == settings))
        {
            foreach (var match in note.Code!.EnumerateMatches(text))
            {
                var line = 1 + text.AsSpan(0, match.Index).Count('\n');
                if (IsComment(text, match.Index))
                {
                    continue;
                }

                if (!repository.CodeSpots.TryGetValue(note, out var spots))
                {
                    repository.CodeSpots[note] = spots = [];
                }

                if (spots.Count == 0 || spots[^1] != new FileSpot(path, line))
                {
                    spots.Add(new FileSpot(path, line));
                }
            }
        }
    }

    internal static bool IsComment(string text, int index)
    {
        var start = index == 0 ? 0 : text.LastIndexOf('\n', index - 1) + 1;
        var line = text.AsSpan(start, index - start).TrimStart();
        return line.StartsWith("//") || line.StartsWith("*");
    }

    /// <summary>The packages of the repository that follow the version of .NET and are behind <paramref name="target"/>.</summary>
    public static IReadOnlyList<UpgradePackage> PackagesToUpgrade(UpgradeRepository repository, int target)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var packages = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in repository.Files.Where(f => f.Kind == UpgradeFileKind.MsBuild))
        {
            foreach (var (item, id, version) in TryLoad(file.Text) is { } doc ? VersionsIn(doc) : [])
            {
                if (IsAligned(id) && IsBehind(version.Value, target))
                {
                    packages[id] = packages.TryGetValue(id, out var other) ? CentralPackages.Highest([other, version.Value]) : version.Value.Trim();
                }
            }
        }

        return [.. packages.Select(p => new UpgradePackage(p.Key, p.Value))];
    }

    /// <summary>The repository has a dotnet-ef in its tools that is behind <paramref name="target"/>.</summary>
    public static bool HasOldEfTool(UpgradeRepository repository, int target)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return repository.Files.Any(f => f.Kind == UpgradeFileKind.ToolManifest && EfTool().Match(f.Text) is { Success: true } m && IsBehind(m.Groups[2].Value, target));
    }

    private static bool IsAligned(string id) =>
        s_aligned.Contains(id) || (s_alignedPrefixes.Any(p => id.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && !s_ownVersion.Any(p => id.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

    // From .NET Core 3.0 on the packages share the version of .NET; 1.x and 2.x ones are part of the framework, or gone.
    private static bool IsBehind(string version, int target) => MajorOf(version) is { } major && major >= 3 && major < target;

    private static int? MajorOf(string version) =>
        Leading().Match(version.Trim()) is { Success: true } m && int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;

    /// <summary>Every package version written as a number: attributes (Version, VersionOverride) and Version elements.</summary>
    private static IEnumerable<(XElement Item, string Id, XVersion Version)> VersionsIn(XDocument doc)
    {
        foreach (var item in doc.Descendants().Where(e => e.Name.LocalName is "PackageReference" or "PackageVersion" or "GlobalPackageReference"))
        {
            if (((string?)item.Attribute("Include") ?? (string?)item.Attribute("Update")) is not { Length: > 0 } id)
            {
                continue;
            }

            XObject? holder = item.Attribute("Version") ?? item.Attribute("VersionOverride") ?? (XObject?)item.Elements().FirstOrDefault(e => e.Name.LocalName is "Version" or "VersionOverride");
            if (holder is not null)
            {
                yield return (item, id, new XVersion(holder));
            }
        }
    }

    private sealed class XVersion(XObject holder)
    {
        public string Value
        {
            get => holder is XAttribute a ? a.Value : ((XElement)holder).Value;
            set
            {
                if (holder is XAttribute a)
                {
                    a.Value = value;
                }
                else
                {
                    ((XElement)holder).Value = value;
                }
            }
        }
    }

    public static UpgradePlan Plan(UpgradeRepository repository, UpgradeOptions options)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(options);
        var edits = new List<UpgradeEdit>();
        var changes = new List<FileChange>();
        var mentions = new List<FileSpot>();
        var images = new List<FileSpot>();
        var properties = new List<string>();
        foreach (var (kind, path, text) in repository.Files)
        {
            var before = edits.Count;
            var after = kind switch
            {
                UpgradeFileKind.MsBuild => MsBuild(path, text, options, edits, mentions, properties),
                UpgradeFileKind.GlobalJson => GlobalJson(path, text, options, edits),
                UpgradeFileKind.ToolManifest => Tools(path, text, options, edits),
                UpgradeFileKind.Pipeline => Pipeline(path, text, options, edits),
                UpgradeFileKind.Workflow => Workflow(path, text, options, edits),
                UpgradeFileKind.Dockerfile => Dockerfile(path, text, options, edits, images),
                _ => text,
            };
            if (after != text && edits.Count > before)
            {
                changes.Add(new FileChange(path, text, after));
            }

            if (kind is not (UpgradeFileKind.MsBuild or UpgradeFileKind.GlobalJson or UpgradeFileKind.ToolManifest))
            {
                mentions.AddRange(Moniker().Matches(after).Where(m => MajorOf(m.Groups[1].Value) < options.Target)
                    .Select(m => new FileSpot(path, 1 + after.AsSpan(0, m.Index).Count('\n'))).Distinct());
            }
        }

        return new UpgradePlan(edits, changes, Tasks(repository, options, mentions, images, properties));
    }

    // ------------------------------------------------------------------- files

    private static string MsBuild(string path, string text, UpgradeOptions options, List<UpgradeEdit> edits, List<FileSpot> mentions, List<string> properties)
    {
        if (TryLoad(text) is not { } doc)
        {
            return text;
        }

        var frameworks = options.Areas.Contains(UpgradeArea.Frameworks);
        foreach (var property in doc.Descendants().Where(e => !e.HasElements && CentralPackages.IsFrameworkProperty(e.Name.LocalName)))
        {
            var value = property.Value.Trim();
            var upgraded = Framework(value, options);
            if (frameworks && upgraded != value)
            {
                edits.Add(new(UpgradeArea.Frameworks, path, property.Name.LocalName, value, upgraded));
                property.Value = upgraded;
            }
        }

        foreach (var (_, id, version) in VersionsIn(doc).ToList())
        {
            if (!IsAligned(id))
            {
                continue;
            }

            if (version.Value.Contains("$(", StringComparison.Ordinal))
            {
                properties.Add($"{id} takes its version from {version.Value.Trim()}");
            }
            else if (options.Areas.Contains(UpgradeArea.Packages) && !options.LeftAlone.Contains(id) && IsBehind(version.Value, options.Target))
            {
                var to = options.PackageVersions.GetValueOrDefault(id) ?? $"{options.Target}.0.0";
                edits.Add(new(UpgradeArea.Packages, path, id, version.Value.Trim(), to));
                version.Value = to;
            }
        }

        // '$(TargetFramework)' == 'net8.0' stops being true: a person has to say what it should be.
        var after = CentralPackages.Write(doc, text);
        foreach (Match condition in FrameworkCondition().Matches(after))
        {
            if (MajorOf(condition.Groups[1].Value) < options.Target)
            {
                mentions.Add(new FileSpot(path, 1 + after.AsSpan(0, condition.Index).Count('\n')));
            }
        }

        return after;
    }

    /// <summary>net8.0-windows to net11.0-windows; in a list, the new one goes first or takes the place of the older ones.</summary>
    internal static string Framework(string value, UpgradeOptions options)
    {
        var parts = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<string>();
        foreach (var part in parts)
        {
            if (part.Contains("$(", StringComparison.Ordinal) || CentralPackages.FrameworkVersion(part) is not { } version || version.Major >= options.Target)
            {
                Add(part);
                continue;
            }

            var dash = part.IndexOf('-', StringComparison.Ordinal);
            Add($"net{options.Target}.0" + (dash < 0 ? string.Empty : part[dash..]));
            if (parts.Length > 1 && options.KeepOlderFrameworks)
            {
                Add(part);
            }
        }

        return string.Join(';', result) is var joined && joined == string.Join(';', parts) ? value : joined;

        void Add(string part)
        {
            if (!result.Contains(part, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(part);
            }
        }
    }

    private static string GlobalJson(string path, string text, UpgradeOptions options, List<UpgradeEdit> edits)
    {
        var current = CentralPackages.ReadGlobalJson(text);
        if (!options.Areas.Contains(UpgradeArea.Sdk) || MajorOf(current.SdkVersion) is not { } major || major >= options.Target)
        {
            return text;
        }

        var to = options.SdkVersion ?? $"{options.Target}.0.100";
        try
        {
            var after = CentralPackages.GlobalJson(text, current with { SdkVersion = to });
            edits.Add(new(UpgradeArea.Sdk, path, "SDK", current.SdkVersion, to));
            return after;
        }
        catch (JsonException)
        {
            return text;
        }
    }

    private static string Tools(string path, string text, UpgradeOptions options, List<UpgradeEdit> edits) =>
        !options.Areas.Contains(UpgradeArea.Tools) ? text : EfTool().Replace(text, m =>
        {
            if (options.LeftAlone.Contains("dotnet-ef") || !IsBehind(m.Groups[2].Value, options.Target))
            {
                return m.Value;
            }

            var to = options.PackageVersions.GetValueOrDefault("dotnet-ef") ?? $"{options.Target}.0.0";
            edits.Add(new(UpgradeArea.Tools, path, "dotnet-ef", m.Groups[2].Value, to));
            return m.Groups[1].Value + to;
        });

    private static string Pipeline(string path, string text, UpgradeOptions options, List<UpgradeEdit> edits)
    {
        if (!options.Areas.Contains(UpgradeArea.Pipelines))
        {
            return text;
        }

        // Only the version input of a UseDotNet (or its older DotNetCoreInstaller) step: "version" means other things elsewhere.
        var lines = text.Split('\n');
        var inStep = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("- ", StringComparison.Ordinal))
            {
                inStep = false;
            }

            inStep |= SdkTask().IsMatch(lines[i]);
            if (inStep)
            {
                lines[i] = PipelineVersion().Replace(lines[i], m => Version(path, m, $"{options.Target}.x", options, edits));
            }
        }

        return string.Join('\n', lines);
    }

    private static string Workflow(string path, string text, UpgradeOptions options, List<UpgradeEdit> edits) =>
        !options.Areas.Contains(UpgradeArea.Pipelines) ? text
            : WorkflowVersion().Replace(text, m => Version(path, m, $"{options.Target}.0.x", options, edits));

    private static string Version(string path, Match m, string to, UpgradeOptions options, List<UpgradeEdit> edits)
    {
        if (!IsBehind(m.Groups[2].Value, options.Target))
        {
            return m.Value;
        }

        edits.Add(new(UpgradeArea.Pipelines, path, ".NET SDK", m.Groups[2].Value, to));
        return m.Groups[1].Value + to;
    }

    private static string Dockerfile(string path, string text, UpgradeOptions options, List<UpgradeEdit> edits, List<FileSpot> images) =>
        !options.Areas.Contains(UpgradeArea.Containers) ? text : Image().Replace(text, m =>
        {
            var tag = m.Groups[2].Value;
            if (!IsBehind(tag, options.Target))
            {
                return m.Value;
            }

            // Tags with the name of a distribution (bookworm-slim, jammy) don't exist for every version.
            var suffix = m.Groups[3].Value;
            if (suffix is not ("" or "-alpine"))
            {
                images.Add(new FileSpot(path, 1 + text.AsSpan(0, m.Index).Count('\n')));
                return m.Value;
            }

            var to = $"{options.Target}.0{suffix}";
            edits.Add(new(UpgradeArea.Containers, path, m.Groups[1].Value[(m.Groups[1].Value.LastIndexOf('/') + 1)..].TrimEnd(':'), tag + suffix, to));
            return m.Groups[1].Value + to;
        });

    // ------------------------------------------------------------------- by hand

    private static List<UpgradeTask> Tasks(UpgradeRepository repository, UpgradeOptions options, List<FileSpot> mentions, List<FileSpot> images, List<string> properties)
    {
        var tasks = new List<UpgradeTask>();
        var old = repository.Projects.Where(p => p.Error is null && p.TargetFrameworks.Count > 0
            && p.TargetFrameworks.All(f => CentralPackages.FrameworkVersion(f) is null && !f.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase))).ToList();
        if (old.Count > 0)
        {
            tasks.Add(new(".NET Framework projects stay as they are", "Moving to modern .NET is a migration, not a new version number: the .NET Framework migration tool shows what is in the way, and which project to start with.",
                "https://learn.microsoft.com/dotnet/core/porting/", [.. old.Select(p => $"{p.Name} ({string.Join(", ", p.TargetFrameworks)})")], []));
        }

        var all = repository.Projects.SelectMany(p => p.Packages.Select(x => (Project: p.Name, x.Id))).ToList();
        var providers = all.Where(p => (p.Id.Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) || p.Id.StartsWith("EFCore.", StringComparison.OrdinalIgnoreCase))
            && !p.Id.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)).ToList();
        if (providers.Count > 0 && options.Areas.Contains(UpgradeArea.Packages))
        {
            tasks.Add(new($"These packages need a version made for EF Core {options.Target}", "They aren't Microsoft's, so they come out later. Check that there is one before you upgrade.", null, Used(providers), []));
        }

        if (properties.Count > 0)
        {
            tasks.Add(new("Package versions kept in a property", $"Change the property by hand to {options.Target}.0.x.", null, [.. properties.Distinct()], []));
        }

        if (options.KeepOlderFrameworks && options.Areas.Contains(UpgradeArea.Packages))
        {
            var multi = repository.Projects.Where(p => p.TargetFrameworks.Count > 1 && p.TargetFrameworks.Select(CentralPackages.FrameworkVersion).Any(v => v?.Major < options.Target)
                && p.Packages.Any(x => x.Id.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) || x.Id.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase))).ToList();
            if (multi.Count > 0)
            {
                tasks.Add(new("EF Core and ASP.NET Core packages don't install on older frameworks", $"Version {options.Target} of them only runs on net{options.Target}.0. Give the older frameworks their own version with a condition, or drop those frameworks.",
                    null, [.. multi.Select(p => $"{p.Name} ({string.Join(", ", p.TargetFrameworks)})")], []));
            }
        }

        if (mentions.Count > 0)
        {
            tasks.Add(new("Older frameworks named in conditions, scripts and paths", "Things like bin/Release/net8.0 or '$(TargetFramework)' == 'net8.0' stop matching: change them by hand.", null, [], mentions));
        }

        if (images.Count > 0)
        {
            tasks.Add(new("Docker images of a named distribution", "Not every distribution has an image for every .NET version: pick the new tag by hand.", "https://learn.microsoft.com/dotnet/architecture/microservices/net-core-net-framework-containers/official-net-docker-images", [], images));
        }

        var web = repository.Projects.Where(p => p.Sdk.EndsWith(".Web", StringComparison.OrdinalIgnoreCase)).ToList();
        if (web.Count > 0)
        {
            tasks.Add(new($"Servers with IIS need the .NET {options.Target} Hosting Bundle", "Install it before the first deployment, unless the app is published self-contained. Several versions can live side by side.",
                "https://learn.microsoft.com/aspnet/core/host-and-deploy/iis/hosting-bundle", [.. web.Select(p => p.Name)], []));
        }

        var from = repository.Oldest ?? options.Target;
        var containers = repository.Files.Any(f => f.Kind == UpgradeFileKind.Dockerfile);
        foreach (var note in DotnetUpgradeNotes.All.Where(n => n.Major > from && n.Major <= options.Target))
        {
            var packages = all.Where(p => note.Packages.Any(x => x.EndsWith('*') ? p.Id.StartsWith(x[..^1], StringComparison.OrdinalIgnoreCase) : p.Id.Equals(x, StringComparison.OrdinalIgnoreCase))).ToList();
            var spots = repository.CodeSpots.GetValueOrDefault(note) ?? [];
            if ((note.Packages.Count > 0 && packages.Count == 0) || (note.Code is not null && spots.Count == 0)
                || (note.WebOnly && web.Count == 0) || (note.ContainersOnly && !containers)
                || (note.UnlessPackage is { } solved && all.Any(p => p.Id.Equals(solved, StringComparison.OrdinalIgnoreCase))))
            {
                continue;
            }

            tasks.Add(new(note.Title, note.Advice, note.Url, note.Code is null ? Used(packages) : [], spots) { Major = note.Major });
        }

        return tasks;

        static List<string> Used(List<(string Project, string Id)> packages) =>
            [.. packages.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.Count() > 3 ? $"{g.Key} in {g.Count()} projects" : $"{g.Key} in {string.Join(", ", g.Select(p => p.Project))}")];
    }

    /// <summary>The plan as a checklist in Markdown, for a work item or a pull request.</summary>
    public static string ToMarkdown(UpgradeRepository repository, UpgradeOptions options, UpgradePlan plan)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(plan);
        var lines = new List<string> { $"# {Path.GetFileName(repository.Root)}: upgrade to .NET {options.Target}", string.Empty, "## Files", string.Empty };
        lines.AddRange(plan.Edits.Select(e => $"- [ ] `{FolderWalker.Relative(repository.Root, e.Path)}`: {e.What} {e.From} → {e.To}"));
        lines.AddRange([string.Empty, "## By hand", string.Empty]);
        foreach (var task in plan.Tasks)
        {
            lines.Add($"- [ ] **{task.Title}**{(task.Major > 0 ? $" (.NET {task.Major})" : string.Empty)}. {task.Advice}{(task.Url is null ? string.Empty : $" [Docs]({task.Url})")}");
            lines.AddRange(task.Because.Select(b => "  - " + b));
            lines.AddRange(task.Spots.Select(s => $"  - `{FolderWalker.Relative(repository.Root, s.Path)}:{s.Line}`"));
        }

        lines.AddRange([string.Empty, "## Then", string.Empty, "- [ ] `dotnet restore`, `dotnet build` and `dotnet test`", "- [ ] Start the app and try it", string.Empty]);
        return string.Join('\n', lines);
    }

    private static XDocument? TryLoad(string text)
    {
        try
        {
            return XDocument.Parse(text, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^\d+")]
    private static partial Regex Leading();

    [GeneratedRegex(@"\bnet(?:coreapp)?((?:[5-9]|[1-9]\d|[23](?=\.\d))\.\d)(?![\d.])", RegexOptions.IgnoreCase)]
    private static partial Regex Moniker();

    [GeneratedRegex(@"Condition\s*=\s*""[^""]*TargetFramework[^""]*'net(?:coreapp)?(\d+\.\d)[^']*'", RegexOptions.IgnoreCase)]
    private static partial Regex FrameworkCondition();

    [GeneratedRegex(@"(""dotnet-ef""\s*:\s*\{\s*""version""\s*:\s*"")([^""]+)", RegexOptions.IgnoreCase)]
    private static partial Regex EfTool();

    [GeneratedRegex(@"\b(UseDotNet|DotNetCoreInstaller)@", RegexOptions.IgnoreCase)]
    private static partial Regex SdkTask();

    [GeneratedRegex(@"^(\s*version\s*:\s*['""]?)(\d+(?:\.[\dx]+){1,2})", RegexOptions.IgnoreCase)]
    private static partial Regex PipelineVersion();

    [GeneratedRegex(@"(\bdotnet-version\s*:\s*['""]?)(\d+(?:\.[\dx]+){1,2})", RegexOptions.IgnoreCase)]
    private static partial Regex WorkflowVersion();

    [GeneratedRegex(@"(mcr\.microsoft\.com/dotnet/(?:sdk|aspnet|runtime|runtime-deps):)(\d+\.\d+(?:\.\d+)?)(-[\w.\-]+)?", RegexOptions.IgnoreCase)]
    private static partial Regex Image();
}
