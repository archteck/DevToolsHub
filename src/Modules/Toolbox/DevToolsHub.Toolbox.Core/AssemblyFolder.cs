using System.Globalization;

namespace DevToolsHub.Toolbox.Core;

/// <summary>A .NET assembly of a folder, with what looks wrong in it next to the others.</summary>
/// <param name="RelativePath">From the folder, with forward slashes.</param>
public sealed record AssemblyFile(string RelativePath, string Path, AssemblyReport Report, IReadOnlyList<string> Problems)
{
    public string Version => Report.Value("Assembly version");

    public string FileVersion => Report.Value("File version");

    /// <summary>With the commit it was built from, when the build says.</summary>
    public string ProductVersion => Report.Value("Product version");

    public string Framework => Report.Value("Target framework").Split("  (")[0];

    /// <summary>Without what else it says of its code.</summary>
    public string Platform => Report.Value("Platform").Split(" (")[0];

    public bool IsDebug => Report.Value("Build").StartsWith("Debug", StringComparison.Ordinal);

    public bool HasProblems => Problems.Count > 0;

    /// <summary>Part of .NET, or a package of Microsoft.</summary>
    public bool IsMicrosoft => Report.Value("Company").StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The assemblies of a published folder, such as the one of an IIS site or a Windows service. The files are only read.</summary>
/// <param name="Native">How many .dll and .exe files aren't .NET ones.</param>
/// <param name="Unreadable">Files that couldn't be opened.</param>
public sealed record AssemblyFolder(string Path, IReadOnlyList<AssemblyFile> Files, int Native, IReadOnlyList<string> Unreadable, bool IsPartial)
{
    /// <summary>A published app has hundreds; a whole disk isn't what was meant.</summary>
    public const int MaxFiles = 5000;

    public static bool HasAssemblies(string folder) => Directory.EnumerateFiles(folder).Any(IsCandidate);

    public static AssemblyFolder Read(string folder, CancellationToken cancellationToken = default)
    {
        folder = System.IO.Path.GetFullPath(folder);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var paths = Directory.EnumerateFiles(folder, "*", options).Where(IsCandidate).Take(MaxFiles + 1).ToList();
        var read = new List<(string Path, AssemblyReport Report)>();
        var unreadable = new List<string>();
        var native = 0;
        foreach (var path in paths.Take(MaxFiles))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var stream = File.OpenRead(path);
                var report = AssemblyInspector.Read(stream, System.IO.Path.GetFileName(path));
                if (report.Success)
                {
                    read.Add((path, report));
                }
                else
                {
                    native++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(Relative(path));
            }
        }

        var problems = Problems(read);
        return new(folder,
            [.. read.Select(r => new AssemblyFile(Relative(r.Path), r.Path, r.Report, problems.GetValueOrDefault(r.Path) ?? []))
                .OrderByDescending(f => f.HasProblems).ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)],
            native, unreadable, paths.Count > MaxFiles);

        string Relative(string path) => System.IO.Path.GetRelativePath(folder, path).Replace('\\', '/');
    }

    /// <summary>The assemblies as CSV (Excel opens it).</summary>
    public static string ToCsv(IEnumerable<AssemblyFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return string.Join(Environment.NewLine, files.Select(f => (string[])[f.RelativePath, f.Version, f.FileVersion, f.ProductVersion, f.Framework, f.IsDebug ? "Debug" : "Release", f.Platform, string.Join(" / ", f.Problems)])
            .Prepend(["File", "Assembly version", "File version", "Product version", "Target framework", "Build", "Platform", "To look at"])
            .Select(r => string.Join(',', r.Select(v => v.IndexOfAny([',', '"', '\n', '\r', ';']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v)))) + Environment.NewLine;
    }

    private static bool IsCandidate(string path) =>
        (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) && !path.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, List<string>> Problems(List<(string Path, AssemblyReport Report)> read)
    {
        var problems = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (path, _) in read.Where(r => r.Report.Value("Build").StartsWith("Debug", StringComparison.Ordinal)))
        {
            Add(path, "It is a Debug build: slower, and not what a release publishes.");
        }

        // Only the ones side by side: another folder can be another app, or the same package for another system.
        foreach (var folder in read.GroupBy(r => System.IO.Path.GetDirectoryName(r.Path)))
        {
            var here = folder.DistinctBy(r => r.Report.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(r => r.Report.Name, StringComparer.OrdinalIgnoreCase);
            var wanted = folder.SelectMany(r => r.Report.References.Select(a => (By: r.Report.Name, a.Name, Version: Version.Parse(a.Version)))).GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var asked in wanted.Where(a => here.ContainsKey(a.Key)))
            {
                var file = here[asked.Key];
                var version = Version.Parse(file.Report.Value("Assembly version"));
                var newer = asked.Where(a => a.Version > version).OrderByDescending(a => a.Version).ThenBy(a => a.By, StringComparer.OrdinalIgnoreCase).ToList();
                if (newer.Count > 0)
                {
                    var others = newer.Select(a => a.By).Distinct(StringComparer.OrdinalIgnoreCase).Count() - 1;
                    Add(file.Path, string.Create(CultureInfo.InvariantCulture, $"It is version {version}, and {newer[0].By} asks for {newer[0].Version}{(others > 0 ? $" ({others} more ask for a newer one too)" : string.Empty)}: it can fail to load when it is needed."));
                }
            }

            var x86 = folder.Where(r => r.Report.Value("Platform") == "x86").ToList();
            var x64 = folder.Where(r => r.Report.Value("Platform") is "x64" or "ARM64").ToList();
            if (x86.Count > 0 && x64.Count > 0)
            {
                foreach (var (path, report) in x86.Count <= x64.Count ? x86 : x64)
                {
                    Add(path, $"It is {report.Value("Platform")}, next to others that are {(x86.Count <= x64.Count ? x64[0] : x86[0]).Report.Value("Platform")}: one process can't load both.");
                }
            }
        }

        return problems;

        void Add(string path, string problem)
        {
            if (!problems.TryGetValue(path, out var list))
            {
                problems[path] = list = [];
            }

            list.Add(problem);
        }
    }
}
