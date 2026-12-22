using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Repos.Core;

/// <summary>What a .NET Framework project is, which decides how it moves.</summary>
public enum MigrationKind
{
    Library,
    Tests,
    WebForms,
    Web,
    WcfService,
    WindowsService,
    Desktop,
    Console,
}

/// <summary>Something in the way of one project, with what made it show up.</summary>
public sealed record MigrationFinding(MigrationLevel Level, string Title, string Advice, string? Url, IReadOnlyList<string> Because, IReadOnlyList<FileSpot> Spots);

/// <summary>A .NET Framework project, and what it takes to move it.</summary>
public sealed class MigrationProject
{
    internal MigrationProject(ProjectInfo info, string framework)
    {
        Info = info;
        Framework = framework;
    }

    public ProjectInfo Info { get; }

    public string Path => Info.Path;

    public string Name => Info.Name;

    /// <summary>The newest .NET Framework it targets, as a moniker: net472.</summary>
    public string Framework { get; }

    public MigrationKind Kind { get; internal set; }

    /// <summary>Heaviest first.</summary>
    public IReadOnlyList<MigrationFinding> Findings { get; internal set; } = [];

    /// <summary>The .NET Framework projects it references: they move before it.</summary>
    public IReadOnlyList<MigrationProject> DependsOn { get; internal set; } = [];

    /// <summary>The .NET Framework projects of the repository that reference it.</summary>
    public IReadOnlyList<MigrationProject> UsedBy { get; internal set; } = [];

    public MigrationLevel Level => Findings.Select(f => f.Level).DefaultIfEmpty(MigrationLevel.Convert).Max();

    /// <summary>The files with code to change or rewrite.</summary>
    public int FilesToChange => Findings.Where(f => f.Level > MigrationLevel.Convert).SelectMany(f => f.Spots).Select(s => s.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    public bool IsWeb => Kind is MigrationKind.Web or MigrationKind.WebForms or MigrationKind.WcfService;

    /// <summary>Uses Windows Forms or WPF, so it needs net11.0-windows.</summary>
    internal bool NeedsWindows { get; set; }

    internal HashSet<string> ReferencedProjects { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal List<(string Name, string? HintPath)> References { get; } = [];

    internal List<PackageInfo> Packages { get; } = [];

    internal HashSet<string> TypeGuids { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal string AssemblyName { get; set; } = string.Empty;

    /// <summary>The files an old-style project compiles; null when it takes everything in its folder.</summary>
    internal HashSet<string>? Compiled { get; set; }

    internal Dictionary<MigrationNote, List<FileSpot>> Spots { get; } = [];
}

/// <summary>A solution with .NET Framework projects, in the order to move them.</summary>
public sealed record MigrationSolution(string Path, string Root, IReadOnlyList<MigrationProject> Projects, IReadOnlyList<ProjectInfo> Modern, IReadOnlyList<string> NotRead)
{
    /// <summary>The group of projects that are in no solution: Path is then the repository's folder.</summary>
    public bool IsLoose { get; init; }

    public MigrationProject First => Projects[0];
}

/// <summary>
/// Reads the .NET Framework projects of a workspace and says what stands between them and modern .NET, and in which
/// order to move them. It reads files only: nothing is built, written or sent.
/// </summary>
public static partial class FrameworkMigration
{
    private const int LargestFile = 2_000_000;
    private const string WebApplication = "349C5851-65DF-11DA-9384-00065B846F21";
    private const string WcfProject = "3D9AD99F-2412-4246-B90B-4EAA41C64699";
    private const string WpfProject = "60DC8134-EBA5-43B8-BCC9-BB4BC16C2548";
    private const string TestProject = "3AC096D0-A1C2-E12C-1390-A8335801FDAB";

    /// <summary>The first words of assemblies that come with .NET Framework.</summary>
    private static readonly string[] s_inTheFramework = ["System", "Microsoft", "mscorlib", "netstandard", "Presentation", "WindowsBase", "WindowsFormsIntegration", "UIAutomation", "ReachFramework", "Accessibility", "Windows"];

    /// <summary>Packages that only serve old-style projects: they go without a replacement.</summary>
    private static readonly string[] s_notNeeded = ["Microsoft.Net.Compilers*", "Microsoft.CodeDom.Providers.DotNetCompilerPlatform", "Microsoft.Bcl*", "Microsoft.Net.Http", "Microsoft.Web.Infrastructure"];

    // ------------------------------------------------------------------- reading

    /// <summary>Every solution under <paramref name="workspace"/> that has .NET Framework projects.</summary>
    /// <param name="workspace">The folder with the repositories.</param>
    /// <param name="packagesFolder">NuGet's folder of downloaded packages; null for the one of the user.</param>
    /// <param name="cancellationToken">Stops the scan.</param>
    public static IReadOnlyList<MigrationSolution> Scan(string workspace, string? packagesFolder = null, CancellationToken cancellationToken = default)
    {
        workspace = System.IO.Path.GetFullPath(workspace);
        packagesFolder ??= Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } set ? set
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        return [.. FolderWalker.Repositories(workspace, cancellationToken: cancellationToken).DefaultIfEmpty(workspace)
            .SelectMany(r => ScanRepository(r, packagesFolder, cancellationToken))];
    }

    private static List<MigrationSolution> ScanRepository(string root, string packagesFolder, CancellationToken cancellationToken)
    {
        var infos = ProjectInventory.Scan(root, cancellationToken);
        var projects = infos.Where(i => FrameworkOf(i) is not null).Select(i => new MigrationProject(i, FrameworkOf(i)!))
            .ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        if (projects.Count == 0)
        {
            return [];
        }

        foreach (var project in projects.Values)
        {
            ReadProject(project);
        }

        ReadFiles(root, projects.Values, cancellationToken);
        var byAssembly = projects.Values.GroupBy(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects.Values)
        {
            // A DLL taken from another project's bin folder is a reference to that project too.
            project.DependsOn = [.. project.ReferencedProjects.Select(r => projects.GetValueOrDefault(r))
                .Concat(project.References.Where(r => r.HintPath is not null).Select(r => byAssembly.GetValueOrDefault(r.Name)))
                .OfType<MigrationProject>().Where(p => p != project).Distinct().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
        }

        foreach (var project in projects.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            project.UsedBy = [.. projects.Values.Where(p => p.DependsOn.Contains(project)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
            project.Kind = KindOf(project);
            project.Findings = [.. Findings(project, root, packagesFolder, byAssembly).OrderByDescending(f => f.Level)];
        }

        return Solutions(root, infos, projects, cancellationToken);
    }

    /// <summary>The newest .NET Framework of a project that targets nothing else that runs; null for any other project.</summary>
    internal static string? FrameworkOf(ProjectInfo info)
    {
        if (info.Error is not null)
        {
            return null;
        }

        if (info.TargetFrameworks.Count == 0)
        {
            // An old-style project that doesn't say is on .NET Framework 4.0. An SDK-style one takes it from somewhere this doesn't read.
            return info.SdkStyle ? null : "net40";
        }

        var frameworks = info.TargetFrameworks.Where(f => !f.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase)).ToList();
        return frameworks.Count == 0 || !frameworks.TrueForAll(f => FrameworkMoniker().IsMatch(f)) ? null
            : frameworks.Select(f => "net" + FrameworkMoniker().Match(f).Groups["version"].Value.Replace(".", string.Empty, StringComparison.Ordinal))
                .OrderBy(f => f, StringComparer.Ordinal).Last();
    }

    private static void ReadProject(MigrationProject project)
    {
        XElement root;
        try
        {
            root = XDocument.Load(project.Path).Root!;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return;
        }

        var folder = System.IO.Path.GetDirectoryName(project.Path)!;
        project.AssemblyName = Property("AssemblyName") is { } assembly && !assembly.Contains("$(", StringComparison.Ordinal) ? assembly : project.Name;
        project.TypeGuids.UnionWith((Property("ProjectTypeGuids") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries).Select(g => g.Trim(' ', '{', '}')));
        project.ReferencedProjects.UnionWith(Items("ProjectReference").Select(i => FullPath(folder, i.Include)).OfType<string>());
        project.References.AddRange(Items("Reference").Select(i => (i.Include.Split(',')[0].Trim(), i.Item.Elements().FirstOrDefault(e => e.Name.LocalName == "HintPath")?.Value.Trim().Replace('\\', '/'))));
        project.References.AddRange(Items("COMReference").Select(i => ("COM: " + i.Include, (string?)null)));
        project.Packages.AddRange(Items("PackageReference").Select(i => project.Info.Packages.FirstOrDefault(p => p.Id.Equals(i.Include, StringComparison.OrdinalIgnoreCase)) ?? new PackageInfo(i.Include, null)));
        project.Packages.AddRange(PackagesConfig(System.IO.Path.Combine(folder, "packages.config")));
        project.NeedsWindows = project.TypeGuids.Contains(WpfProject) || project.References.Any(r => r.Name is "System.Windows.Forms" or "PresentationFramework")
            || string.Equals(Property("UseWPF"), "true", StringComparison.OrdinalIgnoreCase) || string.Equals(Property("UseWindowsForms"), "true", StringComparison.OrdinalIgnoreCase);

        if (!project.Info.SdkStyle)
        {
            var compiled = Items("Compile").Select(i => i.Include).ToList();
            if (!compiled.Exists(c => c.Contains('*', StringComparison.Ordinal)))
            {
                project.Compiled = compiled.Select(c => FullPath(folder, c)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }

        string? Property(string name) => root.Descendants().FirstOrDefault(e => e.Name.LocalName == name && e.Parent?.Name.LocalName == "PropertyGroup" && e.Value.Trim().Length > 0)?.Value.Trim();

        IEnumerable<(XElement Item, string Include)> Items(string name) =>
            root.Descendants().Where(e => e.Name.LocalName == name).Select(e => (e, ((string?)e.Attribute("Include"))?.Trim() ?? string.Empty)).Where(i => i.Item2.Length > 0);
    }

    private static string? FullPath(string folder, string relative)
    {
        if (relative.Contains("$(", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, Uri.UnescapeDataString(relative).Replace('\\', System.IO.Path.DirectorySeparatorChar)));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static List<PackageInfo> PackagesConfig(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return [.. XDocument.Load(path).Descendants().Where(e => e.Name.LocalName == "package" && (string?)e.Attribute("id") is { Length: > 0 })
                .Select(e => new PackageInfo((string)e.Attribute("id")!, (string?)e.Attribute("version")))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return [];
        }
    }

    // ------------------------------------------------------------------- files

    /// <summary>Gives each file to the project that compiles it, or to the one whose folder it is in, and looks for the notes in it.</summary>
    private static void ReadFiles(string root, IReadOnlyCollection<MigrationProject> projects, CancellationToken cancellationToken)
    {
        var byFolder = projects.ToLookup(p => System.IO.Path.GetDirectoryName(p.Path)!, StringComparer.OrdinalIgnoreCase);
        var projectFolders = FolderWalker.Files(root, ProjectInventory.IsProjectFile, cancellationToken: cancellationToken).Select(p => System.IO.Path.GetDirectoryName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var code = new Dictionary<string, List<MigrationProject>>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            foreach (var file in project.Compiled ?? [])
            {
                Give(file, project);
            }
        }

        foreach (var path in FolderWalker.Files(root, _ => true, cancellationToken: cancellationToken))
        {
            var folder = System.IO.Path.GetDirectoryName(path)!;
            var owner = folder;
            while (owner is not null && !projectFolders.Contains(owner))
            {
                owner = owner.Length <= root.Length ? null : System.IO.Path.GetDirectoryName(owner);
            }

            foreach (var project in owner is null ? [] : byFolder[owner])
            {
                if (IsCode(path))
                {
                    if (project.Compiled is null)
                    {
                        Give(path, project);
                    }

                    continue;
                }

                var name = System.IO.Path.GetFileName(path);
                foreach (var note in FrameworkMigrationNotes.All.Where(n => n.Files.Any(f => IsFile(f, name, atRoot: folder.Length == owner!.Length))))
                {
                    Add(project, note, new FileSpot(path, 1));
                }

                if (name.Equals("web.config", StringComparison.OrdinalIgnoreCase) || name.Equals("app.config", StringComparison.OrdinalIgnoreCase))
                {
                    Give(path, project);
                }
            }
        }

        foreach (var (path, owners) in code)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadText(path) is not { } text)
            {
                continue;
            }

            var config = !IsCode(path);
            foreach (var note in FrameworkMigrationNotes.All)
            {
                if ((config ? note.Config : note.Code) is not { } pattern)
                {
                    continue;
                }

                foreach (var match in pattern.EnumerateMatches(text))
                {
                    // Where the match ends: the ones that start at <system.serviceModel> are about what comes last.
                    var index = config ? match.Index + match.Length - 1 : match.Index;
                    if (config ? InXmlComment(text, index) : IsComment(path, text, index))
                    {
                        continue;
                    }

                    var spot = new FileSpot(path, 1 + text.AsSpan(0, index).Count('\n'));
                    owners.ForEach(o => Add(o, note, spot));
                }
            }
        }

        void Give(string file, MigrationProject project)
        {
            if (!code.TryGetValue(file, out var owners))
            {
                code[file] = owners = [];
            }

            owners.Add(project);
        }

        static void Add(MigrationProject project, MigrationNote note, FileSpot spot)
        {
            if (!project.Spots.TryGetValue(note, out var spots))
            {
                project.Spots[note] = spots = [];
            }

            if (spots.Count == 0 || spots[^1] != spot)
            {
                spots.Add(spot);
            }
        }
    }

    private static bool IsCode(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

    private static bool IsFile(string pattern, string name, bool atRoot) =>
        pattern == "web.*.config" ? atRoot && WebTransform().IsMatch(name)
            : pattern.StartsWith('.') ? name.EndsWith(pattern, StringComparison.OrdinalIgnoreCase)
            : atRoot && name.Equals(pattern, StringComparison.OrdinalIgnoreCase);

    private static string? ReadText(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= LargestFile ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsComment(string path, string text, int index)
    {
        if (!path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
        {
            return DotnetUpgrade.IsComment(text, index);
        }

        var start = index == 0 ? 0 : text.LastIndexOf('\n', index - 1) + 1;
        return text.AsSpan(start, index - start).TrimStart().StartsWith("'");
    }

    private static bool InXmlComment(string text, int index)
    {
        var open = text.LastIndexOf("<!--", index, StringComparison.Ordinal);
        return open >= 0 && text.IndexOf("-->", open, StringComparison.Ordinal) is var close && (close < 0 || close > index);
    }

    // ------------------------------------------------------------------- findings

    private static MigrationKind KindOf(MigrationProject project)
    {
        bool Has(string title) => project.Spots.Keys.Any(n => n.Title == title);
        bool Uses(string package) => project.Packages.Exists(p => p.Id.StartsWith(package, StringComparison.OrdinalIgnoreCase));

        if (project.Info.IsTestProject || project.TypeGuids.Contains(TestProject) || Uses("NUnit") || Uses("xunit") || Uses("MSTest")
            || project.References.Exists(r => r.Name.StartsWith("Microsoft.VisualStudio.QualityTools.UnitTest", StringComparison.OrdinalIgnoreCase)))
        {
            return MigrationKind.Tests;
        }

        if (project.TypeGuids.Contains(WebApplication) || project.TypeGuids.Contains(WcfProject) || project.Info.Sdk.StartsWith("MSBuild.SDK.SystemWeb", StringComparison.OrdinalIgnoreCase)
            || (Has("Settings in web.config") && (Has("Global.asax") || Has("Web Forms pages") || File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(project.Path)!, "Global.asax")))))
        {
            var controllers = Has("ASP.NET MVC") || Has("ASP.NET Web API") || Uses("Microsoft.AspNet.Mvc") || Uses("Microsoft.AspNet.WebApi");
            return controllers ? MigrationKind.Web : Has("Web Forms pages") ? MigrationKind.WebForms : Has("WCF services") ? MigrationKind.WcfService : MigrationKind.Web;
        }

        var runs = project.Info.OutputType.EndsWith("Exe", StringComparison.OrdinalIgnoreCase);
        return !runs ? MigrationKind.Library
            : Has("Windows service") || Uses("Topshelf") ? MigrationKind.WindowsService
            : project.NeedsWindows ? MigrationKind.Desktop
            : MigrationKind.Console;
    }

    private static IEnumerable<MigrationFinding> Findings(MigrationProject project, string root, string packagesFolder, Dictionary<string, MigrationProject> byAssembly)
    {
        foreach (var note in FrameworkMigrationNotes.All)
        {
            var spots = project.Spots.GetValueOrDefault(note) ?? [];
            var because = project.Packages.Where(p => MigrationNote.Matches(note.Packages, p.Id)).Select(p => $"{p.Id} {p.Version}".Trim()).ToList();
            because.AddRange(project.References.Where(r => MigrationNote.Matches(note.References, r.Name)).Select(r => r.Name)
                .Where(r => !project.Packages.Exists(p => p.Id.Equals(r, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase));

            // Visual Studio's templates reference assemblies the code never uses: where there is code to look for, a reference alone isn't enough.
            var unused = spots.Count == 0 && note.Code is not null && !project.Packages.Exists(p => MigrationNote.Matches(note.Packages, p.Id)) && note.Level != MigrationLevel.Convert;
            if (unused || (spots.Count == 0 && because.Count == 0))
            {
                continue;
            }

            because.AddRange(spots.Where(s => !IsCode(s.Path)).Select(s => System.IO.Path.GetExtension(s.Path).ToLowerInvariant()).Where(e => note.Files.Contains(e))
                .GroupBy(e => e).Select(g => $"{g.Count()} {g.Key} {(g.Count() == 1 ? "file" : "files")}"));
            yield return new MigrationFinding(note.Level, note.Title, note.Advice, note.Url, because, spots);
        }

        var folder = System.IO.Path.GetDirectoryName(project.Path)!;
        var web = project.IsWeb;
        if (web && project.Path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase))
        {
            yield return new(MigrationLevel.Rewrite, "A web project in Visual Basic", "ASP.NET Core has no Visual Basic projects or Razor views: the site moves to C#. Libraries in Visual Basic can stay as they are.",
                "https://learn.microsoft.com/dotnet/visual-basic/getting-started/strategy", [], [new FileSpot(project.Path, 1)]);
        }

        var com = project.References.Where(r => r.Name.StartsWith("COM: ", StringComparison.Ordinal)).Select(r => r.Name[5..]).ToList();
        if (com.Count > 0)
        {
            yield return new(MigrationLevel.Change, "COM components", "They still work on Windows, but dotnet build can't make the wrapper: build with Visual Studio's MSBuild, or keep the wrapper DLL (tlbimp) in the repository.",
                "https://learn.microsoft.com/dotnet/core/porting/", com, []);
        }

        var loose = project.References.Where(r => r.HintPath is not null ? !FromPackage(project, r.HintPath) && !byAssembly.ContainsKey(r.Name)
            : !r.Name.StartsWith("COM: ", StringComparison.Ordinal) && !project.Info.SdkStyle && !Array.Exists(s_inTheFramework, p => r.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            .Select(r => r.HintPath is null ? $"{r.Name} (installed on the computer)" : $"{r.Name} ({r.HintPath})").ToList();
        if (loose.Count > 0)
        {
            yield return new(MigrationLevel.Change, "DLLs referenced by file", "They were built for .NET Framework. Ask who makes them for a package or a build for modern .NET; without one, try them early, because some work and others fail when they run.",
                "https://learn.microsoft.com/dotnet/core/porting/third-party-deps", loose, []);
        }

        var old = project.Packages.Where(p => !FrameworkMigrationNotes.All.Any(n => MigrationNote.Matches(n.Packages, p.Id)) && !MigrationNote.Matches(s_notNeeded, p.Id)
            && RunsOnModernNet(p, folder, root, packagesFolder) == false).Select(p => $"{p.Id} {p.Version}").ToList();
        if (old.Count > 0)
        {
            yield return new(MigrationLevel.Change, "Packages only for .NET Framework", "The versions in use have no build for modern .NET. Look for a newer one that has, or for another package.",
                "https://learn.microsoft.com/dotnet/core/porting/third-party-deps", old, []);
        }

        if (File.Exists(System.IO.Path.Combine(folder, "packages.config")))
        {
            yield return new(MigrationLevel.Convert, "packages.config", web
                    ? "Visual Studio doesn't convert it in ASP.NET projects. The new project lists its packages as PackageReference: bring only the ones you still use."
                    : "In Visual Studio, right-click packages.config and pick Migrate packages.config to PackageReference. It keeps only the packages you use directly.",
                "https://learn.microsoft.com/nuget/consume-packages/migrate-packages-config-to-package-reference", [], [new FileSpot(System.IO.Path.Combine(folder, "packages.config"), 1)]);
        }

        if (!project.Info.SdkStyle)
        {
            yield return new(MigrationLevel.Convert, "Old project format", "Modern .NET needs an SDK-style project file, a few lines long. It works with .NET Framework too, so convert it first and check that everything still builds."
                    + (web ? " For a web project, start a new one instead." : " Take the version and company attributes out of AssemblyInfo.cs, or the build complains that they are repeated."),
                "https://learn.microsoft.com/dotnet/core/project-sdk/overview", [], [new FileSpot(project.Path, 1)]);
        }

        if (IsTooOld(project.Framework))
        {
            yield return new(MigrationLevel.Convert, "An old .NET Framework", "Go to .NET Framework 4.8 first (4.7.2 at least). It is a small step, and lets the project use the same libraries as modern .NET.",
                "https://learn.microsoft.com/dotnet/core/porting/premigration-needed-changes", [project.Framework], []);
        }
    }

    /// <summary>Before 4.7.2: net472, net48 and net481 are fine.</summary>
    private static bool IsTooOld(string framework) => string.CompareOrdinal(framework, "net472") < 0;

    private static bool FromPackage(MigrationProject project, string hintPath) =>
        hintPath.Contains("/packages/", StringComparison.OrdinalIgnoreCase) || hintPath.StartsWith("packages/", StringComparison.OrdinalIgnoreCase)
        || project.Packages.Exists(p => p.Version is not null && hintPath.Contains($"/{p.Id}.{p.Version}/", StringComparison.OrdinalIgnoreCase));

    /// <summary>Looks at the builds inside the downloaded package. Null when it isn't on this computer.</summary>
    internal static bool? RunsOnModernNet(PackageInfo package, string folder, string root, string packagesFolder)
    {
        if (package.Version is not { Length: > 0 } version || !PlainName().IsMatch(version) || !PlainName().IsMatch(package.Id))
        {
            return null;
        }

        var places = new List<string> { System.IO.Path.Combine(packagesFolder, package.Id.ToLowerInvariant(), version.ToLowerInvariant()) };
        for (var up = folder; up is not null && up.Length >= root.Length; up = System.IO.Path.GetDirectoryName(up))
        {
            places.Add(System.IO.Path.Combine(up, "packages", $"{package.Id}.{version}"));
        }

        if (places.Find(Directory.Exists) is not { } place)
        {
            return null;
        }

        try
        {
            var lib = System.IO.Path.Combine(place, "lib");
            if (!Directory.Exists(lib))
            {
                return true;
            }

            var builds = Directory.GetDirectories(lib).Select(d => System.IO.Path.GetFileName(d)!).ToList();
            return builds.Exists(b => b.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase) || CentralPackages.FrameworkVersion(b) is not null)
                || (builds.Count == 0 && Directory.GetFiles(lib, "*.dll").Length == 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------- solutions and order

    private static List<MigrationSolution> Solutions(string root, IReadOnlyList<ProjectInfo> infos, Dictionary<string, MigrationProject> projects, CancellationToken cancellationToken)
    {
        var all = infos.ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        var found = new List<MigrationSolution>();
        var placed = new HashSet<MigrationProject>();
        foreach (var path in FolderWalker.Files(root, n => n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken)
            .Where(p => !p.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || !File.Exists(System.IO.Path.ChangeExtension(p, ".slnx"))))
        {
            var listed = ProjectsOf(path);
            var mine = new HashSet<MigrationProject>();
            foreach (var project in listed.Select(l => l.Path is null ? null : projects.GetValueOrDefault(l.Path)).OfType<MigrationProject>())
            {
                Take(project, mine);
            }

            if (mine.Count == 0)
            {
                continue;
            }

            placed.UnionWith(mine);
            found.Add(new MigrationSolution(path, root, Order(mine), [.. listed.Select(l => l.Path is null ? null : all.GetValueOrDefault(l.Path)).OfType<ProjectInfo>().Where(i => IsModern(i))],
                [.. listed.Where(l => l.Path is null || !all.TryGetValue(l.Path, out var info) || (!projects.ContainsKey(l.Path) && !IsModern(info))).Select(l => l.Name)]));
        }

        var loose = projects.Values.Where(p => !placed.Contains(p)).ToList();
        if (loose.Count > 0)
        {
            found.Add(new MigrationSolution(root, root, Order(loose), [], []) { IsLoose = true });
        }

        return found;

        static bool IsModern(ProjectInfo info) => info.Error is null && info.TargetFrameworks.Count > 0 && FrameworkOf(info) is null;

        // What a project references comes along even when the solution doesn't list it.
        static void Take(MigrationProject project, HashSet<MigrationProject> taken)
        {
            if (taken.Add(project))
            {
                foreach (var dependency in project.DependsOn)
                {
                    Take(dependency, taken);
                }
            }
        }
    }

    private static List<(string Name, string? Path)> ProjectsOf(string solution)
    {
        try
        {
            var paths = solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
                ? XDocument.Load(solution).Descendants().Where(e => e.Name.LocalName == "Project").Select(e => (string?)e.Attribute("Path")).OfType<string>().ToList()
                : SolutionFiles.Read(solution).Projects;
            var folder = System.IO.Path.GetDirectoryName(solution)!;
            return [.. paths.Select(p => (p, p.Contains("://", StringComparison.Ordinal) ? null : FullPath(folder, p)))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return [];
        }
    }

    /// <summary>
    /// A project comes after the ones it references. Among the ones that can go next: tests first, because they check what has
    /// just moved, then the ones with the least to change, then the ones that more projects wait for.
    /// </summary>
    internal static IReadOnlyList<MigrationProject> Order(IReadOnlyCollection<MigrationProject> projects)
    {
        var waiting = projects.OrderBy(p => p.Kind == MigrationKind.Tests ? 0 : 1).ThenBy(p => p.Level).ThenBy(p => p.FilesToChange)
            .ThenByDescending(p => p.UsedBy.Count).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var order = new List<MigrationProject>();
        while (waiting.Count > 0)
        {
            // Projects that reference each other don't build, but a list of DLLs can go in circles: then the easiest goes first.
            var next = waiting.Find(p => !p.DependsOn.Any(waiting.Contains)) ?? waiting[0];
            waiting.Remove(next);
            order.Add(next);
        }

        return order;
    }

    // ------------------------------------------------------------------- what to do

    /// <summary>What to put in TargetFramework(s): both while projects on .NET Framework still need it, or only the new one.</summary>
    public static string TargetFor(MigrationProject project, int target)
    {
        ArgumentNullException.ThrowIfNull(project);
        var modern = $"net{target}.0" + (project.NeedsWindows && !project.IsWeb ? "-windows" : string.Empty);
        var both = project.Kind switch
        {
            MigrationKind.Library => project.UsedBy.Count > 0,
            MigrationKind.Tests => project.DependsOn.Count > 0 && project.DependsOn.All(d => d.Kind == MigrationKind.Library),
            _ => !project.IsWeb && project.UsedBy.Any(u => u.Kind != MigrationKind.Tests),
        };
        return both ? $"{(IsTooOld(project.Framework) ? "net48" : project.Framework)};{modern}" : modern;
    }

    /// <summary>The steps to move one project, in order.</summary>
    public static IReadOnlyList<string> StepsFor(MigrationProject project, int target)
    {
        ArgumentNullException.ThrowIfNull(project);
        var to = TargetFor(project, target);
        var steps = new List<string>();
        if (project.IsWeb)
        {
            steps.Add($"Create a new ASP.NET Core project on {to} next to this one. A small site can move in one go. For a big one, YARP in the new project sends what hasn't moved yet to the old site.");
            steps.Add(project.Kind switch
            {
                MigrationKind.WebForms => "Move it page by page, the simple ones first.",
                MigrationKind.WcfService => "Move it service by service, with the same contracts.",
                _ => "Move it controller by controller, with its views.",
            });
            steps.Add("Solve what is listed below as each part moves, and take the old project out at the end.");
            return steps;
        }

        if (IsTooOld(project.Framework))
        {
            steps.Add("Go to .NET Framework 4.8, with the projects that use it, and test.");
        }

        if (!project.Info.SdkStyle)
        {
            steps.Add("Convert the project file to SDK style with PackageReference, still on .NET Framework, and test.");
        }

        var both = to.Contains(';', StringComparison.Ordinal);
        steps.Add(!both ? $"Set TargetFramework to {to}."
            : project.Kind == MigrationKind.Tests ? $"Set TargetFrameworks to {to}: the same tests check the old and the new build."
            : $"Set TargetFrameworks to {to}: {Names(project.UsedBy)} still {(project.UsedBy.Count == 1 ? "needs" : "need")} the .NET Framework build.");
        steps.Add(project.Findings.Any(f => f.Level > MigrationLevel.Convert) ? "Solve what is listed below, build and run the tests." : "Build and run the tests.");
        if (both)
        {
            steps.Add($"When no project on .NET Framework uses it, leave only {to.Split(';')[^1]}.");
        }

        return steps;
    }

    /// <summary>Why the first project of the list is the one to start with.</summary>
    public static string WhyFirst(MigrationSolution solution)
    {
        ArgumentNullException.ThrowIfNull(solution);
        var first = solution.First;
        var reasons = new List<string>
        {
            first.DependsOn.Count == 0 ? "it doesn't depend on any other .NET Framework project" : "it is the easiest of projects that depend on each other",
            first.Level switch
            {
                MigrationLevel.Convert => "only its project and configuration files change",
                MigrationLevel.Change => string.Create(CultureInfo.InvariantCulture, $"it has the least to change{(first.FilesToChange > 0 ? $" ({first.FilesToChange} {(first.FilesToChange == 1 ? "file" : "files")})" : string.Empty)}"),
                _ => "every project that can go first has something to rewrite",
            },
        };
        if (first.UsedBy.Count > 0)
        {
            reasons.Add($"{Names(first.UsedBy)} {(first.UsedBy.Count == 1 ? "waits" : "wait")} for it");
        }

        return string.Join(", ", reasons[..^1]) + " and " + reasons[^1];
    }

    public static string Names(IReadOnlyList<MigrationProject> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);
        return projects.Count > 3 ? $"{projects[0].Name}, {projects[1].Name} and {projects.Count - 2} more"
            : projects.Count < 2 ? string.Concat(projects.Select(p => p.Name))
            : string.Join(", ", projects.SkipLast(1).Select(p => p.Name)) + " and " + projects[^1].Name;
    }

    /// <summary>The whole plan as a checklist in Markdown, for a work item.</summary>
    public static string ToMarkdown(MigrationSolution solution, int target)
    {
        const int mostSpots = 20;
        ArgumentNullException.ThrowIfNull(solution);
        var lines = new List<string>
        {
            $"# {System.IO.Path.GetFileName(solution.Path)}: from .NET Framework to .NET {target}", string.Empty,
            $"Start with **{solution.First.Name}**: {WhyFirst(solution)}.", string.Empty,
        };
        foreach (var (index, project) in solution.Projects.Index())
        {
            lines.AddRange([$"## {index + 1}. {project.Name} ({project.Framework} → {TargetFor(project, target)})", string.Empty]);
            if (project.DependsOn.Count > 0)
            {
                lines.AddRange([$"After {Names(project.DependsOn)}.", string.Empty]);
            }

            lines.AddRange(StepsFor(project, target).Select(s => "- [ ] " + s));
            if (project.Findings.Count > 0)
            {
                lines.AddRange([string.Empty, "What is in the way:", string.Empty]);
            }

            foreach (var finding in project.Findings)
            {
                lines.Add($"- [ ] **{finding.Title}** ({LevelText(finding.Level).ToLowerInvariant()}). {finding.Advice}{(finding.Url is null ? string.Empty : $" [Docs]({finding.Url})")}");
                lines.AddRange(finding.Because.Select(b => "  - " + b));
                lines.AddRange(finding.Spots.Take(mostSpots).Select(s => $"  - `{FolderWalker.Relative(solution.Root, s.Path)}:{s.Line}`"));
                if (finding.Spots.Count > mostSpots)
                {
                    lines.Add($"  - and {finding.Spots.Count - mostSpots} more");
                }
            }

            lines.Add(string.Empty);
        }

        if (solution.NotRead.Count > 0)
        {
            lines.AddRange(["## Not analysed", string.Empty, .. solution.NotRead.Select(n => "- " + n), string.Empty]);
        }

        return string.Join('\n', lines);
    }

    public static string LevelText(MigrationLevel level) => level switch
    {
        MigrationLevel.Rewrite => "Rewrite",
        MigrationLevel.Change => "Change",
        _ => "Convert",
    };

    [GeneratedRegex(@"^(?:v(?<version>[1-4](?:\.\d+)*)|net(?<version>[1-4]\d{1,2}))(?:-client)?$", RegexOptions.IgnoreCase)]
    private static partial Regex FrameworkMoniker();

    /// <summary>No ranges, properties or paths.</summary>
    [GeneratedRegex(@"^\w[\w.+-]*$")]
    private static partial Regex PlainName();

    [GeneratedRegex(@"^web\.[^.]+\.config$", RegexOptions.IgnoreCase)]
    private static partial Regex WebTransform();
}
