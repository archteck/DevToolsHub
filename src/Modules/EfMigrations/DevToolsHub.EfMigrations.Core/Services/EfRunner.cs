using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using ArchTeck.AppKit.Tools;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>How a command ended.</summary>
public sealed record RunResult(int ExitCode, IReadOnlyList<OutputLine> Lines, bool Cancelled)
{
    public bool Succeeded => ExitCode == 0 && !Cancelled;
}

/// <summary>Runs <c>dotnet</c> commands.</summary>
public interface IEfRunner
{
    /// <summary>Runs <paramref name="command"/>, passing each output line to <paramref name="onLine"/> as it comes.</summary>
    Task<RunResult> RunAsync(EfCommand command, Action<OutputLine>? onLine = null, CancellationToken ct = default);
}

/// <summary>Runs <c>dotnet</c> as a child process, found even when it isn't on the app's PATH.</summary>
public sealed class EfRunner : IEfRunner
{
    public async Task<RunResult> RunAsync(EfCommand command, Action<OutputLine>? onLine = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var lines = new List<OutputLine>();
        void Add(OutputLine line)
        {
            lock (lines)
            {
                lines.Add(line);
            }

            onLine?.Invoke(line);
        }

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Directory.Exists(command.WorkingDirectory) ? command.WorkingDirectory : Environment.CurrentDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in command.Arguments)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_FORCE_UTF8_ENCODING"] = "1";
        foreach (var (key, value) in command.Environment)
        {
            start.Environment[key] = value;
        }

        DotnetTools.Prepare(start);

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("dotnet didn't start.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Add(new OutputLine(OutputLevel.Error, $"Couldn't run dotnet: {ex.Message}. Is the .NET SDK installed?"));
            return new RunResult(-1, Snapshot(), false);
        }

        using (process)
        {
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    Add(EfOutput.ParseLine(e.Data, fromStandardError: false));
                }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    Add(EfOutput.ParseLine(e.Data, fromStandardError: true));
                }
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.StandardInput.Close();

            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Already gone.
                }

                Add(new OutputLine(OutputLevel.Warning, "Cancelled."));
                return new RunResult(-1, Snapshot(), true);
            }

            return new RunResult(process.ExitCode, Snapshot(), false);
        }

        List<OutputLine> Snapshot()
        {
            lock (lines)
            {
                return [.. lines];
            }
        }
    }
}
