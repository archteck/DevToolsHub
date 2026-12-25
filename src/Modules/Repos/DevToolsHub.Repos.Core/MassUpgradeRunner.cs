using System.ComponentModel;
using System.Globalization;
using DotnetStream = DevToolsHub.DotnetEnv.Core.Services.IDotnetCli;

namespace DevToolsHub.Repos.Core;

/// <summary>What the feeds have for the target.</summary>
/// <param name="Found">The newest version of each package.</param>
/// <param name="Missing">The packages that no feed has a version of.</param>
/// <param name="Problem">A feed didn't answer or wants a login, so nobody knows what is missing.</param>
public sealed record UpgradeVersions(IReadOnlyDictionary<string, string> Found, IReadOnlyList<string> Missing, string? Problem);

/// <summary>Looks for the packages in the feeds that the nuget.config of a folder names.</summary>
public delegate Task<UpgradeVersions> FindUpgradeVersions(string folder, IReadOnlyList<string> packages, int target, CancellationToken cancellationToken);

/// <summary>What went wrong with a branch, to show while the app is open.</summary>
public sealed record UpgradeFailure(string Message, IReadOnlyList<PrFinding> Findings, string Output);

public enum UpgradeEnd
{
    /// <summary>Every branch had its turn.</summary>
    Finished,
    Stopped,

    /// <summary>A branch failed, and the user has to say what to do.</summary>
    NeedsUser,

    /// <summary>The first repository is done, and that was where to stop.</summary>
    AfterFirst,

    /// <summary>The next one would fail too: no network, no login, no SDK.</summary>
    CannotGoOn,
}

/// <summary>
/// Upgrades one branch after the other: gets its files, changes the versions, builds, runs the tests and only then sends
/// the new branch and opens the pull request. It never forces a push and never changes a branch that was there.
/// </summary>
public sealed class MassUpgradeRunner(IGitRunner git, IGitHubCli gh, DotnetStream dotnet, FindUpgradeVersions findVersions, Func<string, string>? remoteOf = null, Func<TimeSpan, CancellationToken, Task>? wait = null)
{
    private const int MaxTips = 3;
    private const string FixTitle = "Fix what the new version broke";
    private static readonly TimeSpan s_short = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan s_long = TimeSpan.FromMinutes(45);
    private static readonly TimeSpan s_pause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_slowDown = TimeSpan.FromSeconds(65);

    /// <summary>git asks gh for the login, whatever else is set up, and never keeps it.</summary>
    private static readonly string[] s_login = ["-c", "credential.https://github.com.helper=", "-c", "credential.https://github.com.helper=!gh auth git-credential"];

    /// <summary>Folders of builds and editors, for the repositories without a .gitignore.</summary>
    private static readonly HashSet<string> s_neverMine = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".vs", ".idea", "TestResults", "node_modules" };

    private readonly MassUpgradeClient _client = new(gh);
    private readonly PrChecker _checker = new(git, dotnet);
    private readonly Func<string, string> _remoteOf = remoteOf ?? (r => $"https://github.com/{r}.git");
    private readonly Func<TimeSpan, CancellationToken, Task> _wait = wait ?? Task.Delay;
    private readonly Dictionary<UpgradeJob, UpgradeFailure> _failures = [];

    /// <summary>A branch moved on, on any thread.</summary>
    public Action<UpgradeJob>? Changed { get; set; }

    /// <summary>What a command writes, on any thread.</summary>
    public Action<string>? Line { get; set; }

    /// <summary>Why a branch failed, when it was since the app opened.</summary>
    public UpgradeFailure? FailureOf(UpgradeJob job)
    {
        lock (_failures)
        {
            return _failures.GetValueOrDefault(job);
        }
    }

    /// <summary>Stops one branch; <paramref name="stopsAll"/> when the others would end the same way.</summary>
    private sealed class UpgradeException(string message, bool stopsAll = false, IReadOnlyList<PrFinding>? findings = null, string output = "") : Exception(message)
    {
        public bool StopsAll { get; } = stopsAll;

        public UpgradeFailure Failure { get; } = new(message, findings ?? [], output);
    }

    // ------------------------------------------------------------ all of them

    /// <summary>Goes on from where it is. Cancelling leaves the branch in progress to be picked up again.</summary>
    public async Task<UpgradeEnd> RunAsync(MassUpgrade upgrade, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        while (upgrade.Jobs.Find(j => j.State == UpgradeJobState.Waiting) is { } job)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return UpgradeEnd.Stopped;
            }

            try
            {
                Move(upgrade, job, UpgradeJobState.Working, "Starting...");
                await OneAsync(upgrade, job, cancellationToken).ConfigureAwait(false);
                lock (_failures)
                {
                    _failures.Remove(job);
                }
            }
            catch (OperationCanceledException)
            {
                Move(upgrade, job, UpgradeJobState.Waiting, "Stopped halfway: it goes on from there.");
                return UpgradeEnd.Stopped;
            }
            catch (Exception ex) when (ex is UpgradeException or IOException or UnauthorizedAccessException or Win32Exception)
            {
                var problem = ex as UpgradeException;
                lock (_failures)
                {
                    _failures[job] = problem?.Failure ?? new(ex.Message, [], string.Empty);
                }

                Move(upgrade, job, UpgradeJobState.Failed, ex.Message);
                if (problem is { StopsAll: true })
                {
                    return UpgradeEnd.CannotGoOn;
                }

                if (!upgrade.GoesOnAfterErrors)
                {
                    return UpgradeEnd.NeedsUser;
                }
            }

            if (upgrade.StopsAfterFirst && upgrade.Jobs.Where(j => j.Repository == job.Repository).All(j => j.IsOver))
            {
                upgrade.StopsAfterFirst = false;
                upgrade.Save();
                if (upgrade.Jobs.Exists(j => j.State == UpgradeJobState.Waiting))
                {
                    return UpgradeEnd.AfterFirst;
                }
            }
        }

        return upgrade.Jobs.Exists(j => j.State == UpgradeJobState.Failed) ? UpgradeEnd.NeedsUser : UpgradeEnd.Finished;
    }

    private void Move(MassUpgrade upgrade, UpgradeJob job, UpgradeJobState state, string message)
    {
        job.State = state;
        job.Message = message;
        upgrade.Save();
        Changed?.Invoke(job);
    }

    private void Say(UpgradeJob job, string message)
    {
        job.Message = message;
        Changed?.Invoke(job);
    }

    // ------------------------------------------------------------ one branch

    private async Task OneAsync(MassUpgrade upgrade, UpgradeJob job, CancellationToken cancellationToken)
    {
        await CloneAsync(upgrade, job, cancellationToken).ConfigureAwait(false);
        await PrepareAsync(upgrade, job, cancellationToken).ConfigureAwait(false);
        var folder = upgrade.FolderOf(job);
        if (job.IsWriting)
        {
            // Closed in the middle of the writing. Nobody knows which changes are the app's and which came later: only the user throws them away.
            if ((await EditsAsync(folder, job, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                throw new UpgradeException("The app was closed while it changed this folder, and it may have changes of yours too. Copy what you need, and start over.");
            }

            // Everything is in commits. Nothing is taken back: what the upgrade still needs goes on top of them.
            if (!await IsInAsync(folder, job.BaseCommit!, "HEAD", cancellationToken).ConfigureAwait(false))
            {
                throw new UpgradeException($"The app was closed while it took the new commits of {job.Branch}. Copy what you need from its folder, and start over.");
            }

            job.IsWriting = false;
        }

        for (var tip = 1; ; tip++)
        {
            if (job.UpgradeCommit is null && !await ChangeAsync(upgrade, job, cancellationToken).ConfigureAwait(false))
            {
                Move(upgrade, job, UpgradeJobState.NothingToDo, $"Already on .NET {upgrade.Target}: nothing to change.");
                await CleanAsync(upgrade, job).ConfigureAwait(false);
                return;
            }

            if (tip == 1 || job.CheckedCommit is null)
            {
                await CheckAsync(upgrade, job, cancellationToken).ConfigureAwait(false);
            }

            if (!await MovedAsync(upgrade, job, isLast: tip == MaxTips, cancellationToken).ConfigureAwait(false))
            {
                break;
            }
        }

        // From here on it isn't cancelled: only GitHub's answer says what was done.
        await PushAsync(upgrade, job).ConfigureAwait(false);
        await OpenAsync(upgrade, job).ConfigureAwait(false);
        await CleanAsync(upgrade, job).ConfigureAwait(false);
    }

    private async Task CloneAsync(MassUpgrade upgrade, UpgradeJob job, CancellationToken cancellationToken)
    {
        var clone = upgrade.CloneOf(job);
        var ready = Path.Combine(clone, "devtoolshub-ready");
        if (File.Exists(ready))
        {
            return;
        }

        // One that was interrupted.
        DeleteFolder(upgrade, clone);
        Say(job, "Cloning the repository...");
        Directory.CreateDirectory(Path.GetDirectoryName(clone)!);
        await GitAsync(Path.GetDirectoryName(clone)!, [.. s_login, "clone", "--bare", "-c", "core.longpaths=true", "-c", "remote.origin.fetch=+refs/heads/*:refs/remotes/origin/*", _remoteOf(job.Repository), clone], cancellationToken, s_long).ConfigureAwait(false);
        await File.WriteAllTextAsync(ready, string.Empty, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>The files of the branch, as they are on GitHub now, in a folder of their own.</summary>
    private async Task PrepareAsync(MassUpgrade upgrade, UpgradeJob job, CancellationToken cancellationToken)
    {
        var clone = upgrade.CloneOf(job);
        var folder = upgrade.FolderOf(job);
        if (job.IsPrepared)
        {
            if (!Directory.Exists(folder))
            {
                throw new UpgradeException("Its folder isn't there any more. Start over to get it again.");
            }

            var current = await git.RunAsync(folder, ["symbolic-ref", "--short", "HEAD"], s_short, cancellationToken).ConfigureAwait(false);
            if (current is not { Success: true } || current.Output.Trim() != job.NewBranch)
            {
                throw new UpgradeException($"Its folder is on another branch. Go back to {job.NewBranch} there, or start over.");
            }

            return;
        }

        Say(job, $"Getting {job.Branch}...");
        var branches = (await GitAsync(clone, [.. s_login, "ls-remote", "--heads", "origin"], cancellationToken).ConfigureAwait(false)).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Where(p => p.Length == 2 && p[1].StartsWith("refs/heads/", StringComparison.Ordinal)).Select(p => p[1]["refs/heads/".Length..].Trim()).ToList();
        if (!branches.Contains(job.Branch, StringComparer.Ordinal))
        {
            throw new UpgradeException($"{job.Branch} isn't on GitHub any more.");
        }

        if (MassUpgrade.WhyNotBranch(job.NewBranch, branches) is { } reason)
        {
            throw new UpgradeException($"Not touched: {reason}.");
        }

        // Left by a time that was cut. A folder without its .git isn't asked: git would answer about a repository around it.
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()
            && (!File.Exists(Path.Combine(folder, ".git")) || (await EditsAsync(folder, job, cancellationToken).ConfigureAwait(false)).Count > 0))
        {
            throw new UpgradeException("Its folder was left half done, and it may have changes of yours. Copy what you need, and start over.");
        }

        job.BaseCommit = await FetchAsync(upgrade, job, cancellationToken).ConfigureAwait(false);
        await RemoveFolderAsync(upgrade, folder).ConfigureAwait(false);
        try
        {
            await GitAsync(clone, [.. s_login, "worktree", "add", "--no-track", "-B", job.NewBranch, folder, job.BaseCommit], cancellationToken, s_long).ConfigureAwait(false);
            if (File.Exists(Path.Combine(folder, ".gitmodules")))
            {
                await GitAsync(folder, [.. s_login, "submodule", "update", "--init", "--recursive"], cancellationToken, s_long).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is UpgradeException or OperationCanceledException)
        {
            // It goes now, while there is nothing of the user in it, and not when it is tried again.
            await RemoveFolderAsync(upgrade, folder).ConfigureAwait(false);
            throw;
        }

        job.IsPrepared = true;
        upgrade.Save();
    }

    private async Task<string> FetchAsync(MassUpgrade upgrade, UpgradeJob job, CancellationToken cancellationToken)
    {
        var clone = upgrade.CloneOf(job);
        await GitAsync(clone, [.. s_login, "fetch", "--no-tags", "origin", $"+refs/heads/{job.Branch}:refs/remotes/origin/{job.Branch}"], cancellationToken, s_long).ConfigureAwait(false);
        return await HeadAsync(clone, $"refs/remotes/origin/{job.Branch}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the new versions and commits them. False when there was nothing to change.</summary>
    private async Task<bool> ChangeAsync(MassUpgrade upgrade, UpgradeJob job, CancellationToken cancellationToken)
    {
        var folder = upgrade.FolderOf(job);
        Say(job, "Looking for the versions to change...");
        var repository = await Task.Run(() => DotnetUpgrade.Scan(folder, cancellationToken), cancellationToken).ConfigureAwait(false);
        var ids = DotnetUpgrade.PackagesToUpgrade(repository, upgrade.Target).Select(p => p.Id).ToList();
        if (DotnetUpgrade.HasOldEfTool(repository, upgrade.Target))
        {
            ids.Add("dotnet-ef");
        }

        string Left(string id) => $"{job.Repository} {id}";
        var unknown = ids.Where(id => !upgrade.Packages.ContainsKey(id) && !upgrade.LeftPackages.Contains(Left(id))).ToList();
        if (unknown.Count > 0)
        {
            Say(job, $"Asking the feeds for {unknown.Count} package{(unknown.Count == 1 ? string.Empty : "s")}...");
            var versions = await findVersions(folder, unknown, upgrade.Target, cancellationToken).ConfigureAwait(false);
            if (versions.Problem is not null)
            {
                throw new UpgradeException(versions.Problem);
            }

            lock (upgrade.Gate)
            {
                foreach (var (id, version) in versions.Found)
                {
                    upgrade.Packages[id] = version;
                }

                upgrade.LeftPackages.UnionWith(versions.Missing.Select(Left));
            }
        }

        var missing = ids.Where(id => upgrade.LeftPackages.Contains(Left(id))).ToList();

        var options = new UpgradeOptions(upgrade.Target)
        {
            KeepOlderFrameworks = upgrade.KeepOlderFrameworks,
            SdkVersion = upgrade.SdkVersion,
            PackageVersions = upgrade.Packages,
            LeftAlone = missing.ToHashSet(StringComparer.OrdinalIgnoreCase),
        };
        var plan = await Task.Run(() => DotnetUpgrade.Plan(repository, options), cancellationToken).ConfigureAwait(false);
        var head = await HeadAsync(folder, "HEAD", cancellationToken).ConfigureAwait(false);
        var hasCommits = head != job.BaseCommit;
        if (plan.Changes.Count == 0)
        {
            // Nothing left for the app, because the user did it: that goes in a pull request too.
            if (!hasCommits && (await EditsAsync(folder, job, cancellationToken).ConfigureAwait(false)).Count == 0)
            {
                return false;
            }

            await StageAsync(folder, job, cancellationToken).ConfigureAwait(false);
            await CommitAsync(folder, upgrade.CommitMessageWithEdits).ConfigureAwait(false);
            var mine = await HeadAsync(folder, "HEAD", CancellationToken.None).ConfigureAwait(false);
            if (mine == job.BaseCommit)
            {
                return false;
            }

            // The app was closed right after its own commit: that one is all there is.
            var isOnlyTheApps = !job.HasEarlierEdits && mine == head && job.Lines.Count > 0
                && (await GitAsync(folder, ["log", "--format=%B%x00", $"{job.BaseCommit}..HEAD"], CancellationToken.None).ConfigureAwait(false)).Output.Trim('\0', '\n', '\r', ' ').ReplaceLineEndings("\n") == upgrade.CommitMessage;
            job.HasEarlierEdits = !isOnlyTheApps;
            job.Lines = isOnlyTheApps ? job.Lines : [];
            job.LeftPackages = missing;
            job.Notes = [.. plan.Tasks.Select(t => new UpgradeNoteLine(t.Title, t.Advice, t.Url))];
            job.UpgradeCommit = mine;
            upgrade.Save();
            return true;
        }

        job.Lines = [.. plan.Edits.GroupBy(e => (What: e.Area switch { UpgradeArea.Sdk => "SDK in global.json", UpgradeArea.Pipelines => "SDK of the pipelines", _ => e.What }, e.From, e.To)).Select(g => new UpgradeLine(g.Key.What, g.Key.From, g.Key.To, g.Select(e => e.Path).Distinct().Count()))];
        job.LeftPackages = missing;
        job.Notes = [.. plan.Tasks.Select(t => new UpgradeNoteLine(t.Title, t.Advice, t.Url))];
        job.HasEarlierEdits = hasCommits || (await EditsAsync(folder, job, cancellationToken).ConfigureAwait(false)).Count > 0;
        job.IsWriting = true;
        upgrade.Save();
        FileBatch? written = null;
        bool hasChanges;
        try
        {
            written = await FileBatch.WriteAsync(plan.Changes, CancellationToken.None).ConfigureAwait(false);
            try
            {
                await RefreshLocksAsync(folder, job, cancellationToken).ConfigureAwait(false);
            }
            catch (UpgradeException)
            {
                // The check does it again, and says what is wrong.
            }

            await GitAsync(folder, ["add", "-u"], CancellationToken.None).ConfigureAwait(false);
            hasChanges = await CommitAsync(folder, job.HasEarlierEdits ? upgrade.CommitMessageWithEdits : upgrade.CommitMessage).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UpgradeException or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            await PutBackAsync(folder, job, written).ConfigureAwait(false);
            job.IsWriting = false;
            upgrade.Save();
            throw;
        }

        job.IsWriting = false;
        job.UpgradeCommit = hasChanges ? await HeadAsync(folder, "HEAD", CancellationToken.None).ConfigureAwait(false) : null;
        upgrade.Save();
        return hasChanges;
    }

    /// <summary>
    /// Takes back only what the app wrote, so that what the user corrects in the folder from now on is never mixed up with it.
    /// Nothing is taken back when the user was already changing the same files.
    /// </summary>
    private async Task PutBackAsync(string folder, UpgradeJob job, FileBatch? written)
    {
        await git.RunAsync(folder, ["reset", "-q"], s_short, CancellationToken.None).ConfigureAwait(false);
        if (written?.Undo() is { Count: 0 } && !job.HasEarlierEdits)
        {
            await git.RunAsync(folder, ["checkout", "-q", "--", ":(glob)**/packages.lock.json"], s_short, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------ build and tests

    /// <summary>Builds and tests what the pull request will have: the corrections of the user are committed when it passes.</summary>
    private async Task CheckAsync(MassUpgrade upgrade, UpgradeJob job, CancellationToken cancellationToken)
    {
        var folder = upgrade.FolderOf(job);
        job.IgnoredFiles.UnionWith((await NewFilesAsync(folder, cancellationToken, areIgnored: true).ConfigureAwait(false))
            .Where(f => job.IgnoredLeftovers.GetValueOrDefault(f.Key) != f.Value && IsMaybeMine(f.Key)).Select(f => f.Key));
        await RefreshLocksAsync(folder, job, cancellationToken).ConfigureAwait(false);
        await StageAsync(folder, job, cancellationToken).ConfigureAwait(false);
        var isStaged = await IsStagedAsync(folder, cancellationToken).ConfigureAwait(false);
        if (!isStaged && job.CheckedCommit is not null && job.CheckedCommit == await HeadAsync(folder, "HEAD", cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        job.CheckedCommit = null;
        var head = await HeadAsync(folder, "HEAD", cancellationToken).ConfigureAwait(false);
        CheckOutcome outcome;
        try
        {
            outcome = await BuildAndTestAsync(folder, text => Say(job, text), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            job.Leftovers = await NewFilesAsync(folder, CancellationToken.None).ConfigureAwait(false);
            job.IgnoredLeftovers = (await NewFilesAsync(folder, CancellationToken.None, areIgnored: true).ConfigureAwait(false)).Where(f => IsMaybeMine(f.Key)).ToDictionary(StringComparer.Ordinal);
        }

        if (outcome.Failure is { } failure)
        {
            throw new UpgradeException(failure.Message, outcome.StopsAll, failure.Findings, failure.Output);
        }

        if (await HeadAsync(folder, "HEAD", CancellationToken.None).ConfigureAwait(false) != head)
        {
            throw new UpgradeException("Something was committed here while it was being built, so it wasn't tested. Try again, and it goes in.");
        }

        await CommitAsync(folder, FixTitle).ConfigureAwait(false);
        job.HasTests = outcome.HasTests;
        job.TestsText = outcome.TestsText;
        job.CheckedCommit = await HeadAsync(folder, "HEAD", CancellationToken.None).ConfigureAwait(false);
        upgrade.Save();
    }

    private sealed record CheckOutcome(UpgradeFailure? Failure, bool StopsAll, bool HasTests, string TestsText);

    private async Task<CheckOutcome> BuildAndTestAsync(string folder, Action<string> say, CancellationToken cancellationToken)
    {
        var targets = await Task.Run(() => TargetsOf(folder, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (targets.Count == 0)
        {
            return new(new("There is no solution or project to build.", [], string.Empty), false, false, string.Empty);
        }

        var tests = new List<string>();
        foreach (var (target, hasTests) in targets)
        {
            var name = targets.Count > 1 ? $" {FolderWalker.Relative(folder, target)}" : string.Empty;
            HashSet<PrCheckKind> checks = hasTests ? [PrCheckKind.Build, PrCheckKind.Tests] : [PrCheckKind.Build];
            var report = await _checker.RunAsync(new PrCheckRequest(folder, target, "Release", checks),
                r => say(r.State == PrCheckState.Running ? r.Summary.TrimEnd('.') + name + "..." : r.Summary + name), Line, cancellationToken).ConfigureAwait(false);
            foreach (var result in report.Results)
            {
                var isUntested = result.Kind == PrCheckKind.Tests && result.State == PrCheckState.NotRun && result.Summary == PrChecker.NoTestsRan;
                if (result.State is PrCheckState.Passed or PrCheckState.Warnings || isUntested)
                {
                    if (result.Kind == PrCheckKind.Tests && !isUntested)
                    {
                        tests.Add(result.Summary.TrimEnd('.'));
                    }

                    continue;
                }

                // Tests that couldn't run aren't tests that passed.
                var message = (result.Kind == PrCheckKind.Build ? "The build: " : "The tests: ") + result.Summary + name;
                return new(new(message, [.. result.Findings.Where(f => !f.IsWarning)], result.Output), false, hasTests, string.Empty);
            }
        }

        return new(null, false, tests.Count > 0, tests.Count > 0 ? string.Join(", ", tests) + "." : "No tests.");
    }

    /// <summary>The solutions to build, without the ones whose projects another has; the projects when there is none.</summary>
    internal static IReadOnlyList<(string Path, bool HasTests)> TargetsOf(string folder, CancellationToken cancellationToken)
    {
        var projects = ProjectInventory.Scan(folder, cancellationToken);
        var tests = projects.Where(p => p.IsTestProject).Select(p => Path.GetFullPath(p.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var solutions = PrChecker.Targets(folder, cancellationToken).Where(SolutionProjects.IsSolution).Where(s => !s.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase))
            .Select(SolutionProjects.Read).Where(s => s.Projects.Count > 0).OrderByDescending(s => s.Projects.Count).ToList();
        var built = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<(string, bool)>();
        foreach (var solution in solutions.Where(s => !s.Projects.All(built.Contains)))
        {
            built.UnionWith(solution.Projects);
            targets.Add((solution.Path, solution.Projects.Any(tests.Contains)));
        }

        return targets.Count > 0 ? targets : [.. projects.Select(p => (Path.GetFullPath(p.Path), tests.Contains(Path.GetFullPath(p.Path))))];
    }

    /// <summary>With packages.lock.json, the new versions have to be written there before a build takes them.</summary>
    private async Task RefreshLocksAsync(string folder, UpgradeJob job, CancellationToken cancellationToken)
    {
        if (await GitAsync(folder, ["ls-files", "-z", "--", ":(glob)**/packages.lock.json"], cancellationToken).ConfigureAwait(false) is not { Output.Length: > 0 })
        {
            return;
        }

        Say(job, "Updating the lock files of the packages...");
        foreach (var (target, _) in await Task.Run(() => TargetsOf(folder, cancellationToken), cancellationToken).ConfigureAwait(false))
        {
            var lines = new List<string>();
            var exitCode = await dotnet.StreamAsync(Path.GetDirectoryName(target), ["restore", target, "--force-evaluate"], s_long, (line, _) =>
            {
                lines.Add(line);
                Line?.Invoke(line);
            }, cancellationToken).ConfigureAwait(false);
            if (exitCode != 0)
            {
                var errors = PrCheckOutput.Messages(lines).Where(m => m.IsError).Select(m => new PrFinding(m.Code, m.Text, m.File, m.Line)).ToList();
                throw new UpgradeException("The packages couldn't be restored.", false, errors.Count > 0 ? errors : [new PrFinding(PrCheckOutput.Reason(lines, exitCode), string.Empty)], string.Join('\n', lines));
            }
        }
    }

    // ------------------------------------------------------------ git

    /// <summary>Puts what changed in the next commit: every file git knows, and the new ones that didn't come from a build.</summary>
    private async Task StageAsync(string folder, UpgradeJob job, CancellationToken cancellationToken)
    {
        // Not cancelled: git stopped halfway leaves the folder locked.
        await GitAsync(folder, ["add", "-u"], CancellationToken.None).ConfigureAwait(false);
        var mine = (await NewFilesAsync(folder, cancellationToken).ConfigureAwait(false))
            .Where(f => job.Leftovers.GetValueOrDefault(f.Key) != f.Value && IsMaybeMine(f.Key)).Select(f => ":(literal)" + f.Key);
        foreach (var chunk in mine.Chunk(50))
        {
            await GitAsync(folder, ["add", "--", .. chunk], CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The files git doesn't know or ignore, with a stamp to see later whether they changed.</summary>
    private async Task<Dictionary<string, string>> NewFilesAsync(string folder, CancellationToken cancellationToken, bool areIgnored = false)
    {
        string[] ignored = areIgnored ? ["--ignored"] : [];
        var result = await GitAsync(folder, ["ls-files", "--others", .. ignored, "--exclude-standard", "-z"], cancellationToken).ConfigureAwait(false);
        return result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToDictionary(f => f, f =>
        {
            var file = new FileInfo(Path.Combine(folder, f));
            return file.Exists ? string.Create(CultureInfo.InvariantCulture, $"{file.Length}:{file.LastWriteTimeUtc.Ticks}") : string.Empty;
        }, StringComparer.Ordinal);
    }

    /// <summary>What is in the folder and in no commit: changed files, and new ones that don't look like the output of a build.</summary>
    private async Task<IReadOnlyList<string>> EditsAsync(string folder, UpgradeJob job, CancellationToken cancellationToken)
    {
        var changed = await ChangedFilesAsync(folder, cancellationToken).ConfigureAwait(false);
        return [.. changed, .. (await NewFilesAsync(folder, cancellationToken).ConfigureAwait(false)).Where(f => job.Leftovers.GetValueOrDefault(f.Key) != f.Value).Select(f => f.Key).Where(IsMaybeMine)];
    }

    private async Task<string[]> ChangedFilesAsync(string folder, CancellationToken cancellationToken) =>
        (await GitAsync(folder, ["diff", "--name-only", "--no-renames", "--ignore-submodules=dirty", "-z", "HEAD"], cancellationToken).ConfigureAwait(false)).Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsMaybeMine(string file) => !file.Split('/')[..^1].Any(s_neverMine.Contains);

    private async Task<bool> IsStagedAsync(string folder, CancellationToken cancellationToken) =>
        await git.RunAsync(folder, ["diff", "--cached", "--quiet"], s_short, cancellationToken).ConfigureAwait(false) is { ExitCode: 1 };

    private async Task<bool> CommitAsync(string folder, string message)
    {
        if (!await IsStagedAsync(folder, CancellationToken.None).ConfigureAwait(false))
        {
            return false;
        }

        await GitAsync(folder, ["commit", "-m", message], CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    private async Task<string> HeadAsync(string folder, string name, CancellationToken cancellationToken) =>
        (await GitAsync(folder, ["rev-parse", "--verify", name + "^{commit}"], cancellationToken).ConfigureAwait(false)).Output.Trim();

    /// <summary>Everything of a commit is in another one.</summary>
    private async Task<bool> IsInAsync(string folder, string commit, string other, CancellationToken cancellationToken) =>
        await git.RunAsync(folder, ["merge-base", "--is-ancestor", commit, other], s_short, cancellationToken).ConfigureAwait(false) is { Success: true };

    /// <summary>
    /// Someone pushed to the branch meanwhile. Without corrections of the user it is done again from the new commits; with
    /// them, they go on top. Either way it is built and tested again. False when the branch is where it was.
    /// </summary>
    private async Task<bool> MovedAsync(MassUpgrade upgrade, UpgradeJob job, bool isLast, CancellationToken cancellationToken)
    {
        if (job.PushedCommit is not null)
        {
            return false;
        }

        var folder = upgrade.FolderOf(job);
        var tip = await FetchAsync(upgrade, job, cancellationToken).ConfigureAwait(false);
        if (tip == job.BaseCommit)
        {
            return false;
        }

        if (await IsInAsync(folder, tip, job.CheckedCommit!, cancellationToken).ConfigureAwait(false))
        {
            // The user merged them here, and that is what was built and tested.
            job.BaseCommit = tip;
            upgrade.Save();
            return false;
        }

        if (isLast)
        {
            throw new UpgradeException($"{job.Branch} keeps getting new commits while this builds. Try again when it is quiet.");
        }

        // Written while it was being built, so it isn't in what was checked. Going on from the new commits would lose it.
        if (await ChangedFilesAsync(folder, cancellationToken).ConfigureAwait(false) is { Length: > 0 } edited)
        {
            throw new UpgradeException($"{job.Branch} got new commits, and {edited[0]} changed here while it was being built. Try again, and both go in.");
        }

        if (await HeadAsync(folder, "HEAD", cancellationToken).ConfigureAwait(false) != job.CheckedCommit)
        {
            throw new UpgradeException($"{job.Branch} got new commits, and something was committed here meanwhile. Try again, and both go in.");
        }

        // A rebase leaves out what was decided in a merge.
        if ((await GitAsync(folder, ["rev-list", "--merges", $"{job.BaseCommit}..HEAD"], cancellationToken).ConfigureAwait(false)).Output.Trim().Length > 0)
        {
            throw new UpgradeException($"{job.Branch} got new commits, and there is a merge here. Merge origin/{job.Branch} into it by hand and try again.");
        }

        Say(job, $"{job.Branch} got new commits: going on from them...");
        if (!job.HasFix && !job.HasEarlierEdits)
        {
            // Noted first: closed halfway, it starts again from the new commits.
            job.UpgradeCommit = job.CheckedCommit = null;
            job.BaseCommit = tip;
            job.IsWriting = true;
            upgrade.Save();
            await GitAsync(folder, ["reset", "--hard", tip], CancellationToken.None).ConfigureAwait(false);
            job.IsWriting = false;
        }
        else
        {
            var later = (await GitAsync(folder, ["rev-list", $"{job.UpgradeCommit}..HEAD"], CancellationToken.None).ConfigureAwait(false)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            var rebase = await git.RunAsync(folder, ["rebase", "--autostash", "--onto", tip, job.BaseCommit!], s_long, CancellationToken.None).ConfigureAwait(false);
            if (rebase is not { Success: true })
            {
                await git.RunAsync(folder, ["rebase", "--abort"], s_short, CancellationToken.None).ConfigureAwait(false);
                throw new UpgradeException($"{job.Branch} got new commits, and they conflict with what changed here. Start over, or merge origin/{job.Branch} into it by hand and try again.", false, null, rebase is null ? string.Empty : rebase.Output + rebase.Error);
            }

            var first = (await GitAsync(folder, ["rev-list", "--reverse", $"{tip}..HEAD"], CancellationToken.None).ConfigureAwait(false)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            job.UpgradeCommit = first.Length > 0 ? first[Math.Max(0, first.Length - 1 - later)].Trim() : tip;
            job.CheckedCommit = null;
        }

        job.BaseCommit = tip;
        upgrade.Save();
        return true;
    }

    private async Task PushAsync(MassUpgrade upgrade, UpgradeJob job)
    {
        var folder = upgrade.FolderOf(job);
        Say(job, $"Sending {job.NewBranch}...");
        var there = (await GitAsync(folder, [.. s_login, "ls-remote", "--heads", "origin", "refs/heads/" + job.NewBranch], CancellationToken.None).ConfigureAwait(false)).Output.Split('\t')[0].Trim();
        if (there.Length > 0)
        {
            var ours = (await GitAsync(folder, ["rev-list", $"{job.BaseCommit}..{job.CheckedCommit}"], CancellationToken.None).ConfigureAwait(false)).Output.Split('\n', StringSplitOptions.TrimEntries);
            if (job.PushedCommit is null || !ours.Contains(there, StringComparer.Ordinal))
            {
                throw new UpgradeException($"Not sent: someone created {job.NewBranch} on GitHub meanwhile.");
            }
        }

        // With an empty lease GitHub only takes it if the branch still doesn't exist, not even one made a moment ago. It never overwrites anything.
        string[] onlyIfNew = there.Length == 0 ? [$"--force-with-lease=refs/heads/{job.NewBranch}:"] : [];

        // The commit that was tested, whatever the folder has now.
        job.PushedCommit = job.CheckedCommit;
        upgrade.Save();
        await _wait(s_pause, CancellationToken.None).ConfigureAwait(false);
        try
        {
            await GitAsync(folder, [.. s_login, "push", .. onlyIfNew, "origin", $"{job.CheckedCommit}:refs/heads/{job.NewBranch}"], CancellationToken.None, s_long).ConfigureAwait(false);
        }
        catch (UpgradeException)
        {
            var arrived = await git.RunAsync(folder, [.. s_login, "ls-remote", "--heads", "origin", "refs/heads/" + job.NewBranch], s_short, CancellationToken.None).ConfigureAwait(false);
            if (arrived is { Success: true } && arrived.Output.Trim().Length == 0)
            {
                job.PushedCommit = null;
                upgrade.Save();
            }

            throw;
        }
    }

    private async Task OpenAsync(MassUpgrade upgrade, UpgradeJob job)
    {
        Say(job, "Opening the pull request...");

        // One from a time that ended without an answer.
        var (opened, problem) = await _client.FindPullRequestAsync(job.Repository, job.NewBranch, job.Branch).ConfigureAwait(false);
        if (opened is null && problem is null)
        {
            await _wait(s_pause, CancellationToken.None).ConfigureAwait(false);
            (opened, problem) = await SendAsync().ConfigureAwait(false);
            if (problem is { Kind: GitHubProblemKind.RateLimited })
            {
                Say(job, "GitHub asked to slow down: waiting a minute...");
                await _wait(s_slowDown, CancellationToken.None).ConfigureAwait(false);
                (opened, problem) = await SendAsync().ConfigureAwait(false);
            }
        }

        if (opened is null)
        {
            throw new UpgradeException($"{job.NewBranch} is on GitHub, but the pull request wasn't opened: {problem?.Message}", problem?.StopsEverything == true);
        }

        job.PullRequestNumber = opened.Number;
        job.PullRequestUrl = opened.Url;
        Move(upgrade, job, UpgradeJobState.PullRequest, job.HasTests ? job.TestsText : "It builds. No tests ran.");

        Task<(OpenedPullRequest? PullRequest, GitHubProblem? Problem)> SendAsync() =>
            _client.OpenPullRequestAsync(job.Repository, job.NewBranch, job.Branch, $"{upgrade.Title} ({job.Branch})", upgrade.Body(job));
    }

    private async Task<GitResult> GitAsync(string folder, IReadOnlyList<string> arguments, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var result = await git.RunAsync(folder, arguments, timeout ?? s_short, cancellationToken).ConfigureAwait(false);
        if (result is { Success: true })
        {
            return result;
        }

        if (result is null)
        {
            throw new UpgradeException("git isn't installed, or isn't on PATH.", stopsAll: true);
        }

        var lines = result.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var said = lines.FirstOrDefault(l => l.StartsWith("fatal:", StringComparison.Ordinal) || l.StartsWith("error:", StringComparison.Ordinal) || l.StartsWith("remote: error", StringComparison.Ordinal) || l.StartsWith("! [", StringComparison.Ordinal)) ?? result.FirstLine;
        bool Says(string text) => result.Error.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (Says("tell me who you are") || Says("empty ident") || Says("no email was given"))
        {
            throw new UpgradeException("git doesn't know who commits: set user.name and user.email with git config --global.", stopsAll: true);
        }

        var isLogin = Says("could not read Username") || Says("Authentication failed");
        throw new UpgradeException(isLogin ? "GitHub didn't take the login of gh. Run gh auth login in a terminal." : $"git: {said}",
            isLogin || Says("Could not resolve host") || Says("unable to access") || Says("No space left"), null, result.Error);
    }

    // ------------------------------------------------------------ what the user decides

    /// <summary>Throws away what is in the folder of a branch and does it again from the start.</summary>
    public async Task StartOverAsync(MassUpgrade upgrade, UpgradeJob job)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        ArgumentNullException.ThrowIfNull(job);
        await RemoveFolderAsync(upgrade, upgrade.FolderOf(job)).ConfigureAwait(false);
        job.IsPrepared = job.IsWriting = job.HasEarlierEdits = false;
        job.UpgradeCommit = job.CheckedCommit = job.BaseCommit = null;
        job.Leftovers = [];
        job.IgnoredFiles = [];
        job.IgnoredLeftovers = [];
        job.Lines = [];
        Move(upgrade, job, UpgradeJobState.Waiting, string.Empty);
    }

    public void Retry(MassUpgrade upgrade, UpgradeJob job)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        ArgumentNullException.ThrowIfNull(job);
        Move(upgrade, job, UpgradeJobState.Waiting, string.Empty);
    }

    public void Skip(MassUpgrade upgrade, UpgradeJob job)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        ArgumentNullException.ThrowIfNull(job);
        Move(upgrade, job, UpgradeJobState.Skipped, job.PushedCommit is null ? "Left out." : $"Left out. {job.NewBranch} is on GitHub, without a pull request.");
    }

    /// <summary>Another branch of the same repository that the user had to correct, whose correction may fit here too.</summary>
    public static UpgradeJob? FixFor(MassUpgrade upgrade, UpgradeJob job)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        return job is { State: UpgradeJobState.Failed, UpgradeCommit: not null, PushedCommit: null }
            ? upgrade.Jobs.FindLast(j => j != job && j.Repository == job.Repository && j is { State: UpgradeJobState.PullRequest, HasFix: true }) : null;
    }

    /// <summary>Brings the corrections of another branch to the folder of this one, not committed. Says why when they don't fit; nothing changed then.</summary>
    public async Task<string?> ApplyFixAsync(MassUpgrade upgrade, UpgradeJob from, UpgradeJob to, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        var folder = upgrade.FolderOf(to);
        try
        {
            if ((await GitAsync(folder, ["status", "--porcelain", "--untracked-files=no"], cancellationToken).ConfigureAwait(false)).Output.Trim().Length > 0)
            {
                return "this branch has changes of its own already";
            }

            var pick = await git.RunAsync(folder, ["cherry-pick", "--no-commit", $"{from.UpgradeCommit}..{from.CheckedCommit}"], s_short, CancellationToken.None).ConfigureAwait(false);
            if (pick is { Success: true })
            {
                return null;
            }

            await git.RunAsync(folder, ["cherry-pick", "--quit"], s_short, CancellationToken.None).ConfigureAwait(false);
            await GitAsync(folder, ["reset", "--hard"], CancellationToken.None).ConfigureAwait(false);
            return "the code is different here";
        }
        catch (UpgradeException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Builds and tests the branch as it is on GitHub, without the upgrade: null when it passes, or what fails already.</summary>
    public async Task<UpgradeFailure?> CheckBeforeAsync(MassUpgrade upgrade, UpgradeJob job, Action<string>? say = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        ArgumentNullException.ThrowIfNull(job);
        var folder = upgrade.FolderOf(job) + "~before";
        try
        {
            await RemoveFolderAsync(upgrade, folder).ConfigureAwait(false);
            await GitAsync(upgrade.CloneOf(job), [.. s_login, "worktree", "add", "--detach", folder, job.BaseCommit!], cancellationToken, s_long).ConfigureAwait(false);
            if (File.Exists(Path.Combine(folder, ".gitmodules")))
            {
                await GitAsync(folder, [.. s_login, "submodule", "update", "--init", "--recursive"], cancellationToken, s_long).ConfigureAwait(false);
            }

            return (await BuildAndTestAsync(folder, say ?? (_ => { }), cancellationToken).ConfigureAwait(false)).Failure;
        }
        catch (UpgradeException ex)
        {
            return ex.Failure;
        }
        finally
        {
            await RemoveFolderAsync(upgrade, folder).ConfigureAwait(false);
        }
    }

    /// <summary>What the pull request of a branch changes so far, corrections included.</summary>
    public async Task<IReadOnlyList<FileChange>> ChangesAsync(MassUpgrade upgrade, UpgradeJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        ArgumentNullException.ThrowIfNull(job);
        const int MostBytes = 1_000_000;
        var folder = upgrade.FolderOf(job);
        if (job.BaseCommit is null || job.UpgradeCommit is null || !Directory.Exists(folder))
        {
            return [];
        }

        var names = await git.RunAsync(folder, ["diff", "--name-only", "--no-renames", "-z", job.BaseCommit], s_short, cancellationToken).ConfigureAwait(false);
        if (names is not { Success: true })
        {
            return [];
        }

        var changes = new List<FileChange>();
        foreach (var name in names.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Take(500))
        {
            var path = Path.Combine(folder, name);
            var before = await git.RunLimitedAsync(folder, ["show", $"{job.BaseCommit}:{name}"], s_short, MostBytes, cancellationToken).ConfigureAwait(false);
            string after;
            try
            {
                after = File.Exists(path) && new FileInfo(path).Length <= MostBytes ? await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false) : string.Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            // The line ends may differ between git and Windows: only what the text says matters here.
            changes.Add(new(path, before is { Success: true } ? before.Output.TrimStart('\uFEFF').ReplaceLineEndings("\n") : null, after.ReplaceLineEndings("\n")));
        }

        return changes;
    }

    // ------------------------------------------------------------ the folders

    /// <summary>The files of a branch go when its pull request is open, and the clone when no branch needs it.</summary>
    private async Task CleanAsync(MassUpgrade upgrade, UpgradeJob job)
    {
        var folder = upgrade.FolderOf(job);
        try
        {
            // Something the user wrote while it was being sent isn't in the pull request: the folder stays.
            var status = await git.RunAsync(folder, ["status", "--porcelain", "--untracked-files=no"], s_short, CancellationToken.None).ConfigureAwait(false);
            if (status is not { Success: true, Output.Length: 0 })
            {
                return;
            }

            // A new one written during the build is there too, and it can't be told from what the build made: nothing is deleted.
            if ((await NewFilesAsync(folder, CancellationToken.None).ConfigureAwait(false)).Keys.Where(IsMaybeMine).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } left)
            {
                Move(upgrade, job, job.State, $"{job.Message} Its folder stays: {left[0]}{(left.Count > 1 ? $" and {left.Count - 1} more aren't" : " isn't")} in the pull request.");
                return;
            }

            // The user may have committed something after what was sent, and git calls that clean.
            if (await HeadAsync(folder, "HEAD", CancellationToken.None).ConfigureAwait(false) != (job.PushedCommit ?? job.BaseCommit))
            {
                Move(upgrade, job, job.State, $"{job.Message} Its folder stays: it has commits that aren't in the pull request.");
                return;
            }

            if (job.IgnoredFiles.Where(f => File.Exists(Path.Combine(folder, f))).Order(StringComparer.Ordinal).FirstOrDefault() is { } ignored)
            {
                Move(upgrade, job, job.State, $"{job.Message} Its folder stays: git ignores {ignored}, and it isn't in the pull request.");
                return;
            }

            // The clone goes with the last folder, and with it the stashes and the other branches that the user made.
            var isLast = upgrade.Jobs.Where(j => j.Repository == job.Repository && j != job).All(j => j.IsOver && !Directory.Exists(upgrade.FolderOf(j)));
            if (isLast && (await GitAsync(folder, ["rev-list", "--max-count=1", "--all", "--not", "--remotes", .. job.PushedCommit is { } sent ? [sent] : Array.Empty<string>()], CancellationToken.None).ConfigureAwait(false)).Output.Trim().Length > 0)
            {
                Move(upgrade, job, job.State, $"{job.Message} Its folder stays: its clone has a stash or a branch that isn't on GitHub.");
                return;
            }

            await RemoveFolderAsync(upgrade, folder).ConfigureAwait(false);
            if (isLast)
            {
                DeleteFolder(upgrade, Path.GetDirectoryName(upgrade.CloneOf(job))!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UpgradeException)
        {
            // An editor has it open: it only takes room.
        }
    }

    private async Task RemoveFolderAsync(MassUpgrade upgrade, string folder)
    {
        DeleteFolder(upgrade, folder);
        var clone = Path.Combine(Path.GetDirectoryName(folder)!, ".clone");
        if (Directory.Exists(clone))
        {
            await git.RunAsync(clone, ["worktree", "prune"], s_short, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Everything this upgrade left on the disk, once the user said so.</summary>
    public static void DeleteAll(MassUpgrade upgrade)
    {
        ArgumentNullException.ThrowIfNull(upgrade);
        foreach (var repository in upgrade.Jobs.Select(j => Path.GetDirectoryName(upgrade.CloneOf(j))!).Distinct())
        {
            DeleteFolder(upgrade, repository);
        }

        File.Delete(Path.Combine(upgrade.Root, MassUpgrade.FileName));
        if (!Directory.EnumerateFileSystemEntries(upgrade.Root).Any())
        {
            Directory.Delete(upgrade.Root);
        }
    }

    private static void DeleteFolder(MassUpgrade upgrade, string folder)
    {
        if (!Path.GetFullPath(folder).StartsWith(Path.TrimEndingDirectorySeparator(upgrade.Root) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new IOException($"{folder} isn't a folder of this upgrade.");
        }

        if (!Directory.Exists(folder))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            // git marks its files as read-only, and Windows doesn't delete those. Links are left alone, not followed.
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(f => f.IsReadOnly))
            {
                file.IsReadOnly = false;
            }
        }

        Directory.Delete(folder, recursive: true);
    }
}
