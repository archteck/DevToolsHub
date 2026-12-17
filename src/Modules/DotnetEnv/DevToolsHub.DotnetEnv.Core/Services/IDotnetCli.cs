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
}
