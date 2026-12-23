using DotnetStream = DevToolsHub.DotnetEnv.Core.Services.IDotnetCli;

namespace DevToolsHub.Repos.Core;

/// <param name="Restored">How many solutions or projects were restored.</param>
/// <param name="Problems">What stopped it: an error for each line, with its code.</param>
/// <param name="Output">All that dotnet wrote.</param>
public sealed record RestoreResult(bool Success, int Restored, IReadOnlyList<string> Problems, string Output);

/// <summary>Runs <c>dotnet restore</c> on everything a repository builds, to see that its versions and sources work.</summary>
public sealed class PackageRestore(DotnetStream dotnet)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(20);

    /// <param name="onLine">Each line as it is written, on any thread.</param>
    public async Task<RestoreResult> RunAsync(string repository, Action<string>? onLine = null, CancellationToken cancellationToken = default)
    {
        var targets = await Task.Run(() => PrChecker.Targets(repository, cancellationToken), cancellationToken).ConfigureAwait(false);

        // A filter (.slnf) is a part of a solution that is in the list already.
        var whole = targets.Where(t => !t.EndsWith(".slnf", StringComparison.OrdinalIgnoreCase)).ToList();
        if (whole.Count == 0)
        {
            return new RestoreResult(false, 0, ["No solution or project in this repository."], string.Empty);
        }

        var output = new List<string>();
        var problems = new List<string>();
        var restored = 0;
        foreach (var target in whole)
        {
            var lines = new List<string>();
            output.Add($"> dotnet restore {FolderWalker.Relative(repository, target)}");
            var exitCode = await dotnet.StreamAsync(Path.GetDirectoryName(target), ["restore", target], s_timeout, (line, _) =>
            {
                lines.Add(line);
                onLine?.Invoke(line);
            }, cancellationToken).ConfigureAwait(false);
            output.AddRange(lines);
            if (exitCode == 0)
            {
                restored++;
                continue;
            }

            var errors = PrCheckOutput.Messages(lines).Where(m => m.IsError).Select(m => $"{m.Code} {m.Text}".Trim()).ToList();
            problems.AddRange(errors.Count > 0 ? errors : [PrCheckOutput.Reason(lines, exitCode)]);
            if (exitCode == -1)
            {
                // No dotnet, or no answer: the others would end the same way.
                break;
            }
        }

        return new RestoreResult(restored == whole.Count, restored, [.. problems.Distinct(StringComparer.Ordinal)], string.Join('\n', output));
    }
}
