namespace DevToolsHub.Repos.Core;

public enum CleanOutcome
{
    Deleted,

    /// <summary>Something about it changed after it was seen, or GitHub refused.</summary>
    Kept,

    /// <summary>The run ended before its turn.</summary>
    NotDone,
}

public sealed record CleanResult(MergedBranch Branch, CleanOutcome Outcome, string Text);

/// <summary>
/// Deletes merged branches on GitHub, one at a time. Each is looked at again just before: one with new commits, or that an open
/// pull request uses, stays.
/// </summary>
public sealed class BranchCleaner(PullRequestClient client, Func<TimeSpan, CancellationToken, Task>? wait = null)
{
    // GitHub asks for a second between changes, and allows 80 a minute.
    private static readonly TimeSpan s_pause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_slowDown = TimeSpan.FromSeconds(65);

    private readonly Func<TimeSpan, CancellationToken, Task> _wait = wait ?? Task.Delay;

    /// <summary>Cancelling stops after the branch in progress.</summary>
    public async Task<IReadOnlyList<CleanResult>> RunAsync(IEnumerable<MergedBranch> branches, Action<CleanResult>? done = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(branches);
        var results = new List<CleanResult>();
        string? stopped = null;
        foreach (var branch in branches)
        {
            stopped ??= cancellationToken.IsCancellationRequested ? "stopped before its turn" : null;
            CleanResult result;
            if (stopped is not null)
            {
                result = new(branch, CleanOutcome.NotDone, stopped);
            }
            else if (branch.HasNewCommits)
            {
                result = new(branch, CleanOutcome.Kept, "it has commits that weren't merged");
            }
            else
            {
                await _wait(s_pause, CancellationToken.None).ConfigureAwait(false);
                var (kept, problem) = await client.DeleteBranchAsync(branch.PullRequest).ConfigureAwait(false);
                if (problem is { Kind: GitHubProblemKind.RateLimited })
                {
                    // Nothing was done: a minute later it may.
                    await _wait(s_slowDown, CancellationToken.None).ConfigureAwait(false);
                    (kept, problem) = await client.DeleteBranchAsync(branch.PullRequest).ConfigureAwait(false);
                }

                result = kept is null ? new(branch, CleanOutcome.Deleted, "deleted") : new(branch, CleanOutcome.Kept, kept);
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
}
