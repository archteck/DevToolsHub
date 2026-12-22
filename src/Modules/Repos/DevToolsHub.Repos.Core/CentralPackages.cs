using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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

/// <summary>The value one project gives a property.</summary>
public sealed record ProjectValue(string Project, string Value);

/// <summary>
/// A property of the repository's build: one Directory.Build.props sets, or one every project sets (to the same
/// value or not). It can move to Directory.Build.props, or take a new value (net8.0 to net11.0...).
/// </summary>
public sealed record RepoProperty(string Name, string? BuildPropsValue, IReadOnlyList<ProjectValue> ProjectValues, int ProjectCount)
{
    /// <summary>The values found: Directory.Build.props's first, then the projects' (each once).</summary>
    public IReadOnlyList<string> Values { get; } =
        [.. new[] { BuildPropsValue }.Concat(ProjectValues.Select(p => p.Value)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)];

    public bool IsInBuildProps => BuildPropsValue is not null;

    public bool SetByEveryProject => ProjectCount > 0 && ProjectValues.Count == ProjectCount;

    /// <summary>True when the projects (or the projects and Directory.Build.props) don't agree.</summary>
    public bool Differs => Values.Count > 1;

    /// <summary>The value to start with: the newest framework, Directory.Build.props's value, or the one most projects use.</summary>
    public string Value => CentralPackages.IsFrameworkProperty(Name)
        ? Values.OrderBy(v => CentralPackages.FrameworkVersion(v) ?? new Version(0, 0)).Last()
        : BuildPropsValue ?? ProjectValues.GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First().Key;

    /// <summary>Ticked at first: two or more projects repeat the same value, and it isn't in Directory.Build.props yet.</summary>
    public bool MoveByDefault => !IsInBuildProps && SetByEveryProject && ProjectCount >= 2 && !Differs;
}

/// <summary>
/// What to do with a property: <see cref="Move"/> writes <see cref="Value"/> to Directory.Build.props and takes the
/// property out of the projects; otherwise the projects (and Directory.Build.props, when it has it) get the value.
/// </summary>
public sealed record PropertyChoice(string Name, string Value, bool Move);

/// <summary>The global.json to write at the repository's root (or the values to change in the one there).</summary>
public sealed record GlobalJsonChoice(string SdkVersion, string RollForward, bool AllowPrerelease, bool MicrosoftTestingPlatform);

/// <summary>An SDK to offer for global.json: where it comes from, and whether it is on this computer.</summary>
public sealed record SdkSuggestion(string Version, bool IsInstalled, bool IsInGlobalJson);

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
    IReadOnlyList<RepoProperty> CommonProperties,
    IReadOnlyList<string> Warnings,
    bool HasPackagesProps,
    bool HasBuildProps,
    string? GlobalJsonText = null)
{
    public bool HasGlobalJson => GlobalJsonText is not null;

    public string GlobalJsonPath => Path.Combine(Root, "global.json");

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
    private const string CentralSwitch = "ManagePackageVersionsCentrally";

    private const string TestingPlatform = "Microsoft.Testing.Platform";

    /// <summary>Properties that name one project: never common, even when two projects agree.</summary>
    private static readonly HashSet<string> s_perProject = new(StringComparer.OrdinalIgnoreCase)
    {
        "AssemblyName", "RootNamespace", "OutputType", "ProjectGuid", "UserSecretsId", "PackageId", "ApplicationIcon",
        "ApplicationManifest", "StartupObject", "Description", "Title", "Product", "AssemblyTitle", "DocumentationFile",
        "IsPackable", "IsTestProject", "IsPublishable", "PackageTags", "ToolCommandName", "PackAsTool",
        CentralSwitch,
    };

    public static CentralPackagesAnalysis Analyse(string root, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        var warnings = new List<string>();
        var projects = new List<(string Path, XDocument Doc)>();
        foreach (var path in FolderWalker.Files(root, IsProjectFile, cancellationToken: cancellationToken))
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
                                                             || n.Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken))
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

        var common = new List<RepoProperty>();
        var perProject = projects.Select(p => (p.Path, Properties: PlainProperties(p.Doc))).ToList();
        foreach (var (name, value) in existingProperties)
        {
            if (!s_perProject.Contains(name))
            {
                common.Add(new RepoProperty(name, value, ValuesOf(name), projects.Count));
            }
        }

        // Properties every project sets, in the order of the first project: same value or not.
        foreach (var name in perProject.FirstOrDefault().Properties?.Keys ?? Enumerable.Empty<string>())
        {
            if (!s_perProject.Contains(name) && !existingProperties.ContainsKey(name) && perProject.TrueForAll(p => p.Properties.ContainsKey(name)))
            {
                common.Add(new RepoProperty(name, null, ValuesOf(name), projects.Count));
            }
        }

        var globalJson = Path.Combine(root, "global.json");
        string? globalJsonText = null;
        if (File.Exists(globalJson))
        {
            try
            {
                globalJsonText = File.ReadAllText(globalJson);
            }
            catch (IOException ex)
            {
                warnings.Add($"global.json couldn't be read: {ex.Message}");
            }
        }

        return new CentralPackagesAnalysis(root, [.. projects.Select(p => p.Path)], packages, common, warnings,
            File.Exists(packagesProps), File.Exists(buildProps), globalJsonText);

        List<ProjectValue> ValuesOf(string name) =>
            [.. perProject.Where(p => p.Properties.ContainsKey(name)).Select(p => new ProjectValue(p.Path, p.Properties[name]))];
    }

    /// <summary>The target frameworks to offer: the supported ones, newest first.</summary>
    public static IReadOnlyList<string> FrameworkSuggestions { get; } = ["net11.0", "net10.0", "net9.0", "net8.0"];

    /// <summary>The rollForward values of global.json, the usual one first.</summary>
    public static IReadOnlyList<string> RollForwardValues { get; } =
        ["latestFeature", "latestPatch", "latestMinor", "latestMajor", "patch", "feature", "minor", "major", "disable"];

    public static bool IsFrameworkProperty(string name) =>
        name.Equals("TargetFramework", StringComparison.OrdinalIgnoreCase) || name.Equals("TargetFrameworks", StringComparison.OrdinalIgnoreCase);

    /// <summary>The version of a framework moniker: 11.0 for net11.0, 8.0 for net8.0-windows, 3.1 for netcoreapp3.1; the highest of a list.</summary>
    public static Version? FrameworkVersion(string? moniker)
    {
        if (string.IsNullOrWhiteSpace(moniker))
        {
            return null;
        }

        if (moniker.Contains(';', StringComparison.Ordinal))
        {
            return moniker.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(FrameworkVersion).OfType<Version>().DefaultIfEmpty().Max();
        }

        var text = moniker.Trim().ToLowerInvariant();
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        text = dash < 0 ? text : text[..dash];
        text = text.StartsWith("netcoreapp", StringComparison.Ordinal) ? text[10..]
            : text.StartsWith("net", StringComparison.Ordinal) && text.Contains('.', StringComparison.Ordinal) ? text[3..]
            : string.Empty;
        return Version.TryParse(text, out var version) ? version : null;
    }

    /// <summary>The SDK a framework needs: 11.0.100 for net11.0; null when the value isn't a .NET 5+ framework.</summary>
    public static string? SdkFor(string? framework) =>
        FrameworkVersion(framework) is { Major: >= 5 } version ? $"{version.Major}.0.100" : null;

    /// <summary>The SDK version a global.json asks for, or null.</summary>
    public static string? GlobalJsonSdk(string? text)
    {
        try
        {
            return text is null ? null : ParseJson(text)?["sdk"]?["version"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a global.json says now. What it leaves out is what .NET does without it when a version is set
    /// (latestPatch, previews allowed); without a version, the values this app starts a new file with.
    /// </summary>
    public static GlobalJsonChoice ReadGlobalJson(string? text)
    {
        JsonObject? root = null;
        try
        {
            root = text is null ? null : ParseJson(text) as JsonObject;
        }
        catch (JsonException)
        {
            // Not valid JSON: start as if there was no file.
        }

        var sdk = root?["sdk"] as JsonObject;
        var version = StringOf(sdk?["version"]);
        var hasVersion = !string.IsNullOrWhiteSpace(version);
        var rollForward = StringOf(sdk?["rollForward"]);
        return new GlobalJsonChoice(
            version ?? string.Empty,
            RollForwardValues.FirstOrDefault(v => v.Equals(rollForward, StringComparison.OrdinalIgnoreCase)) ?? (hasVersion ? DefaultRollForward : RollForwardValues[0]),
            sdk?["allowPrerelease"] is JsonValue value && value.TryGetValue<bool>(out var allow) ? allow : hasVersion,
            IsTestingPlatform(root?["test"]));
    }

    /// <summary>The rollForward .NET uses when global.json sets a version and no rollForward.</summary>
    private const string DefaultRollForward = "latestPatch";

    private static string? StringOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool IsTestingPlatform(JsonNode? test) =>
        test is JsonObject o && string.Equals(StringOf(o["runner"]), TestingPlatform, StringComparison.OrdinalIgnoreCase);

    /// <summary>The versions in the output of <c>dotnet --list-sdks</c> ("10.0.116 [/usr/lib/dotnet/sdk]"), newest first.</summary>
    public static IReadOnlyList<string> ParseSdkList(string? output) =>
        [.. (output ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => char.IsAsciiDigit(l[0]) && l.Contains('[', StringComparison.Ordinal))
            .Select(l => l[..l.IndexOf('[', StringComparison.Ordinal)].Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderDescending(Comparer<string>.Create(CompareVersions))];

    /// <summary>
    /// The SDKs to offer: the one global.json asks for, the installed ones, and for each supported framework with none
    /// installed its first SDK (for a repository built elsewhere).
    /// </summary>
    public static IReadOnlyList<SdkSuggestion> SdkSuggestions(string? inGlobalJson, IReadOnlyList<string> installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        var missing = FrameworkSuggestions.Select(SdkFor).OfType<string>().Where(sdk => InstalledSdkFor(sdk, installed) is null);
        return [.. new[] { inGlobalJson }.OfType<string>().Concat(installed).Concat(missing)
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderDescending(Comparer<string>.Create(CompareVersions))
            .Select(v => new SdkSuggestion(v, installed.Contains(v, StringComparer.OrdinalIgnoreCase), string.Equals(v, inGlobalJson, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>The SDK to start with for a framework: the newest installed one of its version, or the first one released.</summary>
    public static string? BestSdkFor(string? framework, IReadOnlyList<string> installed) =>
        SdkFor(framework) is { } first ? InstalledSdkFor(first, installed) ?? first : null;

    /// <summary>The newest installed release (no previews) with the major version of <paramref name="sdk"/>, or null.</summary>
    private static string? InstalledSdkFor(string sdk, IReadOnlyList<string> installed)
    {
        var major = sdk[..(sdk.IndexOf('.', StringComparison.Ordinal) + 1)];
        return installed.Where(v => v.StartsWith(major, StringComparison.Ordinal) && !v.Contains('-', StringComparison.Ordinal))
            .OrderDescending(Comparer<string>.Create(CompareVersions)).FirstOrDefault();
    }

    /// <summary>
    /// The global.json text: a new file, or the existing one with the choice's values. Its other values stay, a value
    /// it leaves out is only written when it isn't what .NET does anyway, and a file that already says it all isn't touched.
    /// </summary>
    public static string GlobalJson(string? existing, GlobalJsonChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var root = (existing is null ? null : ParseJson(existing)) as JsonObject ?? [];
        var original = root.DeepClone();
        var hadVersion = !string.IsNullOrWhiteSpace(StringOf(root["sdk"]?["version"]));
        var sdk = root["sdk"] as JsonObject;
        if (sdk is null)
        {
            sdk = [];
            root["sdk"] = sdk;
        }

        sdk["version"] = choice.SdkVersion.Trim();
        if (!hadVersion || sdk["rollForward"] is not null || choice.RollForward != DefaultRollForward)
        {
            sdk["rollForward"] = choice.RollForward;
        }

        if (!hadVersion || sdk["allowPrerelease"] is not null || !choice.AllowPrerelease)
        {
            sdk["allowPrerelease"] = choice.AllowPrerelease;
        }

        if (choice.MicrosoftTestingPlatform)
        {
            var test = root["test"] as JsonObject;
            if (test is null)
            {
                test = [];
                root["test"] = test;
            }

            test["runner"] = TestingPlatform;
        }
        else if (IsTestingPlatform(root["test"]) && root["test"] is JsonObject test)
        {
            test.Remove("runner");
            if (test.Count == 0)
            {
                root.Remove("test");
            }
        }

        if (existing is not null && JsonNode.DeepEquals(original, root))
        {
            return existing;
        }

        var indent = existing is null ? 2 : IndentOfJson(existing);
        var text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, IndentSize = indent });
        var newLine = existing?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newLine, StringComparison.Ordinal) + newLine;

        static int IndentOfJson(string text)
        {
            foreach (var line in text.Split('\n').Skip(1))
            {
                var spaces = line.Length - line.TrimStart(' ').Length;
                if (spaces > 0 && line.Trim().Length > 0)
                {
                    return Math.Min(spaces, 8);
                }
            }

            return 2;
        }
    }

    private static JsonNode? ParseJson(string text) =>
        JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

    /// <summary>
    /// The files to write: every project without its versions (and without the moved properties),
    /// Directory.Packages.props with every version, and Directory.Build.props with the moved properties.
    /// </summary>
    /// <param name="keepOwnVersions">A project that asked for another version keeps it, as VersionOverride.</param>
    public static IReadOnlyList<FileChange> Plan(CentralPackagesAnalysis analysis, IReadOnlyCollection<string> propertiesToMove, bool keepOwnVersions)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(propertiesToMove);
        var choices = analysis.CommonProperties
            .Where(p => propertiesToMove.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .Select(p => new PropertyChoice(p.Name, p.Value, Move: true))
            .ToList();
        return Plan(analysis, choices, keepOwnVersions);
    }

    /// <summary>
    /// The files to write: every project without its versions, Directory.Packages.props with every version, the
    /// properties as <paramref name="properties"/> says (moved to Directory.Build.props, or given a new value), and
    /// global.json when <paramref name="globalJson"/> is given.
    /// </summary>
    public static IReadOnlyList<FileChange> Plan(CentralPackagesAnalysis analysis, IReadOnlyList<PropertyChoice> properties, bool keepOwnVersions,
        GlobalJsonChoice? globalJson = null)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(properties);
        var versions = analysis.Packages.ToDictionary(p => p.Id, p => p.Version, StringComparer.OrdinalIgnoreCase);
        var choices = properties.Where(c => !string.IsNullOrWhiteSpace(c.Value)).ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
        var changes = new List<FileChange>();
        var writesPackagesProps = analysis.Packages.Count > 0 || analysis.HasPackagesProps;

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

            if (writesPackagesProps)
            {
                // Only true goes: a project that says false opts out of central versions.
                RemoveCentralSwitch(doc, onlyTrue: true);
            }

            foreach (var group in PlainPropertyGroups(doc).ToList())
            {
                foreach (var property in group.Elements().Where(e => e.Attribute("Condition") is null && !e.HasElements).ToList())
                {
                    if (!choices.TryGetValue(property.Name.LocalName, out var choice))
                    {
                        continue;
                    }

                    if (choice.Move)
                    {
                        RemoveWithIndent(property);
                    }
                    else if (!string.Equals(property.Value.Trim(), choice.Value.Trim(), StringComparison.Ordinal))
                    {
                        property.Value = choice.Value.Trim();
                    }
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

        if (writesPackagesProps)
        {
            changes.Add(PackagesProps(analysis));
        }

        var inBuildProps = analysis.CommonProperties.Where(p => p.IsInBuildProps).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var toBuildProps = choices.Values.Where(c => c.Move || inBuildProps.Contains(c.Name)).ToList();
        if (toBuildProps.Count > 0 || (writesPackagesProps && analysis.HasBuildProps))
        {
            changes.Add(BuildProps(analysis, toBuildProps, moveCentralSwitch: writesPackagesProps));
        }

        if (globalJson is not null && !string.IsNullOrWhiteSpace(globalJson.SdkVersion))
        {
            changes.Add(new FileChange(analysis.GlobalJsonPath, analysis.GlobalJsonText, GlobalJson(analysis.GlobalJsonText, globalJson)));
        }

        return [.. changes.Where(c => c.After != c.Before)];
    }

    /// <summary>
    /// Writes every file or none: when one can't be written, the ones before it go back to what they were.
    /// The result undoes it all.
    /// </summary>
    public static Task<FileBatch> ApplyAsync(IEnumerable<FileChange> changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return FileBatch.WriteAsync([.. changes], cancellationToken);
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

    /// <summary>
    /// Takes ManagePackageVersionsCentrally out: Directory.Packages.props has it, and is read after Directory.Build.props.
    /// </summary>
    private static void RemoveCentralSwitch(XDocument doc, bool onlyTrue)
    {
        foreach (var group in PlainPropertyGroups(doc).ToList())
        {
            var switches = group.Elements()
                .Where(e => e.Attribute("Condition") is null && e.Name.LocalName.Equals(CentralSwitch, StringComparison.OrdinalIgnoreCase)
                            && (!onlyTrue || e.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)))
                .ToList();
            switches.ForEach(RemoveWithIndent);
            if (switches.Count > 0 && !group.Elements().Any() && !group.Nodes().OfType<XComment>().Any())
            {
                RemoveWithIndent(group);
            }
        }
    }

    /// <summary>Removes the node and the line it was on.</summary>
    internal static void RemoveWithIndent(XNode node)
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
        if (!Elements(doc, CentralSwitch).Any())
        {
            var group = PlainPropertyGroups(doc).FirstOrDefault() ?? AddChild(root, new XElement(ns + "PropertyGroup"), first: true);
            AddChild(group, new XElement(ns + CentralSwitch, "true"));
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

    private static FileChange BuildProps(CentralPackagesAnalysis analysis, IReadOnlyList<PropertyChoice> properties, bool moveCentralSwitch)
    {
        var path = analysis.BuildPropsPath;
        if (!analysis.HasBuildProps)
        {
            var text = new StringBuilder("<Project>\n  <PropertyGroup>\n");
            foreach (var property in properties)
            {
                text.Append(CultureInfo.InvariantCulture, $"    <{property.Name}>{Escape(property.Value.Trim())}</{property.Name}>\n");
            }

            text.Append("  </PropertyGroup>\n</Project>\n");
            return new FileChange(path, null, text.ToString());
        }

        var before = File.ReadAllText(path);
        var doc = XDocument.Parse(before, LoadOptions.PreserveWhitespace);
        var root = doc.Root!;
        if (moveCentralSwitch)
        {
            RemoveCentralSwitch(doc, onlyTrue: false);
        }

        var group = PlainPropertyGroups(doc).FirstOrDefault();
        foreach (var property in properties)
        {
            // The last plain one is the one MSBuild keeps.
            var existing = PlainPropertyGroups(doc).SelectMany(g => g.Elements())
                .LastOrDefault(e => e.Attribute("Condition") is null && !e.HasElements && e.Name.LocalName.Equals(property.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                group ??= AddChild(root, new XElement(root.Name.Namespace + "PropertyGroup"), first: true);
                AddChild(group, new XElement(root.Name.Namespace + property.Name, property.Value.Trim()));
            }
            else if (!string.Equals(existing.Value.Trim(), property.Value.Trim(), StringComparison.Ordinal))
            {
                existing.Value = property.Value.Trim();
            }
        }

        return new FileChange(path, before, Write(doc, before));
    }

    /// <summary>Adds a child on its own line, indented like its siblings (two spaces deeper than the parent).</summary>
    internal static XElement AddChild(XElement parent, XElement child, bool first = false)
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

    internal static string IndentOf(XElement element)
    {
        if (element.PreviousNode is XText { Value: var space } && string.IsNullOrWhiteSpace(space))
        {
            var newline = space.LastIndexOf('\n');
            return newline < 0 ? space : space[(newline + 1)..];
        }

        return string.Empty;
    }

    /// <summary>The document as text, keeping the original's declaration, line endings and last newline.</summary>
    internal static string Write(XDocument doc, string original)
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
