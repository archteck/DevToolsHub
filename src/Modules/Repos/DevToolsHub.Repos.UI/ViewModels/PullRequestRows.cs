using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>A line of the list: a pull request, or the title of an update that several repositories get.</summary>
public abstract partial class PullRequestLine : ObservableObject;

/// <summary>One pull request.</summary>
public sealed partial class PullRequestRow(PullRequest pr, string age, bool isRead, bool isChanged, Action picked) : PullRequestLine
{
    public PullRequest PullRequest { get; } = pr;

    [ObservableProperty]
    private bool _isPicked;

    /// <summary>Every file of this commit was on screen.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanPick), nameof(PickTip), nameof(ReadText), nameof(IsNew), nameof(IsUnreadUpgrade))]
    private bool _isRead = isRead;

    /// <summary>It was read before, and new commits came.</summary>
    public bool IsChanged { get; } = isChanged;

    /// <summary>Under the title of its update, where the repository is what tells it apart.</summary>
    public bool IsInGroup { get; init; }

    /// <summary>In the list of Dependabot, where the repository says more than "Bump the all group with 12 updates".</summary>
    public bool IsByRepository { get; init; }

    public string Title => IsInGroup || IsByRepository ? PullRequest.Repository : PullRequest.Title;

    public string Info => IsInGroup ? $"#{PullRequest.Number} · into {PullRequest.BaseBranch}"
        : IsByRepository ? $"#{PullRequest.Number} · {(HasPackages ? PackagesText : PullRequest.Title)}"
        : $"{PullRequest.Repository} #{PullRequest.Number} · {PullRequest.Author}";

    public string Tip => $"{PullRequest.Title}\n{PullRequest.HeadBranch} into {PullRequest.BaseBranch}" + (HasPackages ? "\n\n" + PackagesTip : string.Empty);

    /// <summary>All that it updates, the major ones first.</summary>
    public string PackagesText => PullRequest.Update is { } update ? string.Join(", ", update.Packages) : string.Empty;

    public bool HasPackages => PackagesText.Length > 0;

    public string PackagesTip => PullRequest.Update is { } update ? string.Join('\n', update.Packages.Select(p => p.Size == UpdateSize.Major ? p + "  (major)" : p.ToString())) : string.Empty;

    public string Age { get; } = age;

    public string FilesText => SolutionRowViewModel.Plural(PullRequest.ChangedFiles, "file");

    public string LinesText => $"+{PullRequest.Added:N0} −{PullRequest.Removed:N0}";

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

    public string ChecksText => string.Join(" · ", new[] { Count(r => r.IsPassed, "✓"), Count(r => r.IsFailed, "✗"), Count(r => r.IsRunning, "running"), Count(r => !r.HasChecks, "no checks") }.OfType<string>());

    public bool HasFailed => Rows.Any(r => r.IsFailed);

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

/// <summary>A file of the selected pull request.</summary>
public sealed partial class PullRequestFileRow(PullRequestFile file, bool isRead) : ObservableObject
{
    public PullRequestFile File { get; } = file;

    public ChangedFileRowViewModel Change { get; } = new(file.File);

    [ObservableProperty]
    private bool _isRead = isRead;
}
