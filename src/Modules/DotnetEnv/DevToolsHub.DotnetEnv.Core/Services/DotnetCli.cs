using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ArchTeck.AppKit.Tools;

namespace DevToolsHub.DotnetEnv.Core.Services;

public sealed class DotnetCli : IDotnetCli
{
    public string DotnetPath => DotnetTools.ResolveDotnet();

    public async Task<CliResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments,
        CancellationToken ct = default)
    {
        var start = StartInfo(workingDirectory, arguments);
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

    public async Task<int> StreamAsync(string? workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout,
        Action<string, bool> onLine, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(onLine);
        var start = StartInfo(workingDirectory, arguments);
        // With DOTNET_CLI_UI_LANGUAGE set, the CLI writes UTF-8 on Windows too.
        start.StandardOutputEncoding = Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;

        var gate = new Lock();
        void Report(string line, bool isError)
        {
            lock (gate)
            {
                onLine(line, isError);
            }
        }

        async Task PumpAsync(StreamReader reader, bool isError, CancellationToken token)
        {
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                Report(line, isError);
            }
        }

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                Report("Couldn't start dotnet.", true);
                return -1;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                await Task.WhenAll(
                    PumpAsync(process.StandardOutput, false, limit.Token),
                    PumpAsync(process.StandardError, true, limit.Token),
                    process.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
                return process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                ct.ThrowIfCancellationRequested();
                Report($"Stopped: no answer after {timeout.TotalMinutes:0} minutes.", true);
                return -1;
            }
        }
        catch (Win32Exception ex)
        {
            Report($"dotnet was not found ({ex.Message}). Install .NET or add it to PATH.", true);
            return -1;
        }
    }

    private static ProcessStartInfo StartInfo(string? workingDirectory, IReadOnlyList<string> arguments)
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
        // MSBuild leaves helper processes waiting for the next build: they would outlive the app.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        DotnetTools.Prepare(start);
        return start;
    }
}
