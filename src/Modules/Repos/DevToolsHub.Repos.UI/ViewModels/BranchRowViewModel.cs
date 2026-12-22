using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>One branch of the selected repository.</summary>
public sealed class BranchRowViewModel(GitBranch branch, GitStatus? status, string? defaultBranch, string lastCommitText)
{
    public GitBranch Branch { get; } = branch;

    public string Name => Branch.Name;

    public bool IsCurrent => Branch.IsCurrent;

    public bool IsDefault => Branch.IsDefault;

    public bool IsMerged => Branch.IsMerged;

    public string MergedTip => $"Everything in it is already in {defaultBranch}";

    public string UpstreamText => Branch switch
    {
        { IsRemote: true } => $"on {Branch.Remote}, no local branch",
        { UpstreamGone: true } => $"{Branch.Upstream} was deleted",
        { Upstream: null } => "never pushed, or no upstream",
        _ => Branch.Upstream!,
    };

    public bool IsBehind => Branch.Behind > 0;

    public string AheadBehindText => Branch switch
    {
        { IsRemote: true } or { Upstream: null } => string.Empty,
        { UpstreamGone: true } => "gone",
        { Ahead: 0, Behind: 0 } => "up to date",
        _ => string.Join("  ", new[] { Branch.Behind > 0 ? $"↓{Branch.Behind}" : null, Branch.Ahead > 0 ? $"↑{Branch.Ahead}" : null }.OfType<string>()),
    };

    public string Subject => Branch.Subject;

    public string CommitText { get; } = string.Join(" · ", new[] { lastCommitText, branch.Author, branch.Hash }.Where(t => t.Length > 0));

    public bool CanSwitch { get; } = GitRepositories.WhyNotSwitch(branch, status) is null;

    public string SwitchText => Branch.IsRemote ? "Check out" : "Switch";

    public string SwitchTip { get; } = GitRepositories.WhyNotSwitch(branch, status)
        ?? (branch.IsRemote ? $"Make a local {branch.LocalName} that follows {branch.Name}, and switch to it" : "git switch " + branch.Name);

    public bool CanDelete => GitRepositories.WhyNotDelete(Branch) is null;
}
