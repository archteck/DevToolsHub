using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A line of the list: a pull request, or the title of an update that several repositories get.</summary>
public abstract partial class PullRequestLine : ObservableObject;

/// <summary>One pull request.</summary>
public sealed partial class PullRequestRow(PullRequest pr, string age, bool isRead, bool isChanged, Action picked) : PullRequestLine
{
    internal const string ByTitle = "title", ByRepository = "repository", ByChecks = "checks", ByReview = "review", BySize = "size", ByDate = "opened", ByUpdate = "update";

    public PullRequest PullRequest { get; } = pr;

    [ObservableProperty]
    private bool _isPicked;

    /// <summary>Every file of this commit was on screen.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanPick), nameof(PickTip), nameof(ReadText), nameof(IsNew), nameof(IsUnreadUpgrade), nameof(IsToRead), nameof(IsToCheck), nameof(IsNeutral), nameof(IsFine))]
    private bool _isRead = isRead;

    /// <summary>It was read before, and new commits came.</summary>
    public bool IsChanged { get; } = isChanged;

    /// <summary>Under the title of its update, where the repository is what tells it apart.</summary>
    public bool IsInGroup { get; init; }

    /// <summary>In the list of Dependabot, where the repository says more than "Bump the all group with 12 updates".</summary>
    public bool IsByRepository { get; init; }

    public bool IsTitleRepository => IsInGroup || IsByRepository;

    public string Title => IsTitleRepository ? PullRequest.Repository : PullRequest.Title;

    /// <summary>Under the title: the repository and who opened it, each in its colour, when the title doesn't say them.</summary>
    public string RepositoryText => IsTitleRepository ? string.Empty : PullRequest.Repository + " ";

    public string NumberText => $"#{PullRequest.Number} · ";

    public string AuthorText => IsTitleRepository ? string.Empty : PullRequest.Author;

    public string RestText => IsInGroup ? "into " + PullRequest.BaseBranch : IsByRepository ? HasPackages ? PackagesText : PullRequest.Title : string.Empty;

    public string Tip => $"{PullRequest.Title}\n{PullRequest.HeadBranch} into {PullRequest.BaseBranch}" + (HasPackages ? "\n\n" + PackagesTip : string.Empty);

    /// <summary>All that it updates, the major ones first.</summary>
    public string PackagesText => PullRequest.Update is { } update ? string.Join(", ", update.Packages) : string.Empty;

    public bool HasPackages => PackagesText.Length > 0;

    public string PackagesTip => PullRequest.Update is { } update ? string.Join('\n', update.Packages.Select(p => p.Size == UpdateSize.Major ? p + "  (major)" : p.ToString())) : string.Empty;

    public string Age { get; } = age;

    public string OpenedTip => "Opened on " + PullRequest.CreatedAt.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);

    public string FilesText => SolutionRowViewModel.Plural(PullRequest.ChangedFiles, "file");

    public string AddedText => $"+{PullRequest.Added:N0}";

    public string RemovedText => $" −{PullRequest.Removed:N0}";

    public string ChecksText => PullRequest.Checks switch
    {
        PullRequestChecks.Passed => "✓ passed",
        PullRequestChecks.Failed => "✗ failed",
        PullRequestChecks.Running => "running",
        _ => "no checks",
    };

    public string ChecksTip => PullRequest.Checks == PullRequestChecks.None ? "Nothing reports to GitHub how this pull request builds"
        : (PullRequest.ChecksText.Length > 0 ? PullRequest.ChecksText + "\n" : string.Empty) + "Click to open it where it ran";

    public bool HasChecks => PullRequest.Checks != PullRequestChecks.None;

    public bool IsPassed => PullRequest.Checks == PullRequestChecks.Passed;

    public bool IsFailed => PullRequest.Checks == PullRequestChecks.Failed;

    public bool IsRunning => PullRequest.Checks == PullRequestChecks.Running;

    public string ReviewText => PullRequest switch
    {
        { IsApprovedByMe: true } => "you approved",
        { ReviewDecision: "CHANGES_REQUESTED" } => "changes asked",
        { ReviewDecision: "APPROVED" } => "approved",
        { ReviewDecision: "REVIEW_REQUIRED" } => "needs a review",
        { ApprovedBy.Count: > 0 } => "approved",
        _ => "no review",
    };

    public string ReviewTip => PullRequest.ApprovedBy.Count > 0 ? "Approved by " + string.Join(", ", PullRequest.ApprovedBy) : "Nobody approved it yet";

    public bool IsApproved => PullRequest.ReviewDecision != "CHANGES_REQUESTED" && (PullRequest.IsApprovedByMe || PullRequest.ReviewDecision == "APPROVED" || (PullRequest.ReviewDecision is null && PullRequest.ApprovedBy.Count > 0));

    public bool IsRefused => PullRequest.ReviewDecision == "CHANGES_REQUESTED";

    /// <summary>What keeps it from being merged, whatever the user does here.</summary>
    public string? Problem { get; } = PullRequestRules.WhyNotMerge(pr);

    public bool HasProblem => Problem is not null;

    public string ReadText => PullRequest.Update is { } update ? SizeOf(update) : IsRead ? "read" : PullRequest.UpgradesTo is { } target ? target + " · not read" : IsChanged ? "new commits" : "not read";

    public bool IsNew => NeedsReading && IsChanged;

    /// <summary>It waits for somebody to read it, for the first time.</summary>
    public bool IsToRead => PullRequest.Update is null && !IsRead && !IsNew;

    public bool IsMinor => PullRequest.Update is { Size: UpdateSize.Minor };

    /// <summary>Wants more care than the others: a major version, or commits that came after it was read.</summary>
    public bool IsToCheck => IsMajor || IsNew;

    public bool IsNeutral => IsMinor || IsToRead;

    /// <summary>Read, or an update that fixes and doesn't add.</summary>
    public bool IsFine => PullRequest.Update is { } update ? update.Size == UpdateSize.Patch : IsRead;

    /// <summary>The rules of the repository want a review that isn't there.</summary>
    public bool IsWaitingForReview => PullRequest is { ReviewDecision: "REVIEW_REQUIRED", IsApprovedByMe: false };

    /// <summary>What it has in a column, what needs somebody first.</summary>
    internal static IComparable? SortKey(PullRequestRow row, string column) => column switch
    {
        ByTitle => row.PullRequest.Title,
        ByRepository => row.PullRequest.Repository,
        ByChecks => row.PullRequest.Checks switch { PullRequestChecks.Failed => 0, PullRequestChecks.Running => 1, PullRequestChecks.None => 2, _ => 3 },
        ByReview => row.IsRefused ? 0 : row.IsWaitingForReview ? 1 : row.IsApproved ? 3 : 2,
        BySize => row.PullRequest.Added + row.PullRequest.Removed,
        ByDate => row.PullRequest.CreatedAt,
        ByUpdate => row.IsToCheck ? 0 : row.IsToRead ? 1 : row.IsMinor ? 2 : row.IsFine ? 4 : 3,
        _ => null,
    };

    public bool IsMajor => PullRequest.Update is { Size: UpdateSize.Major };

    /// <summary>Not for what Dependabot or a .NET upgrade of the app did alone.</summary>
    private bool NeedsReading => PullRequest is { Update: null, UpgradesTo: null } && !IsRead;

    public bool IsUnreadUpgrade => PullRequest.UpgradesTo is not null && !IsRead;

    public string? WhyNotPick => PullRequestRules.WhyNotApprove(PullRequest) is { } reason && (HasProblem || !PullRequest.IsMine) ? Capital(reason) + "."
        : NeedsReading ? "Look at its files first: select it and go through them below."
        : null;

    public bool CanPick => WhyNotPick is null;

    public string PickTip => WhyNotPick ?? (IsUnreadUpgrade ? $"A .NET upgrade made with this app, by {PullRequest.Author}. " : string.Empty) + "Pick it, to approve or merge it with others";

    partial void OnIsPickedChanged(bool value) => picked();

    public bool Matches(string text) =>
        text.Length == 0 || PullRequest.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || PullRequest.Repository.Contains(text, StringComparison.OrdinalIgnoreCase)
        || PullRequest.Author.Contains(text, StringComparison.OrdinalIgnoreCase) || PullRequest.HeadBranch.Contains(text, StringComparison.OrdinalIgnoreCase)
        || PackagesText.Contains(text, StringComparison.OrdinalIgnoreCase);

    internal static string SizeOf(PackageUpdate update) => update.Packages.Count > 1 && update.Majors > 0 ? $"{update.Majors} major of {update.Packages.Count}"
        : update.Size switch
        {
            UpdateSize.Major => "major",
            UpdateSize.Minor => "minor",
            UpdateSize.Patch => "patch",
            _ => "size not known",
        } + (update.Packages.Count > 1 ? $" · {update.Packages.Count} packages" : string.Empty);

    internal static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}

/// <summary>The same update of a package, in every repository that Dependabot opened it in.</summary>
public sealed partial class PullRequestGroup(string title, IReadOnlyList<PullRequestRow> rows, Action<PullRequestGroup> folded) : PullRequestLine
{
    private bool _isSpreading;

    public string Title { get; } = title;

    public IReadOnlyList<PullRequestRow> Rows { get; } = rows;

    [ObservableProperty]
    private bool _isExpanded;

    public string CountText => SolutionRowViewModel.Plural(Rows.Count, "pull request");

    public string SizeText => Rows[0].ReadText;

    public bool IsMajor => Rows[0].IsMajor;

    public bool IsMinor => Rows[0].IsMinor;

    public bool IsFine => Rows[0].IsFine;

    public string ChecksText => string.Join(" · ", new[] { Count(r => r.IsPassed, "✓"), Count(r => r.IsFailed, "✗"), Count(r => r.IsRunning, "running"), Count(r => !r.HasChecks, "no checks") }.OfType<string>());

    public bool HasFailed => Rows.Any(r => r.IsFailed);

    public bool HasPassed => Rows.All(r => r.IsPassed);

    public bool IsRunning => !HasFailed && Rows.Any(r => r.IsRunning);

    public string ProblemText => Rows.Count(r => r.HasProblem) is > 0 and var n ? $"{n} can't be merged now" : string.Empty;

    public bool CanPick => Rows.Any(r => r.CanPick);

    /// <summary>Null when only some are.</summary>
    public bool? IsPicked
    {
        get => Rows.All(r => r.IsPicked || !r.CanPick) && CanPick ? true : Rows.Any(r => r.IsPicked) ? null : false;
        set
        {
            _isSpreading = true;
            foreach (var row in Rows.Where(r => r.CanPick))
            {
                row.IsPicked = value == true;
            }

            _isSpreading = false;
            PicksChanged();
        }
    }

    public void PicksChanged()
    {
        if (!_isSpreading)
        {
            OnPropertyChanged(nameof(IsPicked));
        }
    }

    partial void OnIsExpandedChanged(bool value) => folded(this);

    private string? Count(Func<PullRequestRow, bool> which, string what) => Rows.Count(which) is > 0 and var n ? $"{n} {what}" : null;
}

/// <summary>A line of the tree of files: a file, or a folder.</summary>
public abstract class PullRequestTreeLine(string name, int depth) : ObservableObject
{
    private const double Step = 14;

    public string Name { get; } = name;

    public int Depth { get; } = depth;

    public double Indent => Depth * Step;
}

/// <summary>A folder of the selected pull request, with everything below it.</summary>
public sealed partial class PullRequestFolderRow(string path, string name, int depth, IReadOnlyList<PullRequestFileRow> files, Action folded) : PullRequestTreeLine(name, depth)
{
    public string Path { get; } = path;

    [ObservableProperty]
    private bool _isExpanded = true;

    public bool IsRead => files.All(f => f.IsRead);

    public string CountText => $"{files.Count(f => f.IsRead)}/{files.Count}";

    public string Tip => $"{Path}\n{files.Count(f => f.IsRead)} of {SolutionRowViewModel.Plural(files.Count, "file")} read";

    public void ReadChanged()
    {
        OnPropertyChanged(nameof(IsRead));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Tip));
    }

    partial void OnIsExpandedChanged(bool value) => folded();
}

/// <summary>A file of the selected pull request.</summary>
public sealed partial class PullRequestFileRow(PullRequestFile file, string name, int depth, bool isRead) : PullRequestTreeLine(name, depth)
{
    public PullRequestFile File { get; } = file;

    public ChangedFileRowViewModel Change { get; } = new(file.File);

    public string Tip => $"{Change.PathText}\n{PullRequestRow.Capital(Change.ChangeText)}";

    [ObservableProperty]
    private bool _isRead = isRead;
}
