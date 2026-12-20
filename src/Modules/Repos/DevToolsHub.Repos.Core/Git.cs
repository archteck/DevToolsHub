using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace DevToolsHub.Repos.Core;

/// <summary>The output of a git command.</summary>
public sealed record GitResult(int ExitCode, string Output, string Error)
{
    public bool Success => ExitCode == 0;

    /// <summary>The first line git wrote to stderr (or stdout), for a short message.</summary>
    public string FirstLine => (Error.Length > 0 ? Error : Output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault(l => !l.StartsWith("hint:", StringComparison.Ordinal)) ?? string.Empty;
}

/// <summary>Runs git; tests give a fake.</summary>
public interface IGitRunner
{
    /// <summary>Null when git isn't installed.</summary>
    Task<GitResult?> RunAsync(string repository, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default);
}

/// <summary>The git on PATH, never asking for anything: a command that needs a password fails instead of waiting.</summary>
public sealed class GitRunner : IGitRunner
{
    public async Task<GitResult?> RunAsync(string repository, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = repository,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in (string[])["-c", "core.quotepath=off", "-c", "color.ui=false", .. arguments])
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "never";
        start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        start.Environment["LC_ALL"] = "C";
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                cancellationToken.ThrowIfCancellationRequested();
                return new GitResult(-1, string.Empty, string.Create(CultureInfo.InvariantCulture, $"git didn't finish in {timeout.TotalSeconds:0} s."));
            }

            return new GitResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (Win32Exception)
        {
            return null;
        }
    }
}

/// <summary>Where a repository stands: its branch, against its upstream, and what isn't committed.</summary>
public sealed record GitStatus(
    string Branch,
    string? Upstream,
    int Ahead,
    int Behind,
    int Staged,
    int Changed,
    int Untracked,
    int Conflicts,
    bool Detached)
{
    public bool HasUpstream => Upstream is not null;

    public bool IsClean => Staged == 0 && Changed == 0 && Untracked == 0 && Conflicts == 0;

    /// <summary>Uncommitted work: everything but untracked files.</summary>
    public int Uncommitted => Staged + Changed + Conflicts;

    /// <summary>
    /// Reads <c>git status --porcelain=v2 --branch</c>: the "# branch." headers, then one line per entry
    /// ("1"/"2" changed, "u" unmerged, "?" untracked).
    /// </summary>
    public static GitStatus Parse(string porcelain)
    {
        ArgumentNullException.ThrowIfNull(porcelain);
        string branch = "(unknown)";
        string? upstream = null;
        int ahead = 0, behind = 0, staged = 0, changed = 0, untracked = 0, conflicts = 0;
        var detached = false;
        foreach (var raw in porcelain.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branch = line["# branch.head ".Length..];
                detached = branch == "(detached)";
            }
            else if (line.StartsWith("# branch.upstream ", StringComparison.Ordinal))
            {
                upstream = line["# branch.upstream ".Length..];
            }
            else if (line.StartsWith("# branch.ab ", StringComparison.Ordinal))
            {
                foreach (var part in line["# branch.ab ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (part.StartsWith('+') && int.TryParse(part[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var a))
                    {
                        ahead = a;
                    }
                    else if (part.StartsWith('-') && int.TryParse(part[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var b))
                    {
                        behind = b;
                    }
                }
            }
            else if (line.StartsWith("1 ", StringComparison.Ordinal) || line.StartsWith("2 ", StringComparison.Ordinal))
            {
                // "1 XY ...": X is the index (staged), Y the work tree; "." means unchanged.
                if (line.Length > 3)
                {
                    if (line[2] != '.')
                    {
                        staged++;
                    }

                    if (line[3] != '.')
                    {
                        changed++;
                    }
                }
            }
            else if (line.StartsWith("u ", StringComparison.Ordinal))
            {
                conflicts++;
            }
            else if (line.StartsWith("? ", StringComparison.Ordinal))
            {
                untracked++;
            }
        }

        return new GitStatus(branch, upstream, ahead, behind, staged, changed, untracked, conflicts, detached);
    }
}

/// <summary>The git commands of the repositories tool. Nothing here changes work in progress: pull is fast-forward only.</summary>
public sealed class GitRepositories(IGitRunner git)
{
    private static readonly TimeSpan s_local = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_network = TimeSpan.FromSeconds(90);

    public async Task<RepoState> StatusAsync(string repository, CancellationToken cancellationToken = default)
    {
        var status = await git.RunAsync(repository, ["status", "--porcelain=v2", "--branch"], s_local, cancellationToken).ConfigureAwait(false);
        if (status is null)
        {
            return RepoState.Failed("git isn't installed, or isn't on PATH.");
        }

        if (!status.Success)
        {
            return RepoState.Failed(status.FirstLine);
        }

        var parsed = GitStatus.Parse(status.Output);
        var last = await git.RunAsync(repository, ["log", "-1", "--format=%ct%x1f%s"], s_local, cancellationToken).ConfigureAwait(false);
        DateTimeOffset? when = null;
        string? subject = null;
        if (last is { Success: true } && last.Output.Split('\u001f', 2) is [var time, var text]
            && long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            when = DateTimeOffset.FromUnixTimeSeconds(seconds);
            subject = text.Trim();
        }

        return new RepoState(parsed, when, subject, null);
    }

    /// <summary><c>git fetch --all --prune</c>: updates ahead/behind without touching the work tree.</summary>
    public Task<GitResult?> FetchAsync(string repository, CancellationToken cancellationToken = default) =>
        git.RunAsync(repository, ["fetch", "--all", "--prune", "--quiet"], s_network, cancellationToken);

    /// <summary>
    /// <c>git pull --ff-only</c>, and only when it can't hurt: a branch with an upstream, behind it, nothing
    /// committed locally that isn't pushed, and no uncommitted changes. Otherwise says why it was skipped.
    /// </summary>
    public async Task<PullOutcome> PullAsync(string repository, GitStatus status, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (WhyNotPull(status) is { } reason)
        {
            return new PullOutcome(false, reason);
        }

        var result = await git.RunAsync(repository, ["pull", "--ff-only", "--quiet"], s_network, cancellationToken).ConfigureAwait(false);
        return result switch
        {
            null => new PullOutcome(false, "git isn't installed."),
            { Success: true } => new PullOutcome(true, status.Behind == 1 ? "Pulled 1 commit." : $"Pulled {status.Behind} commits."),
            _ => new PullOutcome(false, result.FirstLine),
        };
    }

    /// <summary>Why "pull all" leaves a repository alone, or null when it can pull it.</summary>
    public static string? WhyNotPull(GitStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return status switch
        {
            { Detached: true } => "Detached HEAD: not on a branch.",
            { HasUpstream: false } => "The branch has no upstream.",
            { Conflicts: > 0 } => "Has merge conflicts.",
            { Uncommitted: > 0 } => "Has uncommitted changes.",
            { Ahead: > 0, Behind: > 0 } => "Has local commits and new remote ones: merge or rebase it yourself.",
            { Behind: 0 } => "Already up to date.",
            _ => null,
        };
    }
}

public sealed record RepoState(GitStatus? Status, DateTimeOffset? LastCommit, string? LastSubject, string? Error)
{
    public static RepoState Failed(string error) => new(null, null, null, error);
}

public sealed record PullOutcome(bool Pulled, string Message);
