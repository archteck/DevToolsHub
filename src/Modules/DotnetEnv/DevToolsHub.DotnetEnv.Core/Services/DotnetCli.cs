using System.ComponentModel;
using System.Diagnostics;
using ArchTeck.AppKit.Tools;

namespace DevToolsHub.DotnetEnv.Core.Services;

public sealed class DotnetCli : IDotnetCli
{
    public string DotnetPath => DotnetTools.ResolveDotnet();

    public async Task<CliResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (!string.IsNullOrEmpty(workingDirectory))
        {
            start.WorkingDirectory = workingDirectory;
        }

        // English, no banner, no telemetry: the output is parsed.
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        DotnetTools.Prepare(start);

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return new CliResult(-1, string.Empty, "Couldn't start dotnet.");
            }

            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }

            return new CliResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (Win32Exception ex)
        {
            return new CliResult(-1, string.Empty,
                $"dotnet was not found ({ex.Message}). Install .NET or add it to PATH.");
        }
    }
}
