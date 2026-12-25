namespace DevToolsHub.Repos.Core;

/// <summary>What the user confirmed.</summary>
/// <param name="Approve">As a review of the user's; the ones already approved aren't approved twice.</param>
/// <param name="Merge">False only approves, to merge later.</param>
/// <param name="Method">Where a repository doesn't allow it, one that it does.</param>
/// <param name="DeleteBranch">On GitHub, once merged. Local branches aren't touched.</param>
public sealed record MergePlan(bool Approve, bool Merge, MergeMethod Method, bool DeleteBranch);

public enum PullRequestOutcome
{
    Merged,
    Approved,

    /// <summary>The user did their part, and the repository asks for a review by someone else before the merge.</summary>
    Waiting,

    /// <summary>Left as it was, or approved and not merged: the text says which.</summary>
    Skipped,

    /// <summary>The run ended before its turn.</summary>
    NotDone,
}

public sealed record PullRequestResult(PullRequest PullRequest, PullRequestOutcome Outcome, string Text);

/// <summary>
/// Approves and merges pull requests one at a time. One that fails doesn't stop the others; what would stop them all does (no
/// login, no network). Each is read again just before, and nothing goes through that isn't as the user saw it.
/// </summary>
public sealed class PullRequestMerger(PullRequestClient client, Func<TimeSpan, CancellationToken, Task>? wait = null)
{
    // GitHub asks for a second between changes, and allows 80 a minute.
    private static readonly TimeSpan s_pause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_settle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan s_slowDown = TimeSpan.FromSeconds(65);
    private const int MaxReads = 5;
    private const int MaxReadsAfterApproval = 3;

    private readonly Func<TimeSpan, CancellationToken, Task> _wait = wait ?? Task.Delay;

    /// <summary>
    /// The first of each repository, then the second of each...: GitHub needs a moment after a merge to work out the other
    /// pull requests of the same repository.
    /// </summary>
    public static IReadOnlyList<PullRequest> Order(IEnumerable<PullRequest> items) =>
        [.. items.GroupBy(p => p.Repository, StringComparer.OrdinalIgnoreCase).SelectMany(g => g.OrderBy(p => p.Number).Select((p, i) => (p, i))).OrderBy(x => x.i).Select(x => x.p)];

    /// <summary>Cancelling stops after the pull request in progress.</summary>
    public async Task<IReadOnlyList<PullRequestResult>> RunAsync(IEnumerable<PullRequest> items, MergePlan plan, Action<PullRequestResult>? done = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var results = new List<PullRequestResult>();
        string? stopped = null;
        foreach (var item in Order(items))
        {
            stopped ??= cancellationToken.IsCancellationRequested ? "stopped before its turn" : null;
            PullRequestResult result;
            if (stopped is not null)
            {
                result = new(item, PullRequestOutcome.NotDone, stopped);
            }
            else
            {
                (result, var problem) = await OneAsync(item, plan).ConfigureAwait(false);
                if (problem is { StopsEverything: true })
                {
                    stopped = "not tried: " + problem.Message;
                }
            }

            results.Add(result);
            done?.Invoke(result);
        }

        return results;
    }

    private async Task<(PullRequestResult Result, GitHubProblem? Problem)> OneAsync(PullRequest seen, MergePlan plan)
    {
        var (now, problem) = await PatientlyAsync(() => client.ReadAsync(seen), r => r.Problem).ConfigureAwait(false);
        if (now is null)
        {
            return Skip(problem!.Message, problem);
        }

        if (now.HeadCommit != seen.HeadCommit)
        {
            return Skip("new commits arrived after you saw it");
        }

        if (now.BaseBranch != seen.BaseBranch)
        {
            return Skip(Elsewhere(now));
        }

        // One that Dependabot no longer vouches for has to be read as any other.
        if (seen.Update is not null && now.Update is null)
        {
            return Skip("it isn't only Dependabot's any more");
        }

        if (seen.UpgradesTo is not null && now.UpgradesTo is null)
        {
            return Skip("it isn't only the .NET upgrade any more");
        }

        if ((plan.Merge ? PullRequestRules.WhyNotMerge(now) : PullRequestRules.WhyNotApprove(now)) is { } reason)
        {
            return Skip(reason);
        }

        if (seen.Checks != PullRequestChecks.Failed && now.Checks == PullRequestChecks.Failed)
        {
            return Skip("a check failed after you saw it");
        }

        var approved = false;
        if (plan.Approve && !now.IsMine && !now.IsApprovedByMe)
        {
            problem = await ChangeAsync(() => client.ApproveAsync(now)).ConfigureAwait(false);
            if (problem is not null)
            {
                return Skip("not approved: " + problem.Message, problem);
            }

            approved = true;
        }

        if (!plan.Merge)
        {
            return (new(seen, PullRequestOutcome.Approved, approved ? "approved" : "you had already approved it"), null);
        }

        var prefix = approved ? "approved, not merged: " : "not merged: ";
        for (var read = 1; ; read++)
        {
            (now, problem) = await PatientlyAsync(() => client.ReadAsync(seen), r => r.Problem).ConfigureAwait(false);
            if (now is null)
            {
                return Skip(prefix + problem!.Message, problem);
            }

            if (now.HeadCommit != seen.HeadCommit)
            {
                return Skip(prefix + "new commits arrived");
            }

            // GitHub sends a pull request somewhere else when the branch it went into is deleted, as after the merge of the one before.
            if (now.BaseBranch != seen.BaseBranch)
            {
                return Skip(prefix + Elsewhere(now));
            }

            if (PullRequestRules.WhyNotMergeNow(now) is not { } why)
            {
                break;
            }

            // Working out the merge takes GitHub a few seconds, and so does taking the approval in.
            var isSettling = now.MergeState == "UNKNOWN" ? read < MaxReads : approved && now.MergeState == "BLOCKED" && read < MaxReadsAfterApproval;
            if (!isSettling || PullRequestRules.WhyNotMerge(now) is not null)
            {
                var isMyPartDone = approved || now.IsApprovedByMe || now.IsMine;
                return now is { MergeState: "BLOCKED", ReviewDecision: "REVIEW_REQUIRED" } && isMyPartDone && PullRequestRules.WhyNotMerge(now) is null
                    ? (new(seen, PullRequestOutcome.Waiting, (now.IsMine ? string.Empty : "approved by you, ") + "waiting for a review by someone else"), null)
                    : Skip(prefix + why);
            }

            await _wait(s_settle, CancellationToken.None).ConfigureAwait(false);
        }

        problem = await ChangeAsync(() => client.MergeAsync(now, PullRequestRules.MethodFor(now, plan.Method))).ConfigureAwait(false);
        if (problem is { Status: 405 } && problem.Message.Contains("Base branch was modified", StringComparison.OrdinalIgnoreCase))
        {
            await _wait(s_settle, CancellationToken.None).ConfigureAwait(false);
            problem = await ChangeAsync(() => client.MergeAsync(now, PullRequestRules.MethodFor(now, plan.Method))).ConfigureAwait(false);
        }

        if (problem is not null)
        {
            // Without an answer it may have been merged all the same: look instead of guessing.
            var (after, _) = problem.Kind == GitHubProblemKind.NoAnswer ? await client.ReadAsync(seen).ConfigureAwait(false) : (null, null);
            return after is { IsOpen: false }
                ? (new(seen, PullRequestOutcome.Merged, "merged, but GitHub was slow to answer: its branch was kept"), problem)
                : Skip(prefix + problem.Message, problem);
        }

        if (!plan.DeleteBranch || now.DeletesBranchItself)
        {
            return (new(seen, PullRequestOutcome.Merged, "merged"), null);
        }

        await _wait(s_pause, CancellationToken.None).ConfigureAwait(false);
        return (new(seen, PullRequestOutcome.Merged, (await client.DeleteBranchAsync(now).ConfigureAwait(false)).Kept is { } kept ? "merged, branch kept: " + kept : "merged, branch deleted"), null);

        string Elsewhere(PullRequest current) => $"it goes into {current.BaseBranch} now, and you saw it going into {seen.BaseBranch}";

        (PullRequestResult, GitHubProblem?) Skip(string text, GitHubProblem? because = null) => (new(seen, PullRequestOutcome.Skipped, text), because);
    }

    private async Task<GitHubProblem?> ChangeAsync(Func<Task<GitHubProblem?>> change)
    {
        await _wait(s_pause, CancellationToken.None).ConfigureAwait(false);
        return await PatientlyAsync(change, p => p).ConfigureAwait(false);
    }

    /// <summary>GitHub refused because of too many requests, so nothing was done: waits a minute and asks once more.</summary>
    private async Task<T> PatientlyAsync<T>(Func<Task<T>> action, Func<T, GitHubProblem?> problemOf)
    {
        var result = await action().ConfigureAwait(false);
        if (problemOf(result) is not { Kind: GitHubProblemKind.RateLimited })
        {
            return result;
        }

        await _wait(s_slowDown, CancellationToken.None).ConfigureAwait(false);
        return await action().ConfigureAwait(false);
    }
}
