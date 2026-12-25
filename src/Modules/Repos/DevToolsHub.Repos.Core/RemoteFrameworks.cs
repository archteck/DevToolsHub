using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Repos.Core;

public enum BranchState
{
    /// <summary>A project is on a .NET older than the target.</summary>
    Behind,
    UpToDate,

    /// <summary>Only .NET Framework or .NET Standard: that is a migration, not an upgrade.</summary>
    OtherFramework,
    NoProjects,

    /// <summary>The version comes from somewhere this doesn't read, or GitHub didn't answer.</summary>
    Unknown,
}

/// <summary>What the project files of a branch say, read from GitHub without a clone.</summary>
/// <param name="Oldest">The .NET of the project that is furthest behind, by the newest framework of each; null when none is on modern .NET.</param>
/// <param name="Frameworks">Every framework in use.</param>
/// <param name="IsPartial">Something couldn't be read, so a project may be missing.</param>
public sealed record RemoteFrameworks(int? Oldest, IReadOnlyList<string> Frameworks, int Projects, bool HasTests, bool IsPartial)
{
    public static RemoteFrameworks Unread { get; } = new(null, [], 0, false, true);

    public BranchState StateFor(int target) =>
        Oldest < target ? BranchState.Behind
        : IsPartial ? BranchState.Unknown
        : Projects == 0 ? BranchState.NoProjects
        : Oldest is null ? BranchState.OtherFramework
        : BranchState.UpToDate;

    /// <summary>The files that say it: the projects, and the Directory.Build.props above them.</summary>
    public static bool IsWanted(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parts = path.Split('/');
        return (ProjectInventory.IsProjectFile(path) || IsProps(parts[^1])) && !parts[..^1].Any(FolderWalker.SkippedFolders.Contains);
    }

    private static bool IsProps(string name) => name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase);

    /// <summary>By the same rules as <see cref="ProjectInventory"/>, from the texts of the files by their path ("src/Api/Api.csproj").</summary>
    public static RemoteFrameworks Read(IReadOnlyDictionary<string, string?> files, bool isPartial = false)
    {
        ArgumentNullException.ThrowIfNull(files);
        var documents = files.ToDictionary(f => f.Key, f => Load(f.Value), StringComparer.Ordinal);
        var frameworks = new List<string>();
        int? oldest = null;
        var projects = 0;
        var hasTests = false;
        foreach (var (path, document) in documents.Where(d => ProjectInventory.IsProjectFile(d.Key)))
        {
            projects++;
            if (document?.Root is not { } root)
            {
                isPartial = true;
                continue;
            }

            hasTests |= root.Descendants().Any(e => e.Name.LocalName == "PackageReference" && (string?)e.Attribute("Include") is { } id && ProjectInfo.IsTestPackage(id));
            var chain = new[] { root }.Concat(PropsAbove(path, documents)).ToList();
            var value = Property(chain, "TargetFrameworks") ?? Property(chain, "TargetFramework") ?? Property(chain, "TargetFrameworkVersion");
            if (value is null || value.Contains("$(", StringComparison.Ordinal))
            {
                isPartial = true;
                continue;
            }

            var own = value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            frameworks.AddRange(own);
            if (own.Select(CentralPackages.FrameworkVersion).OfType<Version>().Select(v => (int?)v.Major).Max() is { } newest)
            {
                oldest = Math.Min(oldest ?? newest, newest);
            }
        }

        return new(oldest, [.. frameworks.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => CentralPackages.FrameworkVersion(f) ?? new Version(0, 0))], projects, hasTests, isPartial);
    }

    /// <summary>The value nearest the project; one that is another property ($(NetVersion)) is looked up too.</summary>
    private static string? Property(List<XElement> chain, string name, int depth = 0)
    {
        var value = chain.SelectMany(r => r.Elements().Where(e => e.Name.LocalName == "PropertyGroup").SelectMany(g => g.Elements().Where(e => e.Name.LocalName == name)))
            .Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);
        return depth < 3 && value is not null && value.StartsWith("$(", StringComparison.Ordinal) && value.EndsWith(')') && value.IndexOf(')', StringComparison.Ordinal) == value.Length - 1
            ? Property(chain, value[2..^1], depth + 1) ?? value : value;
    }

    private static IEnumerable<XElement> PropsAbove(string project, Dictionary<string, XDocument?> documents)
    {
        for (var folder = Folder(project); ; folder = Folder(folder))
        {
            if (documents.FirstOrDefault(d => IsProps(d.Key.Split('/')[^1]) && Folder(d.Key) == folder).Value?.Root is { } root)
            {
                yield return root;
            }

            if (folder.Length == 0)
            {
                yield break;
            }
        }

        static string Folder(string path) => path.LastIndexOf('/') is >= 0 and var slash ? path[..slash] : string.Empty;
    }

    private static XDocument? Load(string? text)
    {
        try
        {
            // GitHub sends the byte order mark with the text.
            return text is null ? null : XDocument.Parse(text.TrimStart('\uFEFF'));
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
