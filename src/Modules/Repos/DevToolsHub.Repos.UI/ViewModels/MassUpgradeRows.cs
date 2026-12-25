using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A .NET to go to.</summary>
/// <param name="Sdk">The SDK of it to build with, when one is installed.</param>
public sealed record UpgradeTargetChoice(string Framework, int Major, string? Sdk, string SupportText)
{
    public string Text => Sdk is null ? $"{Framework} (no SDK here)" : Framework;

    public string Tip => Sdk is null ? $"The .NET {Major} SDK isn't installed on this computer, so nothing could be built. {SupportText}" : $"With the SDK {Sdk}. {SupportText}";

    public override string ToString() => Text;
}

/// <summary>A branch name to upgrade wherever a repository has it.</summary>
public sealed partial class BranchChoiceViewModel(string name, int count, bool isPicked, Action<BranchChoiceViewModel> changed) : ObservableObject
{
    public string Name { get; } = name;

    public int Count { get; } = count;

    public string Tip => $"{SolutionRowViewModel.Plural(Count, "repository has", "repositories have")} a branch {Name}";

    [ObservableProperty]
    private bool _isPicked = isPicked;

    partial void OnIsPickedChanged(bool value) => changed(this);
}

/// <summary>One of the picked branches of a repository, and where its .NET is.</summary>
/// <param name="Blocked">Why it can't be upgraded, though it is behind.</param>
public sealed record BranchPill(string Name, BranchState? State, RemoteFrameworks? Frameworks, string? Blocked)
{
    public bool IsReady => State == BranchState.Behind && Blocked is null;

    public string Text => Name + State switch
    {
        null => " …",
        BranchState.Behind or BranchState.UpToDate => string.Create(CultureInfo.InvariantCulture, $" · {Frameworks!.Oldest}"),
        BranchState.OtherFramework => " · " + string.Join(", ", Frameworks!.Frameworks.Take(2)),
        BranchState.NoProjects => " · no .NET",
        _ => " · ?",
    };

    public string StateClass => IsReady ? "info" : State switch
    {
        BranchState.Behind or BranchState.Unknown => "warn",
        BranchState.UpToDate => "good",
        _ => string.Empty,
    };

    public string Tip => State switch
    {
        null => "GitHub is still being asked.",
        BranchState.Behind when Blocked is not null => $"Left out: {Blocked}.",
        BranchState.Behind => $"Its oldest project is on .NET {Frameworks!.Oldest}. In use: {string.Join(", ", Frameworks.Frameworks)}." + (Frameworks.HasTests ? string.Empty : " It has no test project."),
        BranchState.UpToDate => "It is there already.",
        BranchState.OtherFramework => ".NET Framework and .NET Standard projects aren't upgraded here. .NET Framework migration, in the Upgrade group, says what each one needs.",
        BranchState.NoProjects => "It has no .NET project.",
        _ => "The version of its projects couldn't be read: GitHub didn't give the files, or they take it from somewhere else.",
    };
}

/// <summary>A repository on GitHub with the picked branches it has.</summary>
public sealed partial class MassRepositoryRow : ObservableObject
{
    public const string Ready = "ready", Blocked = "blocked", Unknown = "unknown", Done = "done", Other = "other";

    private readonly Action<MassRepositoryRow> _changed;

    public MassRepositoryRow(RemoteRepository repository, IReadOnlyList<BranchPill> branches, bool isPicked, Action<MassRepositoryRow> changed)
    {
        ArgumentNullException.ThrowIfNull(repository);
        Name = repository.Name;
        Branches = branches;
        _changed = changed;
        Kind = branches.Any(b => b.IsReady) ? Ready
            : branches.Any(b => b.State == BranchState.Behind) ? Blocked
            : branches.Any(b => b.State is null or BranchState.Unknown) ? Unknown
            : branches.Any(b => b.State == BranchState.UpToDate) ? Done : Other;
        _isPicked = isPicked && CanPick;
    }

    public string Name { get; }

    public string Url => "https://github.com/" + Name;

    /// <summary>The oldest .NET of its branches, or null when none is known.</summary>
    internal int? Oldest => Branches.Min(b => b.Frameworks?.Oldest);

    internal static IComparable? SortKey(MassRepositoryRow row, string column) => column switch
    {
        "repository" => row.Name,
        "dotnet" => row.Oldest,
        _ => null,
    };

    public IReadOnlyList<BranchPill> Branches { get; }

    public string Kind { get; }

    public bool CanPick => Kind == Ready;

    [ObservableProperty]
    private bool _isPicked;

    partial void OnIsPickedChanged(bool value) => _changed(this);

    /// <summary>Only the build will say whether it still works.</summary>
    public bool HasNoTests => CanPick && !Branches.Any(b => b is { IsReady: true, Frameworks.HasTests: true });

    /// <summary>What keeps a branch out, when that isn't its version.</summary>
    public string Note => string.Join(" ", Branches.Where(b => b is { State: BranchState.Behind, Blocked: not null }).Select(b => b.Blocked).Distinct().Select(b => char.ToUpperInvariant(b![0]) + b[1..] + "."));

    public bool HasNote => Note.Length > 0;
}

/// <summary>A branch in the list of an upgrade that is running.</summary>
public sealed partial class UpgradeJobRow(UpgradeJob job) : ObservableObject
{
    public UpgradeJob Job { get; } = job;

    public string Repository => Job.Repository;

    /// <summary>The first of its repository in the list: only that one says the name.</summary>
    public bool IsFirst { get; init; }

    public string BranchText => $"{Job.Branch} ← {Job.NewBranch}";

    public string Message => Job.Message;

    public bool HasMessage => Message.Length > 0;

    public bool IsFailed => Job.State == UpgradeJobState.Failed;

    public string StateText => Job.State switch
    {
        UpgradeJobState.Working => "working",
        UpgradeJobState.Failed => "needs you",
        UpgradeJobState.PullRequest => string.Create(CultureInfo.InvariantCulture, $"PR #{Job.PullRequestNumber}"),
        UpgradeJobState.NothingToDo => "nothing to do",
        UpgradeJobState.Skipped => "left out",
        _ => "waiting",
    };

    public string StateClass => Job.State switch
    {
        UpgradeJobState.Working => "info",
        UpgradeJobState.Failed => "bad",
        UpgradeJobState.PullRequest => Job.HasTests ? "good" : "warn",
        _ => string.Empty,
    };

    public void Refresh() => OnPropertyChanged(string.Empty);
}
