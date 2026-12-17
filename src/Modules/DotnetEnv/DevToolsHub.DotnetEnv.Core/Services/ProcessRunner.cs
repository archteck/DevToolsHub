using System.ComponentModel;
using System.Diagnostics;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>Runs a short system command and captures its output.</summary>
public static class ProcessRunner
{
    /// <summary>Null when the program isn't installed or doesn't finish in time.</summary>
    public static CliResult? Run(string fileName, IReadOnlyList<string> arguments, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo(fileName)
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

        start.Environment["LC_ALL"] = "C";
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeout ?? TimeSpan.FromSeconds(15)))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return new CliResult(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <summary>True when <paramref name="command"/> is a program on PATH.</summary>
    public static bool IsOnPath(string command)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var names = OperatingSystem.IsWindows() ? new[] { command + ".exe", command } : [command];
        return path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => names.Any(n => File.Exists(Path.Combine(dir.Trim('"'), n))));
    }
}
