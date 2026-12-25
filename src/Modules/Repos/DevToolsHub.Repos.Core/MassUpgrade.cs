using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevToolsHub.Repos.Core;

public enum UpgradeJobState
{
    Waiting,
    Working,

    /// <summary>Something went wrong and the user has to look: nothing of it is on GitHub, unless it says so.</summary>
    Failed,
    PullRequest,

    /// <summary>The branch had nothing left to change.</summary>
    NothingToDo,
    Skipped,
}

/// <summary>A value the upgrade changed, for the text of the pull request.</summary>
public sealed record UpgradeLine(string What, string From, string To, int Files);

/// <summary>Something to look at by hand, for the text of the pull request.</summary>
public sealed record UpgradeNoteLine(string Title, string Advice, string? Url);

/// <summary>One branch of one repository, and how far its upgrade got: enough to go on after the app was closed.</summary>
public sealed class UpgradeJob
{
    public string Repository { get; set; } = string.Empty;

    /// <summary>The branch to upgrade, which the pull request goes into.</summary>
    public string Branch { get; set; } = string.Empty;

    /// <summary>The branch with the changes: ABC-123/master.</summary>
    public string NewBranch { get; set; } = string.Empty;

    /// <summary>Its files, from the folder of the upgrade.</summary>
    public string Folder { get; set; } = string.Empty;

    public UpgradeJobState State { get; set; }

    /// <summary>What happened, in a line. Never what the tests wrote.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>The commit of <see cref="Branch"/> it started from.</summary>
    public string? BaseCommit { get; set; }

    /// <summary>The folder has the files of the branch.</summary>
    public bool IsPrepared { get; set; }

    /// <summary>The app was changing the files: when this is still true at the start, it was interrupted.</summary>
    public bool IsWriting { get; set; }

    /// <summary>There were changes or commits of the user before the app made its own, or instead of them.</summary>
    public bool HasEarlierEdits { get; set; }

    /// <summary>The commit with what the app changed. What comes after it are the user's corrections.</summary>
    public string? UpgradeCommit { get; set; }

    /// <summary>The commit that built and passed its tests.</summary>
    public string? CheckedCommit { get; set; }

    /// <summary>The commit that was sent to GitHub, noted before it is sent.</summary>
    public string? PushedCommit { get; set; }

    public bool HasTests { get; set; }

    /// <summary>"312 tests passed.", or that there are none.</summary>
    public string TestsText { get; set; } = string.Empty;

    public string? PullRequestUrl { get; set; }

    public int PullRequestNumber { get; set; }

    public List<UpgradeLine> Lines { get; set; } = [];

    /// <summary>Packages of .NET without a version for the target in the feeds.</summary>
    public List<string> LeftPackages { get; set; } = [];

    public List<UpgradeNoteLine> Notes { get; set; } = [];

    /// <summary>New files that a build left behind, with a stamp of each: they aren't the user's.</summary>
    public Dictionary<string, string> Leftovers { get; set; } = [];

    /// <summary>Files that git ignores and that weren't there when the last build ended: the user's, and in no pull request.</summary>
    public HashSet<string> IgnoredFiles { get; set; } = [];

    /// <summary>The ignored files that a build left behind, with a stamp of each.</summary>
    public Dictionary<string, string> IgnoredLeftovers { get; set; } = [];

    [JsonIgnore]
    public bool IsOver => State is UpgradeJobState.PullRequest or UpgradeJobState.NothingToDo or UpgradeJobState.Skipped;

    /// <summary>The user fixed something in it, in commits of its own.</summary>
    [JsonIgnore]
    public bool HasFix => UpgradeCommit is not null && CheckedCommit is not null && CheckedCommit != UpgradeCommit;
}

/// <summary>An upgrade of many repositories: what was asked, the versions every branch gets, and where each one is.</summary>
public sealed class MassUpgrade
{
    public const string FileName = "devtoolshub-upgrade.json";

    /// <summary>The major version of .NET to go to.</summary>
    public int Target { get; set; }

    public string Prefix { get; set; } = string.Empty;

    public string SdkVersion { get; set; } = string.Empty;

    public bool KeepOlderFrameworks { get; set; } = true;

    /// <summary>With false, the first error stops everything until the user decides.</summary>
    public bool GoesOnAfterErrors { get; set; }

    /// <summary>Stops once when the first repository ends, to look at its pull requests.</summary>
    public bool StopsAfterFirst { get; set; }

    /// <summary>
    /// The version each package got the first time it was looked up. All the branches get the same: with different ones,
    /// taking qa to prod afterwards would be a conflict.
    /// </summary>
    public Dictionary<string, string> Packages { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Packages the feeds had nothing newer of, by repository ("shop/orders System.CodeDom"): they stay, in every branch of it.</summary>
    public HashSet<string> LeftPackages { get; set; } = [];

    public List<UpgradeJob> Jobs { get; set; } = [];

    /// <summary>The folder it works in, with nothing else inside.</summary>
    [JsonIgnore]
    public string Root { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsOver => Jobs.TrueForAll(j => j.IsOver);

    public static string NewBranchName(string prefix, string branch) => $"{prefix.Trim().Trim('/')}/{branch}";

    /// <summary>Null when the prefix makes names that git takes.</summary>
    public static string? WhyNotPrefix(string? prefix)
    {
        var text = prefix?.Trim().TrimEnd('/') ?? string.Empty;
        if (text.Length == 0)
        {
            return "Write a prefix, such as ABC-123 or fix.";
        }

        // The rules of git check-ref-format.
        return text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || "~^:?*[\\\"".Contains(c, StringComparison.Ordinal)) || text.Contains("..", StringComparison.Ordinal) || text.Contains("@{", StringComparison.Ordinal)
            || text.Contains("//", StringComparison.Ordinal) || text.StartsWith('-') || text.Split('/').Any(p => p.StartsWith('.') || p.EndsWith('.') || p.EndsWith(".lock", StringComparison.OrdinalIgnoreCase))
            || text[0] == '/' ? "git doesn't take this as part of a branch name." : null;
    }

    /// <summary>Why a repository with these branches can't get the new one, or null when it can.</summary>
    public static string? WhyNotBranch(string newBranch, IEnumerable<string> branches)
    {
        ArgumentNullException.ThrowIfNull(newBranch);
        ArgumentNullException.ThrowIfNull(branches);
        foreach (var branch in branches)
        {
            // Windows and macOS keep the branches of a clone as files, where the case makes no difference.
            if (branch.Equals(newBranch, StringComparison.OrdinalIgnoreCase))
            {
                return $"it already has a branch {branch}";
            }

            if (newBranch.StartsWith(branch + "/", StringComparison.OrdinalIgnoreCase) || branch.StartsWith(newBranch + "/", StringComparison.OrdinalIgnoreCase))
            {
                return $"it has a branch {branch}, and git doesn't allow {newBranch} next to it";
            }
        }

        return null;
    }

    /// <summary>Starts an upgrade in a new folder inside <paramref name="workFolder"/>.</summary>
    /// <param name="branches">In the order to do them: the ones of a repository one after the other.</param>
    public static MassUpgrade Create(string workFolder, int target, string prefix, string sdkVersion, IEnumerable<(string Repository, string Branch)> branches)
    {
        ArgumentNullException.ThrowIfNull(branches);
        ArgumentNullException.ThrowIfNull(prefix);

        // Short, for the paths Windows has trouble with.
        var name = $"net{target}-{Safe(prefix.Trim().Trim('/'))}";
        var root = Path.Combine(Path.GetFullPath(workFolder), name);
        for (var i = 2; Directory.Exists(root) || File.Exists(root); i++)
        {
            root = Path.Combine(Path.GetFullPath(workFolder), $"{name}-{i}");
        }

        var upgrade = new MassUpgrade { Target = target, Prefix = prefix.Trim().Trim('/'), SdkVersion = sdkVersion, Root = root };
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (repository, branch) in branches)
        {
            var folder = $"{RepositoryFolder(repository)}/{Safe(branch)}";
            for (var i = 2; !taken.Add(folder); i++)
            {
                folder = $"{RepositoryFolder(repository)}/{Safe(branch)}-{i}";
            }

            upgrade.Jobs.Add(new UpgradeJob { Repository = repository, Branch = branch, NewBranch = NewBranchName(prefix, branch), Folder = folder });
        }

        return upgrade;
    }

    internal static string RepositoryFolder(string repository) => Safe(repository.Replace('/', '.'));

    /// <summary>A folder name every system takes.</summary>
    private static string Safe(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            text.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-');
        }

        // ".git" is where the clone is, and Windows drops a dot at the end.
        return text.ToString().Trim('.') is { Length: > 0 } safe ? safe : "branch";
    }

    public string FolderOf(UpgradeJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Path.GetFullPath(Path.Combine(Root, job.Folder));
    }

    /// <summary>The clone that the folders of a repository's branches share.</summary>
    internal string CloneOf(UpgradeJob job) => Path.GetFullPath(Path.Combine(Root, RepositoryFolder(job.Repository), ".clone"));

    /// <summary>Held to change the packages and to write the file: the user decides about a branch while another is being built.</summary>
    internal Lock Gate { get; } = new();

    public void Save()
    {
        lock (Gate)
        {
            Write();
        }
    }

    private void Write()
    {
        Directory.CreateDirectory(Root);
        var path = Path.Combine(Root, FileName);
        // Written aside and moved, so that a crash halfway leaves the one from before.
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(this, MassUpgradeJsonContext.Default.MassUpgrade));
        File.Move(path + ".new", path, overwrite: true);
    }

    /// <summary>The upgrades in a work folder with something left to do.</summary>
    public static IReadOnlyList<MassUpgrade> Unfinished(string? workFolder)
    {
        try
        {
            return Directory.Exists(workFolder) ? [.. Directory.EnumerateDirectories(workFolder, "net*-*").Order(StringComparer.OrdinalIgnoreCase).Select(Load).OfType<MassUpgrade>().Where(u => !u.IsOver)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Files over the work folder that .NET would apply to the builds of every repository that doesn't have its own.</summary>
    public static IReadOnlyList<string> FilesAbove(string workFolder)
    {
        string[] names = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json"];
        var found = new List<string>();
        for (var folder = new DirectoryInfo(Path.GetFullPath(workFolder)); folder is not null; folder = folder.Parent)
        {
            found.AddRange(names.Select(n => Path.Combine(folder.FullName, n)).Where(File.Exists));
        }

        return found;
    }

    /// <summary>The upgrade of a folder, or null when there is none that can be read.</summary>
    public static MassUpgrade? Load(string? root)
    {
        if (root is null || !File.Exists(Path.Combine(root, FileName)))
        {
            return null;
        }

        try
        {
            if (JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(root, FileName)), MassUpgradeJsonContext.Default.MassUpgrade) is not { Target: >= 5 } upgrade)
            {
                return null;
            }

            upgrade.Root = Path.GetFullPath(root);
            upgrade.Packages = new(upgrade.Packages, StringComparer.OrdinalIgnoreCase);
            // A folder outside it isn't one the app made: nobody should be able to have it deleted.
            if (!upgrade.Jobs.TrueForAll(j => PullRequestReader.IsRepositoryName(j.Repository) && Path.GetDirectoryName(upgrade.FolderOf(j)) == Path.GetDirectoryName(upgrade.CloneOf(j))
                && Path.GetDirectoryName(Path.GetDirectoryName(upgrade.CloneOf(j))) == Path.TrimEndingDirectorySeparator(upgrade.Root)))
            {
                return null;
            }

            foreach (var job in upgrade.Jobs.Where(j => j.State == UpgradeJobState.Working))
            {
                job.State = UpgradeJobState.Waiting;
            }

            return upgrade;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The title of the pull request of a branch, and of its commit.</summary>
    [JsonIgnore]
    public string Title => $"Upgrade to .NET {Target}";

    /// <summary>The message of the commit with what the app changed. By its mark, Pull requests tells the ones that only have that from the others.</summary>
    internal string CommitMessage => $"{Title}\n\n{DotnetUpgradeMark.Line($"net{Target}.0")}";

    /// <summary>Without the mark: with changes of the user in the same commit, somebody has to read it.</summary>
    internal string CommitMessageWithEdits => Title;

    /// <summary>What the pull request says: only what changed in the code and how it was checked.</summary>
    public string Body(UpgradeJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        const int MostText = 20_000;
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Moves `{job.Branch}` to .NET {Target}.\n{(job.Lines.Count > 0 ? "\n| What | From | To | Files |\n|---|---|---|---|\n" : string.Empty)}");
        foreach (var line in job.Lines)
        {
            text.Append(CultureInfo.InvariantCulture, $"| {line.What} | {line.From} | {line.To} | {line.Files} |\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"\n**Checked:** it builds in Release. {(job.HasTests ? job.TestsText : "This repository has no tests that ran, so nothing else was checked.")}\n");
        if (job is { HasFix: true, HasEarlierEdits: false })
        {
            text.Append("\nThe commits after the first one fix what the new version broke.\n");
        }

        if (job.HasEarlierEdits)
        {
            text.Append(CultureInfo.InvariantCulture, $"\nIt {(job.Lines.Count > 0 ? "also has" : "only has")} changes made by hand.\n");
        }

        if (job.LeftPackages.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n**Left as they were**, without a {Target}.x in the package sources: {string.Join(", ", job.LeftPackages.Select(p => $"`{p}`"))}.\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"\n**Before the merge**\n\n- [ ] The build agents have the .NET {Target} SDK, and the machines where it runs have the .NET {Target} runtime.\n");
        foreach (var note in job.Notes)
        {
            var line = $"- [ ] **{note.Title}**. {note.Advice}{(note.Url is null ? string.Empty : $" [Docs]({note.Url})")}\n";
            if (text.Length + line.Length > MostText)
            {
                break;
            }

            text.Append(line);
        }

        return text.ToString();
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(MassUpgrade))]
internal sealed partial class MassUpgradeJsonContext : JsonSerializerContext;
