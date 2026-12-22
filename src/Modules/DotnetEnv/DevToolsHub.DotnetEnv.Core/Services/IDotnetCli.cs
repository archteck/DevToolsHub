namespace DevToolsHub.DotnetEnv.Core.Services;

public sealed record CliResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>What to show when the command failed: stderr, else stdout.</summary>
    public string Message => (string.IsNullOrWhiteSpace(Error) ? Output : Error).Trim();
}

/// <summary>Runs the <c>dotnet</c> CLI.</summary>
public interface IDotnetCli
{
    /// <summary>Full path of the dotnet executable that is used, or "dotnet" when it can't be found.</summary>
    string DotnetPath { get; }

    Task<CliResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default);

    /// <summary>
    /// Runs a command that can take minutes and hands over each line as it is written (true: from stderr), one at
    /// a time but on any thread. The exit code, or -1 when dotnet could not be started or ran out of time.
    /// </summary>
    Task<int> StreamAsync(string? workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout,
        Action<string, bool> onLine, CancellationToken ct = default);
}
