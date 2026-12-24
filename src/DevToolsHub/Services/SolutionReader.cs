using System.Globalization;
using System.Text;
using DevToolsHub.Collector.Core.Services;
using DevToolsHub.EfMigrations.Core.Models;
using DevToolsHub.EfMigrations.Core.Services;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Toolbox.Core;
using PackageInfo = DevToolsHub.Repos.Core.PackageInfo;
using ProjectScanner = DevToolsHub.EfMigrations.Core.Services.ProjectScanner;

namespace DevToolsHub.Services;

/// <summary>What the solution page looks at, in its order. Each one is a tool of the hub.</summary>
public enum SolutionCheck
{
    Migrations,
    Secrets,
    Packages,
    Injection,
    Endpoints,
    Settings,
    Tests,
    Support,
}

/// <summary>One thing to look at in a solution.</summary>
/// <param name="IsFirst">It fails, loses data or lets someone in: not only worth a look.</param>
/// <param name="Title">What it is about, short: a route, a package, a setting.</param>
/// <param name="Detail">Where it is and what is wrong, in one line.</param>
/// <param name="Why">What happens, and what to do about it.</param>
public sealed record SolutionFinding(SolutionCheck Check, bool IsFirst, string Title, string Detail, string Why)
{
    /// <summary>The project files it is about; empty when it is about the solution.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];

    /// <summary>The code or file to open, when there is one.</summary>
    public string? File { get; init; }

    public int Line { get; init; } = 1;

    /// <summary>What it is known by when the user marks it as fine; null when its tool has no such thing.</summary>
    public string? ReviewKey { get; init; }

    /// <summary>What its tool opens at.</summary>
    public string? Item { get; init; }

    public string? Part { get; init; }
}

public enum SolutionCheckState
{
    /// <summary>It was read: no findings means that nothing was found.</summary>
    Done,

    /// <summary>It needs the user: only the tool goes on the network, or runs the tests.</summary>
    NotRun,

    /// <summary>The solution has nothing of the kind.</summary>
    Nothing,

    /// <summary>It couldn't be read.</summary>
    Failed,
}

/// <param name="Note">When it ran, what it compares or what it couldn't read; empty when there is nothing to say.</param>
public sealed record SolutionCheckResult(SolutionCheck Check, SolutionCheckState State, string Note, IReadOnlyList<SolutionFinding> Findings)
{
    /// <summary>What wasn't read or isn't settled: with it, no findings isn't the same as fine.</summary>
    public string Unsettled { get; init; } = string.Empty;
}

/// <summary>
/// Runs the checks of the tools on the projects of one solution. It only reads files, and git: nothing is built, run or
/// changed, and nothing goes on the network. The checks of NuGet packages and Test coverage are the ones their tools did last.
/// </summary>
public sealed class SolutionReader(IGitRunner git, TimeProvider? clock = null, string? secretsRoot = null)
{
    private const string AppSettings = "appsettings.json";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The checks that are read here: the rest come from what their tools kept.</summary>
    public static IReadOnlyList<SolutionCheck> Read { get; } =
        [SolutionCheck.Migrations, SolutionCheck.Secrets, SolutionCheck.Injection, SolutionCheck.Endpoints, SolutionCheck.Settings, SolutionCheck.Support];

    /// <summary>
    /// Runs the wanted checks. <paramref name="onResult"/> gets each one as it ends, on any thread: the quick ones first, and
    /// then the ones that read all the code, which share it.
    /// </summary>
    public async Task ReadAsync(SolutionProjects solution, IReadOnlySet<SolutionCheck> wanted, Action<SolutionCheckResult> onResult, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(solution);
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(onResult);
        await Task.WhenAll(
            RunAsync(SolutionCheck.Support, () => Task.FromResult(Support(solution))),
            RunAsync(SolutionCheck.Secrets, () => SecretsAsync(solution, cancellationToken)),
            RunAsync(SolutionCheck.Migrations, () => MigrationsAsync(solution, cancellationToken))).ConfigureAwait(false);

        if (wanted.Contains(SolutionCheck.Settings) || wanted.Contains(SolutionCheck.Endpoints) || wanted.Contains(SolutionCheck.Injection))
        {
            var code = new Lazy<SolutionCode>(() =>
            {
                var loaded = SolutionCode.Load(solution.Projects, cancellationToken);
                loaded.ReadFiles(cancellationToken);
                return loaded;
            }, LazyThreadSafetyMode.None);
            await RunAsync(SolutionCheck.Settings, () => Task.FromResult(Settings(solution, code, cancellationToken))).ConfigureAwait(false);
            await RunAsync(SolutionCheck.Endpoints, () => Task.FromResult(Endpoints(code.Value, cancellationToken))).ConfigureAwait(false);
            await RunAsync(SolutionCheck.Injection, () => Task.FromResult(Injection(code.Value, cancellationToken))).ConfigureAwait(false);
        }

        Task RunAsync(SolutionCheck check, Func<Task<SolutionCheckResult>> read) => !wanted.Contains(check) ? Task.CompletedTask : Task.Run(async () =>
        {
            SolutionCheckResult result;
            try
            {
                result = await read().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AggregateException)
            {
                result = new SolutionCheckResult(check, SolutionCheckState.Failed, "Couldn't be read: " + ex.GetBaseException().Message, []);
            }

            cancellationToken.ThrowIfCancellationRequested();
            onResult(result);
        }, cancellationToken);
    }

    /// <summary>Changes when a file the checks read does, or another branch is checked out. The files themselves aren't opened.</summary>
    public static string Stamp(SolutionProjects solution, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(solution);
        var hash = new HashCode();
        var count = 0;
        foreach (var file in solution.Folders.SelectMany(f => FolderWalker.Files(f, IsRead, cancellationToken: cancellationToken)).Append(solution.Path))
        {
            var info = new FileInfo(file);
            hash.Add(file, StringComparer.Ordinal);
            hash.Add(info.Exists ? info.LastWriteTimeUtc.Ticks : 0);
            hash.Add(info.Exists ? info.Length : 0);
            count++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{count}:{hash.ToHashCode()}");
    }

    private static bool IsRead(string name) =>
        Path.GetExtension(name).ToUpperInvariant() is ".CS" or ".RAZOR" or ".CSHTML" or ".CSPROJ" or ".FSPROJ" or ".VBPROJ" or ".PROPS" or ".TARGETS"
        || SecretScanner.IsCandidate(name);

    // ------------------------------------------------------------ migrations

    private async Task<SolutionCheckResult> MigrationsAsync(SolutionProjects solution, CancellationToken cancellationToken)
    {
        var own = solution.Projects.ToHashSet(PathComparer);
        var contexts = solution.Folders.SelectMany(f => ProjectScanner.Scan(f, cancellationToken)).Where(p => own.Contains(p.ProjectPath)).DistinctBy(p => p.ProjectPath, PathComparer)
            .SelectMany(p => p.Contexts.Select(c => (Project: p, Context: c))).Where(c => c.Context.Migrations.Count > 0).ToList();
        if (contexts.Count == 0)
        {
            return new(SolutionCheck.Migrations, SolutionCheckState.Nothing, "No migrations here", []);
        }

        // The code doesn't say which ones a database has: the ones to look at are the ones still to be merged.
        var changes = await new ChangedCodeReader(git).ReadAsync(solution.Folder, cancellationToken).ConfigureAwait(false);
        var changed = changes.Files.Select(f => f.Path).ToHashSet(PathComparer);
        var findings = new List<SolutionFinding>();
        var read = 0;
        foreach (var (project, context) in contexts)
        {
            var compared = changes.Error is null && Abstractions.Workspace.IsIn(project.Directory, changes.Root);
            var pending = compared ? context.Migrations.Where(m => changed.Contains(m.CodePath ?? m.DesignerPath)).ToList() : [context.Migrations[^1]];
            read += pending.Count;
            if (pending.Count == 0)
            {
                continue;
            }

            foreach (var (migration, risk) in MigrationAnalyzer.ReadPlan(pending, down: false, MigrationAnalyzer.IsSqlServer(context), cancellationToken))
            {
                findings.Add(new SolutionFinding(SolutionCheck.Migrations, risk.Kind is RiskKind.DeletesData or RiskKind.ChangesData or RiskKind.MayFail,
                    $"{RiskText(risk.Kind)}: {risk.Subject}", $"{migration.Name} · {project.Name}", risk.Detail)
                {
                    Projects = [project.ProjectPath],
                    File = migration.CodePath ?? migration.DesignerPath,
                    Line = Math.Max(1, risk.Line),
                    Item = migration.CodePath ?? migration.DesignerPath,
                });
            }
        }

        var note = changes.Error is not null ? "The newest of each DbContext"
            : changes.Base.Length > 0 ? $"{(read == 0 ? "None new" : $"{read} new")} since {changes.Base}"
            : read == 0 ? "Nothing to commit" : $"{read} not committed";
        return new(SolutionCheck.Migrations, SolutionCheckState.Done, note, findings);
    }

    internal static string RiskText(RiskKind kind) => kind switch
    {
        RiskKind.DeletesData => "Deletes data",
        RiskKind.ChangesData => "Changes data",
        RiskKind.MayFail => "May fail",
        RiskKind.Blocks => "Blocks a table",
        _ => "Can't tell what it does",
    };

    // ------------------------------------------------------------ secrets

    private async Task<SolutionCheckResult> SecretsAsync(SolutionProjects solution, CancellationToken cancellationToken)
    {
        var found = solution.Folders.SelectMany(f => SecretScanner.Scan(f, cancellationToken)).Select(f => (Finding: f, Owner: solution.ProjectOf(f.File))).Where(f => !f.Owner.IsForeign).ToList();
        var marked = await new TrackedFiles(git).MarkAsync([.. found.Select(f => f.Finding)], cancellationToken).ConfigureAwait(false);
        var findings = marked.OrderByDescending(f => f.TrackedByGit == true).ThenBy(f => f.File, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Line).Select(f => new SolutionFinding(
            SolutionCheck.Secrets, f.TrackedByGit == true, f.Name, $"{FolderWalker.Relative(solution.Folder, f.File)}:{f.Line} · {(f.TrackedByGit == true ? "in git" : "not in git")}",
            $"{f.What} ({f.MaskedValue}). " + (f.TrackedByGit switch
            {
                true => "It is committed, so it is in the history: change the password or key, then take it out of the file.",
                false => "git doesn't keep the file, so it is only on this computer. User secrets is still a better place for it.",
                _ => "The file isn't in a git repository, or git couldn't tell.",
            }))
        {
            Projects = solution.ProjectOf(f.File).Project is { } project ? [project] : [],
            File = f.File,
            Line = f.Line,
            ReviewKey = ReviewedFindings.KeyOf(f),
            Item = ReviewedFindings.KeyOf(f),
        }).ToList();
        return new(SolutionCheck.Secrets, SolutionCheckState.Done, string.Empty, findings);
    }

    // ------------------------------------------------------------ settings

    private SolutionCheckResult Settings(SolutionProjects solution, Lazy<SolutionCode> code, CancellationToken cancellationToken)
    {
        var projects = solution.Projects.Select(p => (Project: p, File: Path.Combine(Path.GetDirectoryName(p)!, AppSettings))).Where(p => File.Exists(p.File)).ToList();
        if (projects.Count == 0)
        {
            return new(SolutionCheck.Settings, SolutionCheckState.Nothing, $"No {AppSettings} here", []);
        }

        var findings = new List<SolutionFinding>();
        var unread = 0;
        foreach (var (project, file) in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileNameWithoutExtension(project);
            var files = new List<SettingsFile>();
            var broken = false;
            foreach (var path in SettingsComparer.EnvironmentFilesNextTo(file).Prepend(file))
            {
                var read = SettingsFlattener.Flatten(File.ReadAllText(path));
                if (!read.Success)
                {
                    broken = true;
                    findings.Add(new SolutionFinding(SolutionCheck.Settings, true, Path.GetFileName(path), $"{name} · it isn't valid JSON", $"The app doesn't start with this file as it is: {read.Error}")
                    {
                        Projects = [project], File = path, Item = file,
                    });
                }

                files.Add(new SettingsFile(path == file ? null : SettingsComparer.EnvironmentOf(path), read.Entries));
            }

            if (broken)
            {
                continue;
            }

            var settings = code.Value.Settings(project, cancellationToken);
            unread += settings is null ? 1 : 0;
            var matrix = SettingsMatrix.Build(files[0].Entries, files[1..], [], settings?.Settings, settings is null ? null : CodeSettings.ThisMachine(project, secretsRoot),
                userSecrets: settings is null ? null : ProjectUserSecrets.Read(project, secretsRoot).Entries, isRead: settings is null ? null : ProjectUserSecrets.IsRead(project, settings));
            foreach (var row in matrix.Rows)
            {
                var missing = row.Cells.Select((c, i) => (c.State, Column: matrix.Columns[i])).Where(c => c.State is SettingCellState.Missing or SettingCellState.NotInFiles).ToList();
                var forgotten = row.Cells.Any(c => c.State == SettingCellState.OnlyUserSecret);
                if (missing.Count == 0 && !forgotten)
                {
                    continue;
                }

                var use = settings?.Of(row.Key);
                var place = use?.Reads.MaxBy(r => r.Need);
                var where = forgotten ? "only in your user secrets" : files.Count == 1 ? "not in the file" : missing.Count == files.Count - 1 ? "in none of the files" : $"not set for {List(missing.Select(c => c.Column))}";
                findings.Add(new SolutionFinding(SolutionCheck.Settings, false, row.Key, $"{name} · {where}",
                    (forgotten ? $"The code reads it, and no appsettings file has it, not even empty. {place?.Reason}".TrimEnd() : missing.Exists(c => c.State == SettingCellState.NotInFiles) ? $"The code reads it. {place?.Reason}".TrimEnd() : "Other environments set it; these don't, and neither does the base file.")
                    + " An environment variable, a key vault or the server itself may set it: this app can't see those.")
                {
                    Projects = [project],
                    File = place?.File ?? file,
                    Line = place?.Line ?? 1,
                    Item = file,
                    Part = row.Key,
                });
            }
        }

        return new(SolutionCheck.Settings, SolutionCheckState.Done, string.Empty, findings) { Unsettled = unread == 0 ? string.Empty : $"The code of {Count(unread, "project")} isn't read" };
    }

    // ------------------------------------------------------------ endpoints and dependency injection

    private static SolutionCheckResult Endpoints(SolutionCode code, CancellationToken cancellationToken)
    {
        var apps = code.Endpoints(cancellationToken);
        var findings = apps.SelectMany(a => a.Endpoints.Select(e => (App: a, Endpoint: e)))
            .Where(e => e.Endpoint.Access is EndpointAccess.NotDefined or EndpointAccess.BrowserOnly or EndpointAccess.Unknown).OrderBy(e => e.Endpoint.Access)
            .Select(e => new SolutionFinding(SolutionCheck.Endpoints, false, $"{e.Endpoint.Method} {e.Endpoint.Route}".Trim(),
                $"{e.App.Name} · {EndpointText(e.Endpoint.Access)}", Lines(e.Endpoint.Reasons.Prepend(AccessChipViewModel.Explain(e.Endpoint.Access)).Distinct(StringComparer.Ordinal)))
            {
                Projects = [e.App.ProjectPath],
                File = e.Endpoint.File,
                Line = e.Endpoint.Line,
                ReviewKey = EndpointRowViewModel.KeyOf(e.App, e.Endpoint),
                Item = EndpointRowViewModel.KeyOf(e.App, e.Endpoint),
            }).ToList();
        return apps.Count == 0 ? new(SolutionCheck.Endpoints, SolutionCheckState.Nothing, "No ASP.NET Core or Blazor app here", []) { Unsettled = NotRead(code) }
            : new(SolutionCheck.Endpoints, SolutionCheckState.Done, string.Empty, findings) { Unsettled = NotRead(code) };
    }

    private static string EndpointText(EndpointAccess access) => access switch
    {
        EndpointAccess.NotDefined => "no authorization defined",
        EndpointAccess.BrowserOnly => "only protected in the browser",
        _ => "can't tell what protects it",
    };

    private static SolutionCheckResult Injection(SolutionCode code, CancellationToken cancellationToken)
    {
        var apps = code.InjectionProblems(cancellationToken);
        var findings = apps.SelectMany(a => a.Services.Select(s => (App: a, Service: s))).Where(s => s.Service.State is InjectionState.Missing or InjectionState.Lifetime).OrderBy(s => s.Service.State)
            .Select(s => new SolutionFinding(SolutionCheck.Injection, true, s.Service.Service,
                $"{s.App.Name} · {(s.Service.State == InjectionState.Missing ? "nothing registers it" : "scoped, and a singleton keeps it")}",
                Lines(((string[])[InjectionChipViewModel.Explain(s.Service.State), .. s.Service.Reasons, .. s.Service.Fixes]).Distinct(StringComparer.Ordinal)))
            {
                Projects = [s.App.ProjectPath],
                File = s.Service.Place?.File,
                Line = s.Service.Place?.Line ?? 1,
                ReviewKey = InjectionRowViewModel.KeyOf(s.App, s.Service),
                Item = InjectionRowViewModel.KeyOf(s.App, s.Service),
            }).ToList();
        var unknown = apps.Sum(a => a.Services.Count(s => s.State == InjectionState.Unknown));
        var unsettled = List(new[] { unknown == 0 ? string.Empty : $"{unknown} the code doesn't settle", NotRead(code) }.Where(t => t.Length > 0));
        return apps.Count == 0 ? new(SolutionCheck.Injection, SolutionCheckState.Nothing, "No app that uses it here", []) { Unsettled = unsettled }
            : new(SolutionCheck.Injection, SolutionCheckState.Done, string.Empty, findings) { Unsettled = unsettled };
    }

    private static string NotRead(SolutionCode code) =>
        code.LegacyProjects.Count + code.NotRead.Count is var count and > 0 ? $"{Count(count, "project")} not read: .NET Framework, F# or Visual Basic" : string.Empty;

    // ------------------------------------------------------------ support

    private SolutionCheckResult Support(SolutionProjects solution)
    {
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        var projects = solution.Projects.Select(p => ProjectInventory.Read(p)).ToList();
        var unread = projects.Count(p => p.Error is not null || p.TargetFrameworks.Count == 0);
        var findings = projects.SelectMany(p => p.TargetFrameworks.Select(f => (Project: p, Framework: DotnetSupport.Describe(f, today))))
            .Where(p => p.Framework.State is SupportState.OutOfSupport or SupportState.EndingSoon)
            .GroupBy(p => p.Framework.Moniker, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.First().Framework.State == SupportState.OutOfSupport).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Framework, Projects: g.Select(p => p.Project).DistinctBy(p => p.Path, PathComparer).ToList()))
            .Select(g => new SolutionFinding(SolutionCheck.Support, g.Framework.State == SupportState.OutOfSupport, g.Framework.Name,
                $"{(g.Projects.Count == 1 ? g.Projects[0].Name : Count(g.Projects.Count, "project"))} · {char.ToLowerInvariant(g.Framework.StateText[0])}{g.Framework.StateText[1..]}",
                (g.Framework.State == SupportState.OutOfSupport ? "Microsoft no longer fixes its security problems." : "After that day Microsoft no longer fixes its security problems.")
                + $" .NET upgrade moves the projects to a newer one: {List(g.Projects.Take(8).Select(p => p.Name).Append(g.Projects.Count > 8 ? $"{g.Projects.Count - 8} more" : string.Empty).Where(n => n.Length > 0))}.")
            {
                Projects = [.. g.Projects.Select(p => p.Path)],
                File = g.Projects[0].Path,
                Item = g.Framework.Moniker,
            }).ToList();
        return new(SolutionCheck.Support, projects.Count == 0 ? SolutionCheckState.Nothing : SolutionCheckState.Done, projects.Count == 0 ? "No .NET project here" : string.Empty, findings)
        {
            Unsettled = unread == 0 ? string.Empty : $"The framework of {Count(unread, "project")} couldn't be read",
        };
    }

    // ------------------------------------------------------------ what the tools kept

    /// <summary>The vulnerable packages of the last check in NuGet packages, without the ones whose version changed since.</summary>
    public SolutionCheckResult Packages(SolutionProjects solution, PackageCheckResult? check)
    {
        ArgumentNullException.ThrowIfNull(solution);
        if (check is null || !solution.Projects.Any(p => Abstractions.Workspace.IsIn(p, check.Folder)))
        {
            return new(SolutionCheck.Packages, SolutionCheckState.NotRun, "Not checked yet", []);
        }

        if (check.Found is null)
        {
            return new(SolutionCheck.Packages, SolutionCheckState.NotRun, "Check them again", []);
        }

        var when = ViewModels.HomeViewModel.Ago(_clock.GetUtcNow() - check.CheckedAt);
        var versions = new Dictionary<string, IReadOnlyList<PackageInfo>>(PathComparer);
        var findings = new List<SolutionFinding>();
        foreach (var package in check.Found)
        {
            var projects = package.Projects.Where(p => solution.Projects.Contains(p, PathComparer) && Has(p, package)).ToList();
            if (projects.Count == 0)
            {
                continue;
            }

            findings.Add(new SolutionFinding(SolutionCheck.Packages, true, $"{package.Id} {package.Version}",
                $"{(projects.Count == 1 ? Path.GetFileNameWithoutExtension(projects[0]) : Count(projects.Count, "project"))} · {package.Severity.ToLowerInvariant()} vulnerability",
                package.ComesWith is { } other ? $"No project asks for it: it comes with {other}. Update that one, or add {package.Id} with a fixed version."
                    : "This version has a known vulnerability. NuGet packages has the versions to update to.")
            {
                Projects = projects,
                Item = package.Id,
            });
        }

        var outside = solution.Projects.Count(p => !Abstractions.Workspace.IsIn(p, check.Folder));
        return new(SolutionCheck.Packages, SolutionCheckState.Done, $"Checked {when}", findings)
        {
            Unsettled = List(new[]
            {
                check.NotChecked == 0 ? string.Empty : $"{Count(check.NotChecked, "package")} without an answer",
                outside == 0 ? string.Empty : $"{Count(outside, "project")} outside the folder that was checked",
            }.Where(t => t.Length > 0)),
        };

        // Updated since: the check is older than the file. What comes inside others can't be told from the files.
        bool Has(string project, FoundVulnerability package)
        {
            if (package.ComesWith is not null)
            {
                return true;
            }

            if (!versions.TryGetValue(project, out var now))
            {
                versions[project] = now = ProjectInventory.Read(project).Packages;
            }

            var version = now.FirstOrDefault(p => p.Id.Equals(package.Id, StringComparison.OrdinalIgnoreCase))?.Version;
            return version is null || version.Contains('$', StringComparison.Ordinal) || version.Contains(package.Version, StringComparison.OrdinalIgnoreCase)
                || package.Version.StartsWith(version, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The tests that failed in the last run of Test coverage.</summary>
    public SolutionCheckResult Tests(SolutionProjects solution, LastTestRun? run)
    {
        ArgumentNullException.ThrowIfNull(solution);
        if (run is null)
        {
            return new(SolutionCheck.Tests, SolutionCheckState.NotRun, "Not run here yet", []);
        }

        var findings = run.Failures.Where(f => solution.Path == solution.FullPath || solution.Projects.Contains(f.Project, PathComparer)).Select(f => new SolutionFinding(
            SolutionCheck.Tests, true, f.Name, $"{Path.GetFileNameWithoutExtension(f.Project)} · failed",
            "It failed in the last run of Test coverage. What it said isn't kept: run the tests again to read it.")
        {
            Projects = f.Project.Length == 0 ? [] : [f.Project],
            File = f.File,
            Line = Math.Max(1, f.Line),
            Item = solution.FullPath,
        }).ToList();
        return new(SolutionCheck.Tests, SolutionCheckState.Done, $"Ran {ViewModels.HomeViewModel.Ago(_clock.GetUtcNow() - run.RanAt)}", findings)
        {
            Unsettled = run.Failed > run.Failures.Count ? $"{run.Failed} failed in all" : string.Empty,
        };
    }

    /// <summary>What it is, and apart from it what the code says.</summary>
    private static string Lines(IEnumerable<string> lines) =>
        lines.ToList() is [var first, var second, .. var rest] ? string.Join(Environment.NewLine, [first, string.Empty, second, .. rest]) : lines.First();

    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private static string Count(int count, string one) => $"{count.ToString(CultureInfo.InvariantCulture)} {one}{(count == 1 ? string.Empty : "s")}";

    /// <summary>"A", "A and B", "A, B and C".</summary>
    private static string List(IEnumerable<string> names)
    {
        var all = names.ToList();
        var text = new StringBuilder();
        for (var i = 0; i < all.Count; i++)
        {
            text.Append(i == 0 ? string.Empty : i == all.Count - 1 ? " and " : ", ").Append(all[i]);
        }

        return text.ToString();
    }
}
