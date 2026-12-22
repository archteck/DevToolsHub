using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <summary>How many pull requests an entry opens.</summary>
public enum DependabotGrouping
{
    /// <summary>One for each package.</summary>
    Separate,

    /// <summary>One with everything.</summary>
    Together,

    /// <summary>One with the minor and patch updates, and one for each major.</summary>
    MajorsApart,

    /// <summary>Groups written by hand: left alone.</summary>
    Custom,
}

/// <summary>Something Dependabot can keep up to date and the folders where it was found.</summary>
public sealed record DependabotSource(string Ecosystem, IReadOnlyList<string> Directories);

/// <summary>An entry of <c>updates</c>.</summary>
public sealed record DependabotUpdate(int Index, string Ecosystem, IReadOnlyList<string> Directories, DependabotSchedule Schedule, string? MultiGroup, JsonObject Node)
{
    private const string Major = "version-update:semver-major";

    public string Title => Dependabot.TitleOf(Ecosystem);

    public int? Limit => Number(Node["open-pull-requests-limit"]);

    public int? CooldownDays => Number((Node["cooldown"] as JsonObject)?["default-days"]);

    public string? TargetBranch => Text(Node["target-branch"]);

    public string? CommitPrefix => Text((Node["commit-message"] as JsonObject)?["prefix"]);

    public IReadOnlyList<string> Labels => Texts(Node["labels"]);

    public IReadOnlyList<string> Assignees => Texts(Node["assignees"]);

    public DependabotGrouping Grouping
    {
        get
        {
            if (Node["groups"] is not JsonObject { Count: > 0 } groups)
            {
                return DependabotGrouping.Separate;
            }

            if (groups.Count > 1 || groups.First().Value is not JsonObject group
                || group.Any(p => p.Key is not ("patterns" or "update-types"))
                || (group["patterns"] is { } patterns && !Texts(patterns).SequenceEqual(["*"])))
            {
                return DependabotGrouping.Custom;
            }

            return group["update-types"] is not { } types ? DependabotGrouping.Together
                : Texts(types).Order(StringComparer.Ordinal).SequenceEqual(["minor", "patch"]) ? DependabotGrouping.MajorsApart
                : DependabotGrouping.Custom;
        }
    }

    public bool SkipsMajors => Ignores.Any(IsMajorRule);

    /// <summary>The packages never updated (rules with a name and nothing else).</summary>
    public IReadOnlyList<string> IgnoredPackages => [.. Ignores.Select(IgnoredName).OfType<string>()];

    internal IEnumerable<JsonNode?> Ignores => Node["ignore"] as JsonArray ?? [];

    internal static bool IsMajorRule(JsonNode? rule) =>
        rule is JsonObject { Count: 2 } o && Text(o["dependency-name"]) == "*" && Texts(o["update-types"]).SequenceEqual([Major]);

    internal static string? IgnoredName(JsonNode? rule) => rule is JsonObject { Count: 1 } o ? Text(o["dependency-name"]) : null;

    internal static JsonObject MajorRule() => new() { ["dependency-name"] = "*", ["update-types"] = new JsonArray(Major) };

    internal static string? Text(JsonNode? node) =>
        node is JsonValue v ? (v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString()) : null;

    /// <summary>A list of texts, or a single one written without a list.</summary>
    internal static IReadOnlyList<string> Texts(JsonNode? node) =>
        node is JsonArray list ? [.. list.Select(Text).OfType<string>()] : Text(node) is { } one ? [one] : [];

    private static int? Number(JsonNode? node) => int.TryParse(Text(node), out var value) ? value : null;
}

/// <summary>What a dependabot.yml says, or why it can't be read.</summary>
public sealed record DependabotFile(IReadOnlyList<DependabotUpdate> Updates, string? Error, string? Version = null);

/// <summary>
/// Reads, creates and changes <c>.github/dependabot.yml</c>. Changes go through <see cref="YamlPatch"/>, so comments
/// and the options this doesn't know (registries, allow, groups written by hand) stay as they were.
/// </summary>
public static partial class Dependabot
{
    public const string FileName = "dependabot.yml";

    private static readonly Dictionary<string, string> s_titles = new(StringComparer.Ordinal)
    {
        ["nuget"] = "NuGet packages",
        ["dotnet-sdk"] = ".NET SDK (global.json)",
        ["github-actions"] = "GitHub Actions",
        ["npm"] = "npm packages",
        ["docker"] = "Docker images",
        ["docker-compose"] = "Docker Compose images",
        ["gitsubmodule"] = "Git submodules",
        ["devcontainers"] = "Dev containers",
    };

    // The other values GitHub documents.
    private static readonly HashSet<string> s_others = new(StringComparer.Ordinal)
    {
        "apm", "bazel", "bun", "bundler", "cargo", "composer", "conda", "deno", "elm", "gomod", "gradle", "helm", "julia", "maven", "mix", "nix",
        "opentofu", "pip", "pre-commit", "pub", "rust-toolchain", "sbt", "swift", "terraform", "uv", "vcpkg",
    };

    public static string TitleOf(string ecosystem) => s_titles.GetValueOrDefault(ecosystem, ecosystem);

    /// <summary>The file GitHub reads (.yml, or .yaml when that is the one there).</summary>
    public static string PathOf(string repository)
    {
        var yml = Path.Combine(repository, ".github", FileName);
        var yaml = Path.ChangeExtension(yml, ".yaml");
        return !File.Exists(yml) && File.Exists(yaml) ? yaml : yml;
    }

    public static string Read(string repository)
    {
        var path = PathOf(repository);
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    public static void Write(string repository, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var path = PathOf(repository);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (text.Length > 0 && !text.EndsWith('\n'))
        {
            text += text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        }

        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static DependabotFile Parse(string text)
    {
        JsonNode? root;
        try
        {
            root = Yaml.Parse(text);
        }
        catch (Yaml.YamlException ex)
        {
            return new([], ex.Message);
        }

        if (root is null)
        {
            return new([], null);
        }

        if (root is not JsonObject map || (map["updates"] is { } node && node is not JsonArray))
        {
            return new([], "This isn't a dependabot.yml: it needs version: 2 and a list of updates.");
        }

        var updates = new List<DependabotUpdate>();
        var list = map["updates"] as JsonArray ?? [];
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] is not JsonObject item)
            {
                return new([], $"Item {i + 1} of updates isn't an entry with a package-ecosystem.");
            }

            var group = DependabotUpdate.Text(item["multi-ecosystem-group"]);
            var schedule = item["schedule"] ?? (group is null ? null : YamlPatch.At(map, ["multi-ecosystem-groups", group, "schedule"]));
            updates.Add(new DependabotUpdate(i, DependabotUpdate.Text(item["package-ecosystem"]) ?? string.Empty,
                [.. DependabotUpdate.Texts(item["directory"]), .. DependabotUpdate.Texts(item["directories"])], DependabotSchedule.From(schedule), group, item));
        }

        return new(updates, null, DependabotUpdate.Text(map["version"]));
    }

    /// <summary>What the repository has that Dependabot can update, the .NET ones first.</summary>
    public static IReadOnlyList<DependabotSource> Detect(string repository, CancellationToken cancellationToken = default)
    {
        var submodules = Submodules(repository);
        var files = FolderWalker.Files(repository, n => SourceOf(n) is not null, cancellationToken: cancellationToken)
            .Select(f => (Name: Path.GetFileName(f), Folder: FolderOf(repository, f)))
            .Where(f => !submodules.Any(s => f.Folder == s || f.Folder.StartsWith(s + "/", StringComparison.Ordinal)))
            .ToList();
        var found = new List<DependabotSource>();

        // From a folder, Dependabot reads the solutions and projects right in it, and what they lead to.
        var solutions = files.Where(f => IsSolution(f.Name)).Select(f => f.Folder).Distinct().ToList();
        var projects = files.Where(f => IsProject(f.Name)).Select(f => f.Folder).Distinct().ToList();
        if (projects.Count > 0)
        {
            Add("nuget", solutions.Contains("/") || projects.Contains("/") ? ["/"] : solutions.Count > 0 ? solutions : projects);
        }

        Add("dotnet-sdk", Folders("dotnet-sdk"));
        if (files.Any(f => f.Folder == "/.github/workflows") || files.Any(f => f.Folder == "/" && f.Name is "action.yml" or "action.yaml"))
        {
            Add("github-actions", ["/"]);
        }

        Add("npm", Folders("npm"));
        Add("docker", Folders("docker"));
        Add("docker-compose", Folders("docker-compose"));
        if (submodules.Count > 0)
        {
            Add("gitsubmodule", ["/"]);
        }

        if (files.Any(f => SourceOf(f.Name) == "devcontainers"))
        {
            Add("devcontainers", ["/"]);
        }

        return found;

        IReadOnlyList<string> Folders(string ecosystem) => [.. files.Where(f => SourceOf(f.Name) == ecosystem).Select(f => f.Folder).Distinct()];

        void Add(string ecosystem, IReadOnlyList<string> folders)
        {
            if (folders.Count > 0)
            {
                found.Add(new DependabotSource(ecosystem, [.. folders.Order(StringComparer.Ordinal)]));
            }
        }
    }

    /// <summary>A new file for what was found: one pull request a week for each kind, on Monday morning.</summary>
    public static string Create(IEnumerable<DependabotSource> sources, string timeZone)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var updates = new JsonArray([.. sources.Select(s => (JsonNode)NewEntry(s, timeZone))]);
        var body = YamlPatch.Write(new JsonObject { ["updates"] = updates });
        return "# Dependabot opens pull requests with new versions of what this repository uses.\n"
               + "# https://docs.github.com/code-security/reference/supply-chain-security/dependabot-options-reference\n\nversion: 2\n" + body;
    }

    public static JsonObject NewEntry(DependabotSource source, string timeZone)
    {
        ArgumentNullException.ThrowIfNull(source);
        var entry = new JsonObject { ["package-ecosystem"] = source.Ecosystem };
        SetFolders(entry, source.Directories);
        entry["schedule"] = new JsonObject { ["interval"] = "weekly", ["day"] = "monday", ["time"] = "09:00", ["timezone"] = timeZone };
        entry["groups"] = Groups(source.Ecosystem, DependabotGrouping.Together);
        return entry;
    }

    /// <summary>Adds an entry; a text without <c>version</c> or <c>updates</c> gets them.</summary>
    public static string Add(string text, JsonObject entry)
    {
        text = Parse(text).Version is null ? YamlPatch.Set(text, ["version"], 2) : text;
        return YamlPatch.Append(text, ["updates"], entry);
    }

    public static string Remove(string text, int index) => YamlPatch.Set(text, ["updates", index], null);

    /// <summary>Changes one option of an entry; null removes it.</summary>
    public static string SetOption(string text, int index, IReadOnlyList<object> option, JsonNode? value) =>
        YamlPatch.Set(text, ["updates", index, .. option], value);

    public static string SetDirectories(string text, int index, IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (folders.Count == 0)
        {
            return text;
        }

        var many = folders.Count > 1 || folders[0].Contains('*', StringComparison.Ordinal);
        text = SetOption(text, index, [many ? "directories" : "directory"], many ? List(folders) : folders[0]);
        return SetOption(text, index, [many ? "directory" : "directories"], null);
    }

    /// <summary>Changes how often, and takes out what the new interval doesn't use.</summary>
    public static string SetInterval(string text, int index, string interval)
    {
        text = SetOption(text, index, ["schedule", "interval"], interval);
        if (interval != "weekly")
        {
            text = SetOption(text, index, ["schedule", "day"], null);
        }

        if (interval != "cron")
        {
            return SetOption(text, index, ["schedule", "cronjob"], null);
        }

        text = SetOption(text, index, ["schedule", "time"], null);
        return Parse(text).Updates[index].Schedule.Cron is null ? SetOption(text, index, ["schedule", "cronjob"], "0 9 * * 1") : text;
    }

    public static string SetGrouping(string text, int index, DependabotGrouping grouping)
    {
        var update = Parse(text).Updates[index];
        if (grouping == DependabotGrouping.Custom || grouping == update.Grouping)
        {
            return text;
        }

        // A group that is already there keeps its name: it is in the branch names of open pull requests.
        var name = update.Grouping is DependabotGrouping.Together or DependabotGrouping.MajorsApart ? update.Node["groups"]!.AsObject().First().Key : null;
        return SetOption(text, index, ["groups"], grouping == DependabotGrouping.Separate ? null : Groups(update.Ecosystem, grouping, name));
    }

    public static string SetSkipMajors(string text, int index, bool skip)
    {
        var update = Parse(text).Updates[index];
        return skip == update.SkipsMajors ? text
            : skip ? YamlPatch.Append(text, ["updates", index, "ignore"], DependabotUpdate.MajorRule())
            : RemoveIgnores(text, index, DependabotUpdate.IsMajorRule);
    }

    public static string SetIgnoredPackages(string text, int index, IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        text = RemoveIgnores(text, index, r => DependabotUpdate.IgnoredName(r) is { } n && !names.Contains(n, StringComparer.OrdinalIgnoreCase));
        var there = Parse(text).Updates[index].IgnoredPackages;
        return names.Where(n => !there.Contains(n, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Aggregate(text, (t, n) => YamlPatch.Append(t, ["updates", index, "ignore"], new JsonObject { ["dependency-name"] = n }));
    }

    public static string SetList(string text, int index, string option, IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return SetOption(text, index, [option], values.Count == 0 ? null : List(values));
    }

    /// <summary>Gives every other entry the schedule, pull requests, limit and waiting days of one.</summary>
    public static string CopyToAll(string text, int index)
    {
        var updates = Parse(text).Updates;
        var from = updates[index];
        foreach (var other in updates.Where(u => u.Index != index && u.MultiGroup is null))
        {
            text = SetOption(text, other.Index, ["schedule"], from.Node["schedule"]);
            text = SetOption(text, other.Index, ["open-pull-requests-limit"], from.Node["open-pull-requests-limit"]);
            text = SetOption(text, other.Index, ["cooldown", "default-days"], (from.Node["cooldown"] as JsonObject)?["default-days"]);
            text = other.Grouping == DependabotGrouping.Custom ? text : SetGrouping(text, other.Index, from.Grouping);
        }

        return text;
    }

    /// <summary>What would stop the file from doing what it says, one sentence each.</summary>
    public static IReadOnlyList<string> Problems(string text, DependabotFile file, string repository, IReadOnlyList<DependabotSource> sources)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Error is not null || string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var problems = new List<string>();
        if (file.Version != "2")
        {
            problems.Add("The file needs version: 2 at the top.");
        }

        if (file.Updates.Count == 0)
        {
            problems.Add("Nothing is ticked, so Dependabot has nothing to check.");
        }

        if (UnquotedTime().IsMatch(text))
        {
            problems.Add("Put the time in quotes (time: \"09:00\"): without them YAML can read it as a number.");
        }

        foreach (var update in file.Updates)
        {
            if (update.Ecosystem.Length == 0)
            {
                problems.Add($"Entry {update.Index + 1} has no package-ecosystem.");
                continue;
            }

            if (!s_titles.ContainsKey(update.Ecosystem) && !s_others.Contains(update.Ecosystem))
            {
                problems.Add($"\"{update.Ecosystem}\" isn't a package-ecosystem GitHub documents.");
            }

            if (update.Schedule.Problem is { } schedule)
            {
                problems.Add($"{update.Title}: {schedule}");
            }

            if (update.Directories.Count == 0)
            {
                problems.Add($"{update.Title}: it has no folder (directory: \"/\" is the root).");
            }

            foreach (var folder in update.Directories.Where(d => !d.Contains('*', StringComparison.Ordinal)))
            {
                var path = Path.Combine(repository, folder.Trim('/').Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(path))
                {
                    problems.Add($"{update.Title}: the folder {folder} doesn't exist.");
                }
                else if (update.Ecosystem == "nuget" && !Directory.EnumerateFiles(path).Any(f => IsSolution(Path.GetFileName(f)) || IsProject(Path.GetFileName(f))))
                {
                    var better = sources.FirstOrDefault(s => s.Ecosystem == "nuget");
                    problems.Add($"{update.Title}: {folder} has no solution or project right in it, so nothing is found from there."
                                 + (better is null ? string.Empty : $" Use {string.Join(", ", better.Directories)}."));
                }
                else if (update.Ecosystem == "dotnet-sdk" && !File.Exists(Path.Combine(path, "global.json")))
                {
                    problems.Add($"{update.Title}: {folder} has no global.json.");
                }
            }
        }

        foreach (var same in file.Updates.SelectMany(u => u.Directories.Select(d => (u.Title, Folder: d, Branch: u.TargetBranch))).GroupBy(k => k).Where(g => g.Count() > 1))
        {
            problems.Add($"{same.Key.Title} has {same.Key.Folder} more than once: GitHub refuses the file.");
        }

        return problems;
    }

    /// <summary>The https address of a GitHub repository from its git remote, or null when it is hosted elsewhere.</summary>
    public static string? GitHubUrl(string? remote)
    {
        var match = GitHubRemote().Match(remote?.Trim() ?? string.Empty);
        return match.Success ? $"https://github.com/{match.Groups[1].Value}" : null;
    }

    private static string RemoveIgnores(string text, int index, Func<JsonNode?, bool> remove)
    {
        var rules = Parse(text).Updates[index].Ignores.ToList();
        if (rules.Count > 0 && rules.All(remove))
        {
            return SetOption(text, index, ["ignore"], null);
        }

        for (var i = rules.Count - 1; i >= 0; i--)
        {
            if (remove(rules[i]))
            {
                text = YamlPatch.Set(text, ["updates", index, "ignore", i], null);
            }
        }

        return text;
    }

    private static JsonObject Groups(string ecosystem, DependabotGrouping grouping, string? name = null)
    {
        var group = new JsonObject { ["patterns"] = new JsonArray("*") };
        if (grouping == DependabotGrouping.MajorsApart)
        {
            group["update-types"] = new JsonArray("minor", "patch");
        }

        return new JsonObject { [name ?? "all-" + ecosystem] = group };
    }

    private static JsonArray List(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode)v)]);

    private static void SetFolders(JsonObject entry, IReadOnlyList<string> folders)
    {
        if (folders.Count == 1)
        {
            entry["directory"] = folders[0];
        }
        else
        {
            entry["directories"] = List(folders);
        }
    }

    private static string FolderOf(string repository, string file)
    {
        var folder = Path.GetRelativePath(repository, Path.GetDirectoryName(file)!).Replace('\\', '/');
        return folder == "." ? "/" : "/" + folder;
    }

    private static List<string> Submodules(string repository)
    {
        var path = Path.Combine(repository, ".gitmodules");
        return File.Exists(path) ? [.. SubmodulePath().Matches(File.ReadAllText(path)).Select(m => "/" + m.Groups[1].Value.Trim().Trim('/'))] : [];
    }

    private static bool IsSolution(string name) => Path.GetExtension(name).ToLowerInvariant() is ".sln" or ".slnx";

    private static bool IsProject(string name) => Path.GetExtension(name).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj" or ".proj";

    private static string? SourceOf(string name) => name.ToLowerInvariant() switch
    {
        "global.json" => "dotnet-sdk",
        "package.json" => "npm",
        "devcontainer.json" or ".devcontainer.json" => "devcontainers",
        var n when IsSolution(n) || IsProject(n) => "nuget",
        var n when n == "dockerfile" || n.StartsWith("dockerfile.", StringComparison.Ordinal) || n.EndsWith(".dockerfile", StringComparison.Ordinal) => "docker",
        var n when Path.GetExtension(n) is ".yml" or ".yaml" =>
            n.StartsWith("docker-compose", StringComparison.Ordinal) || n.StartsWith("compose.", StringComparison.Ordinal) ? "docker-compose" : "github-actions",
        _ => null,
    };

    [GeneratedRegex(@"^\s*path\s*=\s*(.+)$", RegexOptions.Multiline)]
    private static partial Regex SubmodulePath();

    [GeneratedRegex(@"^\s*time:\s*\d{1,2}:\d{2}\s*(#.*)?\r?$", RegexOptions.Multiline)]
    private static partial Regex UnquotedTime();

    [GeneratedRegex(@"^(?:https?://(?:[^@/]+@)?github\.com/|(?:ssh://)?git@(?:ssh\.)?github\.com(?::\d+)?[:/])([\w.-]+/[\w.-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubRemote();
}
