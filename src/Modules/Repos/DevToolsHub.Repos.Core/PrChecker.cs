using System.Globalization;
using DotnetStream = DevToolsHub.DotnetEnv.Core.Services.IDotnetCli;

namespace DevToolsHub.Repos.Core;

/// <summary>What is checked before a pull request, in the order the results show.</summary>
public enum PrCheckKind
{
    Build,
    Tests,
    Format,
    Packages,
    Secrets,

    /// <summary>Settings the code reads that only the user secrets of this machine have.</summary>
    UserSecrets,
}

public enum PrCheckState
{
    Waiting,
    Running,
    Passed,

    /// <summary>Nothing that stops the pull request, but something to look at.</summary>
    Warnings,

    /// <summary>There is something to fix.</summary>
    Failed,

    /// <summary>It couldn't be checked: says nothing about the code, so it never counts as passed.</summary>
    NotRun,
}

/// <summary>One thing to fix: where it is, and a link when there is a page about it.</summary>
public sealed record PrFinding(string Title, string Detail, string? File = null, int? Line = null, bool IsWarning = false, string? Link = null)
{
    /// <summary>The package whose version a project of the repository sets, so NuGet packages can update it.</summary>
    public string? PackageId { get; init; }

    /// <summary>The project whose user secrets are the place for the value.</summary>
    public string? SecretsProject { get; init; }

    /// <summary>The appsettings.json that lacks the setting in the title, so Settings matrix can add it.</summary>
    public string? SettingsFile { get; init; }
}

public sealed record PrCheckResult(PrCheckKind Kind, PrCheckState State, string Summary)
{
    public IReadOnlyList<PrFinding> Findings { get; init; } = [];

    /// <summary>What the command wrote (its end, when it is very long).</summary>
    public string Output { get; init; } = string.Empty;

    public TimeSpan Duration { get; init; }
}

/// <param name="Target">The solution or project the dotnet checks run on; null when the repository has none.</param>
public sealed record PrCheckRequest(string Repository, string? Target, string Configuration, IReadOnlySet<PrCheckKind> Checks)
{
    /// <summary>The secrets that the user looked at and said are fine; null when there are none.</summary>
    public Func<SecretFinding, bool>? IsFine { get; init; }

    /// <summary>The folder of the user secrets of the current user; null when there is none.</summary>
    public string? SecretsRoot { get; init; }
}

/// <summary>Where the repository is: its branch, and the files that aren't committed (relative, with forward slashes).</summary>
public sealed record PrWorkTree(GitStatus Status, IReadOnlyDictionary<string, string> Uncommitted);

/// <summary>What <c>dotnet format</c> did.</summary>
/// <param name="Written">The files it changed, to undo them; null when it changed none.</param>
/// <param name="LastLine">The last line it wrote: why, when it failed.</param>
public sealed record FormatFix(bool Success, bool Stopped, FileBatch? Written, string LastLine, string Output);

/// <summary>The results, and the files of the repository that changed while the checks ran.</summary>
public sealed record PrCheckReport(IReadOnlyList<PrCheckResult> Results, IReadOnlyList<string> ChangedFiles);

/// <summary>
/// Runs on one repository what a pull request build usually does: build, tests, <c>dotnet format --verify-no-changes</c>,
/// packages with known vulnerabilities, forgotten secrets and settings left in the user secrets. A check only reads the code: nothing is fixed, committed or
/// pushed. bin and obj change, as in any build. <see cref="FixFormatAsync"/> is the one thing here that writes to the
/// code, and only runs when the user asks for it.
/// </summary>
public sealed class PrChecker(IGitRunner git, DotnetStream dotnet)
{
    /// <summary>The summary of test projects without a single test.</summary>
    internal const string NoTestsRan = "No tests ran.";

    private const int MaxLines = 200_000;
    private const int ShownLines = 5_000;
    private const int MaxFindings = 500;
    private static readonly TimeSpan s_gitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_commandTimeout = TimeSpan.FromMinutes(30);

    // Unlike a scan, this can't leave out a folder that is only usually not code, such as "Packages".
    private static readonly HashSet<string> s_notCode = new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", "node_modules" };

    private readonly DotnetStream _dotnet = dotnet;
    private readonly TrackedFiles _tracked = new(git);

    /// <summary>
    /// What can be built in a repository: its solutions, the ones nearest its root first, or its projects when it has
    /// no solution. A .sln next to a .slnx with the same name is left out.
    /// </summary>
    public static IReadOnlyList<string> Targets(string repository, CancellationToken cancellationToken = default)
    {
        var solutions = SolutionProjects.In(repository, cancellationToken);
        return solutions.Count > 0 ? solutions
            : [.. FolderWalker.Files(repository, ProjectInventory.IsProjectFile, cancellationToken: cancellationToken)
                .OrderBy(t => t.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(t => t, StringComparer.OrdinalIgnoreCase)];
    }

    private static bool HasExtension(string path, string extension) => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>The branch and what isn't committed, with a stamp of each file to see later if it changed. Null when git can't tell.</summary>
    public async Task<PrWorkTree?> WorkTreeAsync(string repository, CancellationToken cancellationToken = default)
    {
        var status = await git.RunAsync(repository, ["status", "--porcelain=v2", "--branch"], s_gitTimeout, cancellationToken).ConfigureAwait(false);
        var files = await git.RunAsync(repository, ["status", "--porcelain", "-z", "--no-renames", "--untracked-files=all"], s_gitTimeout, cancellationToken).ConfigureAwait(false);
        if (status is not { Success: true } || files is not { Success: true })
        {
            return null;
        }

        // "XY path": two letters of state and a space.
        return new PrWorkTree(GitStatus.Parse(status.Output), files.Output.Split('\0').Where(e => e.Length > 3)
            .DistinctBy(e => e[3..], StringComparer.Ordinal)
            .ToDictionary(e => e[3..], e => e[..2] + Stamp(Path.Combine(repository, e[3..])), StringComparer.Ordinal));
    }

    private static string Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? string.Create(CultureInfo.InvariantCulture, $"{file.Length}:{file.LastWriteTimeUtc.Ticks}") : string.Empty;
    }

    /// <summary>
    /// Runs the checks one after the other. <paramref name="onResult"/> gets each one when it starts and when it ends,
    /// <paramref name="onLine"/> what the command in progress writes; both on any thread.
    /// </summary>
    public async Task<PrCheckReport> RunAsync(PrCheckRequest request, Action<PrCheckResult>? onResult = null, Action<string>? onLine = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var run = new Run(this, request, onResult, onLine, cancellationToken);
        var before = await WorkTreeAsync(request.Repository, cancellationToken).ConfigureAwait(false);

        // The quickest first.
        if (request.Checks.Contains(PrCheckKind.Secrets))
        {
            await run.CheckAsync(PrCheckKind.Secrets, "Reading the configuration files...", run.SecretsAsync).ConfigureAwait(false);
        }

        if (request.Checks.Contains(PrCheckKind.UserSecrets))
        {
            await run.CheckAsync(PrCheckKind.UserSecrets, "Comparing the user secrets with the appsettings files...", run.UserSecretsAsync).ConfigureAwait(false);
        }

        await run.DotnetAsync().ConfigureAwait(false);

        var after = before is null ? null : await WorkTreeAsync(request.Repository, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> changed = before is null || after is null ? []
            : [.. after.Uncommitted.Where(f => before.Uncommitted.GetValueOrDefault(f.Key) != f.Value).Select(f => f.Key)
                .Concat(before.Uncommitted.Keys.Where(f => !after.Uncommitted.ContainsKey(f))).Order(StringComparer.OrdinalIgnoreCase)];
        return new PrCheckReport([.. run.Results.OrderBy(r => r.Kind)], changed);
    }

    /// <summary>
    /// Runs <c>dotnet format</c> on the solution the check used. Files it changes can be put back with the batch, also when
    /// it failed or was stopped halfway.
    /// </summary>
    /// <param name="listed">The files the check found, in case one is outside the repository's folder.</param>
    public async Task<FormatFix> FixFormatAsync(string repository, string target, IEnumerable<string> listed, Action<string>? onLine = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listed);
        var before = await Task.Run(() => ReadCode(repository, listed, cancellationToken), cancellationToken).ConfigureAwait(false);
        var lines = new List<string>();
        string[] arguments = ["format", target, "--no-restore", "--verbosity", "normal"];
        var exitCode = -1;
        var stopped = false;
        try
        {
            exitCode = await _dotnet.StreamAsync(Path.GetDirectoryName(target), arguments, s_commandTimeout, (line, _) =>
            {
                if (lines.Count < MaxLines)
                {
                    lines.Add(line);
                }

                onLine?.Invoke(line);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            stopped = true;
        }

        var output = new CommandOutput(exitCode, lines, CommandLine(arguments));
        var written = await Task.Run(() => FileBatch.FromChanged(before), CancellationToken.None).ConfigureAwait(false);
        return new FormatFix(output.Success, stopped, written, output.LastLine, output.Shown);
    }

    /// <summary>The code dotnet format may write to, as it is now: not every rule says beforehand which files it touches.</summary>
    private static Dictionary<string, byte[]> ReadCode(string repository, IEnumerable<string> listed, CancellationToken cancellationToken)
    {
        var code = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in FolderWalker.Files(repository, n => HasExtension(n, ".cs") || HasExtension(n, ".vb"), s_notCode, int.MaxValue, cancellationToken)
                     .Concat(listed.Select(Path.GetFullPath).Where(File.Exists)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!code.ContainsKey(path))
            {
                code.Add(path, File.ReadAllBytes(path));
            }
        }

        return code;
    }

    private static string CommandLine(IEnumerable<string> arguments) =>
        "dotnet " + string.Join(' ', arguments.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a));

    /// <summary>Everything ticked was checked, and nothing has to be fixed.</summary>
    public static bool IsReady(IReadOnlyCollection<PrCheckResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        return results.Count > 0 && results.All(r => r.State is PrCheckState.Passed or PrCheckState.Warnings);
    }

    /// <summary>One run: its results so far, and what the checks after it need to know.</summary>
    private sealed class Run(PrChecker owner, PrCheckRequest request, Action<PrCheckResult>? onResult, Action<string>? onLine, CancellationToken cancellationToken)
    {
        private static readonly PrCheckKind[] s_dotnetChecks = [PrCheckKind.Build, PrCheckKind.Tests, PrCheckKind.Format, PrCheckKind.Packages];

        private readonly string _folder = Path.GetDirectoryName(request.Target) ?? request.Repository;
        private IReadOnlyList<ProjectInfo> _projects = [];
        private bool _built;

        public List<PrCheckResult> Results { get; } = [];

        private string Target => request.Target!;

        private bool Wants(PrCheckKind kind) => request.Checks.Contains(kind);

        public async Task CheckAsync(PrCheckKind kind, string doing, Func<Task<PrCheckResult>> check)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onResult?.Invoke(new PrCheckResult(kind, PrCheckState.Running, doing));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = await check().ConfigureAwait(false);
            Add(result with { Duration = clock.Elapsed });
        }

        private void Add(PrCheckResult result)
        {
            Results.Add(result);
            onResult?.Invoke(result);
        }

        public async Task<PrCheckResult> SecretsAsync()
        {
            var found = await Task.Run(() => SecretScanner.Scan(request.Repository, cancellationToken), cancellationToken).ConfigureAwait(false);
            found = await owner._tracked.MarkAsync(found, cancellationToken).ConfigureAwait(false);

            var all = found.Count;
            found = request.IsFine is { } isFine ? [.. found.Where(f => !isFine(f))] : found;
            var fine = all - found.Count;

            // A file git ignores doesn't go in a pull request; a new one does, as soon as it is added.
            var ignored = found.Where(f => f.TrackedByGit == false).Select(f => f.File).ToHashSet(StringComparer.Ordinal);
            foreach (var repository in found.Where(f => f.TrackedByGit == false).Select(f => f.Repository!).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var others = await owner.UntrackedAsync(repository, cancellationToken).ConfigureAwait(false);
                ignored.RemoveWhere(f => others is null || others.Contains(Path.GetRelativePath(repository, f).Replace('\\', '/')));
            }

            var counted = found.Where(f => !ignored.Contains(f.File)).ToList();
            var left = found.Count - counted.Count;
            var note = left > 0 ? $" {Count(left, "more")} in files git ignores: they don't go in the pull request." : string.Empty;
            note += fine > 0 ? $" {fine} marked as fine in Forgotten secrets." : string.Empty;
            return counted.Count == 0
                ? new PrCheckResult(PrCheckKind.Secrets, PrCheckState.Passed, "No password, key or token in the configuration files." + note)
                : new PrCheckResult(PrCheckKind.Secrets, PrCheckState.Failed, $"{Count(counted.Count, "possible secret")} in {Count(counted.Select(f => f.File).Distinct().Count(), "file")}." + note)
                {
                    Findings = [.. counted.Select(f => new PrFinding(f.What, $"{f.Name}: {f.MaskedValue}. " + (f.TrackedByGit == true
                        ? "If it was ever pushed, change it: it stays in the history."
                        : "The file is new: take the value out before you add it."), f.File, f.Line) { SecretsProject = SecretScanner.SecretsProjectOf(f.File) }).Take(MaxFindings)],
                };
        }

        /// <summary>By name only: a value never leaves the user secrets.</summary>
        public async Task<PrCheckResult> UserSecretsAsync()
        {
            var checkedProjects = await Task.Run(() => FolderWalker.Files(request.Repository, n => HasExtension(n, ".csproj"), cancellationToken: cancellationToken)
                .Select(p => (Path: p, Result: ProjectUserSecrets.Check(p, request.SecretsRoot, cancellationToken)))
                .Where(p => p.Result is not null).ToList(), cancellationToken).ConfigureAwait(false);
            var findings = checkedProjects.SelectMany(p => p.Result!.Forgotten.Select(f => new PrFinding(f.Key,
                $"{Path.GetFileNameWithoutExtension(p.Path)} reads it, and only your user secrets have it. {char.ToUpperInvariant(f.Read.Reason[0])}{f.Read.Reason[1..]}. "
                + (f.IsSure ? "Add it to an appsettings file, with an empty value." : "It may be on purpose: the code has a default, or gets settings from somewhere this app can't read."),
                f.Read.File, f.Read.Line, !f.IsSure) { SettingsFile = ProjectUserSecrets.SettingsFileOf(p.Path) })).OrderBy(f => f.IsWarning).ToList();
            var problems = checkedProjects.Where(p => p.Result!.Error is not null)
                .Select(p => new PrFinding($"{Path.GetFileNameWithoutExtension(p.Path)} couldn't be checked", p.Result!.Error!, p.Path)).ToList();
            var (state, summary) = findings.Exists(f => !f.IsWarning) || (findings.Count > 0 && problems.Count == 0)
                ? (findings.Exists(f => !f.IsWarning) ? PrCheckState.Failed : PrCheckState.Warnings,
                    $"{Count(findings.Count, "setting")} the code reads {(findings.Count == 1 ? "is" : "are")} only in your user secrets.")
                : problems.Count > 0 ? (PrCheckState.NotRun, $"{Count(problems.Count, "project")} couldn't be checked.")
                : (PrCheckState.Passed, checkedProjects.Count == 0 ? "No project here has user secrets to compare." : "The appsettings files have every user secret the code reads.");
            return new PrCheckResult(PrCheckKind.UserSecrets, state, summary) { Findings = [.. findings.Concat(problems).Take(MaxFindings)] };
        }

        public async Task DotnetAsync()
        {
            var wanted = s_dotnetChecks.Where(Wants).ToList();
            if (wanted.Count == 0)
            {
                return;
            }

            if (request.Target is null)
            {
                Skip(wanted, "No solution or project in this repository.");
                return;
            }

            _projects = await Task.Run(() => ProjectInventory.Scan(request.Repository, cancellationToken), cancellationToken).ConfigureAwait(false);

            // Restored once, for all of them. With lock files, a stale one is an error instead of being rewritten.
            onResult?.Invoke(new PrCheckResult(wanted[0], PrCheckState.Running, "Restoring the packages..."));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var restore = await DotnetAsync(["restore", Target, "-p:RestoreLockedMode=true"]).ConfigureAwait(false);
            if (restore.CouldNotRun)
            {
                Skip(wanted, restore.LastLine);
                return;
            }

            if (!restore.Success)
            {
                var problems = Errors(restore);
                foreach (var kind in wanted.Where(k => k != PrCheckKind.Packages))
                {
                    Add(new PrCheckResult(kind, kind == PrCheckKind.Build ? PrCheckState.Failed : PrCheckState.NotRun,
                        kind == PrCheckKind.Build ? "The packages couldn't be restored." : "Needs the packages, and they couldn't be restored.")
                    {
                        Findings = kind == PrCheckKind.Build || !Wants(PrCheckKind.Build) ? problems : [],
                        Output = restore.Shown,
                        Duration = kind == wanted[0] ? clock.Elapsed : TimeSpan.Zero,
                    });
                }
            }
            else
            {
                if (Wants(PrCheckKind.Build))
                {
                    await CheckAsync(PrCheckKind.Build, "Building...", BuildAsync).ConfigureAwait(false);
                }

                if (Wants(PrCheckKind.Tests))
                {
                    await CheckAsync(PrCheckKind.Tests, "Running the tests...", TestsAsync).ConfigureAwait(false);
                }

                if (Wants(PrCheckKind.Format))
                {
                    await CheckAsync(PrCheckKind.Format, "Comparing the code with the .editorconfig...", FormatAsync).ConfigureAwait(false);
                }
            }

            if (Wants(PrCheckKind.Packages))
            {
                await CheckAsync(PrCheckKind.Packages, "Asking the NuGet feeds...", PackagesAsync).ConfigureAwait(false);
            }
        }

        private void Skip(IEnumerable<PrCheckKind> kinds, string why)
        {
            foreach (var kind in kinds)
            {
                Add(new PrCheckResult(kind, PrCheckState.NotRun, why));
            }
        }

        private async Task<PrCheckResult> BuildAsync()
        {
            // Everything again, as the pull request build does: a project that is up to date doesn't repeat its warnings.
            var build = await DotnetAsync(["build", Target, "--no-restore", "--no-incremental", "-c", request.Configuration]).ConfigureAwait(false);
            if (build.CouldNotRun)
            {
                return NotRun(PrCheckKind.Build, build);
            }

            // NuGet's audit warnings are the packages check's, when it runs too.
            var warnings = PrCheckOutput.Messages(build.Lines).Where(m => !m.IsError && !(Wants(PrCheckKind.Packages) && IsAudit(m))).ToList();
            var shown = warnings.Select(ToFinding);
            if (!build.Success)
            {
                var errors = Errors(build);
                return new PrCheckResult(PrCheckKind.Build, PrCheckState.Failed, $"{Count(errors.Count, "error")}." + OldProjectsNote())
                {
                    Findings = [.. errors.Concat(shown).Take(MaxFindings)],
                    Output = build.Shown,
                };
            }

            _built = true;
            return new PrCheckResult(PrCheckKind.Build, warnings.Count > 0 ? PrCheckState.Warnings : PrCheckState.Passed,
                warnings.Count > 0 ? $"Builds, with {Count(warnings.Count, "warning")}." : "Builds without warnings.")
            {
                Findings = [.. shown.Take(MaxFindings)],
                Output = build.Shown,
            };
        }

        private static bool IsAudit(BuildMessage message) => message.Code is "NU1901" or "NU1902" or "NU1903" or "NU1904";

        /// <summary>The dotnet command can't build most .NET Framework projects: says so instead of blaming the code.</summary>
        private string OldProjectsNote()
        {
            var old = _projects.Where(p => !p.SdkStyle && p.Error is null).Select(p => p.Name).ToList();
            return old.Count == 0 ? string.Empty
                : $" The repository has old-style projects ({string.Join(", ", old.Take(3))}{(old.Count > 3 ? "..." : string.Empty)}), and dotnet may not be able to build them: try in Visual Studio.";
        }

        private async Task<PrCheckResult> TestsAsync()
        {
            if (!_projects.Any(p => p.IsTestProject))
            {
                return new PrCheckResult(PrCheckKind.Tests, PrCheckState.NotRun, "No test project in this repository.");
            }

            if (Wants(PrCheckKind.Build) && !_built)
            {
                return new PrCheckResult(PrCheckKind.Tests, PrCheckState.NotRun, "Needs a build without errors.");
            }

            var platform = UsesTestingPlatform(_folder);
            string[] target = platform ? [SolutionProjects.IsSolution(Target) ? "--solution" : "--project", Target] : [Target];
            var test = await DotnetAsync(["test", .. target, _built ? "--no-build" : "--no-restore", "-c", request.Configuration]).ConfigureAwait(false);
            if (test.CouldNotRun)
            {
                return NotRun(PrCheckKind.Tests, test);
            }

            var summary = PrCheckOutput.Tests(test.Lines, platform);
            if (summary.Total == 0 && (test.Success || test.Lines.Any(l => l.Contains("Zero tests ran", StringComparison.OrdinalIgnoreCase))))
            {
                return new PrCheckResult(PrCheckKind.Tests, PrCheckState.NotRun, NoTestsRan) { Output = test.Shown };
            }

            var skipped = summary.Skipped > 0 ? $", {summary.Skipped} skipped" : string.Empty;
            if (test.Success)
            {
                return new PrCheckResult(PrCheckKind.Tests, PrCheckState.Passed, $"{Count(summary.Passed, "test")} passed{skipped}.") { Output = test.Shown };
            }

            IReadOnlyList<PrFinding> findings = summary.Failures.Count > 0
                ? [.. summary.Failures.Select(f => new PrFinding(f.Name, f.Message, f.File, f.Line)).Take(MaxFindings)]
                : Errors(test);
            return new PrCheckResult(PrCheckKind.Tests, PrCheckState.Failed,
                summary.Failed > 0 ? $"{Count(summary.Failed, "test")} failed, {summary.Passed} passed{skipped}." : "The test run failed.")
            {
                Findings = findings,
                Output = test.Shown,
            };
        }

        private async Task<PrCheckResult> FormatAsync()
        {
            var format = await DotnetAsync(["format", Target, "--verify-no-changes", "--no-restore"]).ConfigureAwait(false);
            if (format.CouldNotRun)
            {
                return NotRun(PrCheckKind.Format, format);
            }

            if (format.Success)
            {
                return new PrCheckResult(PrCheckKind.Format, PrCheckState.Passed, "The code follows its formatting rules.") { Output = format.Shown };
            }

            var files = PrCheckOutput.Messages(format.Lines).Where(m => m.File is not null).GroupBy(m => m.File!, StringComparer.Ordinal).ToList();
            if (files.Count == 0)
            {
                return NotRun(PrCheckKind.Format, format);
            }

            return new PrCheckResult(PrCheckKind.Format, PrCheckState.Failed, $"{Count(files.Count, "file")} to format.")
            {
                // One row for a file: a badly indented one has a message for every line.
                Findings = [.. files.OrderByDescending(f => f.Count()).Select(f => new PrFinding(
                    Path.GetFileName(f.Key),
                    $"{Count(f.Count(), "place")}: " + string.Join(" · ", f.Select(m => m.Code == "WHITESPACE" ? "spaces and line breaks" : $"{m.Code} {m.Text}").Distinct(StringComparer.Ordinal).Take(3)),
                    f.Key, f.Min(m => m.Line))).Take(MaxFindings)],
                Output = format.Shown,
            };
        }

        private async Task<PrCheckResult> PackagesAsync()
        {
            var list = await DotnetAsync(["list", Target, "package", "--vulnerable", "--include-transitive", "--format", "json"]).ConfigureAwait(false);
            if (list.CouldNotRun || PrCheckOutput.Vulnerabilities(string.Join('\n', list.Lines)) is not { } report)
            {
                return NotRun(PrCheckKind.Packages, list);
            }

            var findings = report.Packages.Select(p => new PrFinding($"{p.Id} {p.Version} · {p.Severity}",
                $"{(p.IsTransitive ? "Comes with another package in" : "In")} {string.Join(", ", p.Projects)}.{(p.IsTransitive ? " No project sets its version: update the package that brings it." : string.Empty)}" + (p.Advisories.Count > 1 ? $" {p.Advisories.Count} advisories." : string.Empty),
                Link: p.Advisories.Count > 0 ? p.Advisories[0] : null) { PackageId = p.IsTransitive ? null : p.Id }).ToList();
            if (findings.Count > 0)
            {
                return new PrCheckResult(PrCheckKind.Packages, PrCheckState.Failed, $"{Count(findings.Count, "package")} with a known vulnerability.")
                {
                    Findings = findings,
                    Output = list.Shown,
                };
            }

            // No answer about a project isn't a good answer.
            if (report.Problems.Count > 0 || !list.Success)
            {
                return new PrCheckResult(PrCheckKind.Packages, PrCheckState.NotRun, "Some projects couldn't be checked.")
                {
                    Findings = [.. report.Problems.Select(p => new PrFinding(p, string.Empty)).Take(MaxFindings)],
                    Output = list.Shown,
                };
            }

            return report.Sources.Any(s => s.Contains("api.nuget.org", StringComparison.OrdinalIgnoreCase))
                ? new PrCheckResult(PrCheckKind.Packages, PrCheckState.Passed, "No known vulnerabilities, by nuget.org's list.") { Output = list.Shown }
                : new PrCheckResult(PrCheckKind.Packages, PrCheckState.Warnings, "None reported, but nuget.org isn't one of the sources and other feeds may have no list of vulnerabilities.") { Output = list.Shown };
        }

        private static PrCheckResult NotRun(PrCheckKind kind, CommandOutput output) =>
            new(kind, PrCheckState.NotRun, "Couldn't check: " + output.LastLine) { Output = output.Shown };

        /// <summary>The errors of a command that failed; without any it can be read, the end of what it wrote.</summary>
        private static List<PrFinding> Errors(CommandOutput output)
        {
            var errors = PrCheckOutput.Messages(output.Lines).Where(m => m.IsError).Select(ToFinding).Take(MaxFindings).ToList();
            return errors.Count > 0 ? errors
                : [new PrFinding(output.LastLine, string.Join('\n', output.Lines.Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(8).SkipLast(1)))];
        }

        private static PrFinding ToFinding(BuildMessage message) =>
            new(message.Code.Length > 0 ? message.Code : "Error", message.Text, message.File, message.Line, !message.IsError);

        private async Task<CommandOutput> DotnetAsync(IReadOnlyList<string> arguments)
        {
            var lines = new List<string>();
            var exitCode = await owner._dotnet.StreamAsync(_folder, arguments, s_commandTimeout, (line, _) =>
            {
                if (lines.Count == MaxLines)
                {
                    // The totals and errors are at the end.
                    lines.RemoveRange(0, MaxLines / 2);
                }

                lines.Add(line);
                onLine?.Invoke(line);
            }, cancellationToken).ConfigureAwait(false);
            return new CommandOutput(exitCode, lines, CommandLine(arguments));
        }
    }

    private sealed record CommandOutput(int ExitCode, IReadOnlyList<string> Lines, string Command)
    {
        public bool Success => ExitCode == 0;

        /// <summary>dotnet isn't installed, or ran out of time.</summary>
        public bool CouldNotRun => ExitCode == -1;

        public string LastLine => PrCheckOutput.Reason(Lines, ExitCode);

        public string Shown => $"> {Command}\n" + (Lines.Count > ShownLines ? $"(the last {ShownLines} lines)\n" : string.Empty) + string.Join('\n', Lines.TakeLast(ShownLines));
    }

    /// <summary>The new files git doesn't ignore, or null when git can't tell.</summary>
    private async Task<HashSet<string>?> UntrackedAsync(string repository, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(repository, ["ls-files", "--others", "--exclude-standard", "-z"], s_gitTimeout, cancellationToken).ConfigureAwait(false);
        return result is { Success: true } ? new HashSet<string>(result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal) : null;
    }

    /// <summary>The nearest global.json, from the folder up, says whether <c>dotnet test</c> runs on Microsoft.Testing.Platform.</summary>
    internal static bool UsesTestingPlatform(string folder)
    {
        for (var current = folder; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            var path = Path.Combine(current, "global.json");
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                return CentralPackages.ReadGlobalJson(File.ReadAllText(path)).MicrosoftTestingPlatform;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        return false;
    }

    private static string Count(int count, string noun) => count == 1 || noun == "more" ? $"{count} {noun}" : $"{count} {noun}s";
}
