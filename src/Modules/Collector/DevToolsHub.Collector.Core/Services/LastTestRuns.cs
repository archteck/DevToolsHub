using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Collector.Core.Services;

/// <summary>A test that failed and where: not its message, which can have anything in it.</summary>
public sealed class LastFailedTest
{
    public string Name { get; set; } = string.Empty;

    /// <summary>The test project's file, in full.</summary>
    public string Project { get; set; } = string.Empty;

    public string? File { get; set; }

    public int Line { get; set; }
}

/// <summary>How the last run of the tests of a solution went.</summary>
public sealed class LastTestRun
{
    public string Solution { get; set; } = string.Empty;

    public DateTimeOffset RanAt { get; set; }

    public int Passed { get; set; }

    public int Failed { get; set; }

    /// <summary>The first ones, when there are many.</summary>
    public List<LastFailedTest> Failures { get; set; } = [];
}

public sealed class LastTestRunList
{
    /// <summary>The newest first, one for each solution.</summary>
    public List<LastTestRun> Runs { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LastTestRunList))]
internal sealed partial class LastTestRunsJsonContext : JsonSerializerContext;

/// <summary>Keeps the last run of each solution in the settings, for the solution page.</summary>
public sealed class LastTestRuns(ISettingsStore settings)
{
    public const string SettingsId = "test-coverage-last-runs";
    public const int MostFailures = 100;
    private const int MostSolutions = 20;

    public LastTestRun? Of(string solution) => Load().Runs.Find(r => Workspace.SamePath(r.Solution, solution));

    public void Save(LastTestRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var list = Load();
        list.Runs.RemoveAll(r => Workspace.SamePath(r.Solution, run.Solution));
        run.Failures = [.. run.Failures.Take(MostFailures)];
        list.Runs = [run, .. list.Runs.Take(MostSolutions - 1)];
        settings.Save(SettingsId, list, LastTestRunsJsonContext.Default.LastTestRunList);
    }

    private LastTestRunList Load() => settings.Load(SettingsId, LastTestRunsJsonContext.Default.LastTestRunList) ?? new LastTestRunList();
}
