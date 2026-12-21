using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace DevToolsHub.Repos.Core;

/// <summary>An editor installed here that can open a file at a line.</summary>
public sealed record CodeOpener(string Name, string Program, Func<string, int, IReadOnlyList<string>> Arguments)
{
    /// <summary>False when the editor didn't start.</summary>
    public bool Open(string file, int line)
    {
        var start = new ProcessStartInfo(Program) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in Arguments(file, line))
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            return false;
        }
    }

    private static string Text(int line) => line.ToString(CultureInfo.InvariantCulture);

    public static CodeOpener VisualStudio(string program) => new("Visual Studio", program, (f, l) => ["/Edit", f, "/Command", "Edit.GoTo " + Text(l)]);

    public static CodeOpener VsCode(string program) => new("VS Code", program, (f, l) => ["-g", $"{f}:{Text(l)}"]);

    public static CodeOpener Rider(string program) => new("Rider", program, (f, l) => ["--line", Text(l), f]);

    /// <summary>The editors found on this machine: Visual Studio, VS Code and Rider.</summary>
    public static IReadOnlyList<CodeOpener> Find()
    {
        var found = new List<CodeOpener>();
        if (OperatingSystem.IsWindows())
        {
            if (VisualStudioPath() is { } devenv)
            {
                found.Add(VisualStudio(devenv));
            }

            // code.cmd sits in "bin" under Code.exe: the program itself is run, so no shell reads the path.
            var code = OnPath("code.cmd") is { } cmd && Path.GetDirectoryName(Path.GetDirectoryName(cmd)) is { } home ? Path.Combine(home, "Code.exe") : null;
            code = First(code,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"));
            if (code is not null)
            {
                found.Add(VsCode(code));
            }

            if ((OnPath("rider64.exe") ?? RiderPath()) is { } rider)
            {
                found.Add(Rider(rider));
            }

            return found;
        }

        if (OnPath("code") is { } unixCode)
        {
            found.Add(VsCode(unixCode));
        }

        if (OnPath("rider") is { } unixRider)
        {
            found.Add(Rider(unixRider));
        }

        return found;
    }

    private static string? First(params string?[] paths) => paths.FirstOrDefault(p => p is not null && File.Exists(p));

    private static string? OnPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified).Select(p => Path.Combine(p, name)).FirstOrDefault(File.Exists);

    private static string? RiderPath()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "JetBrains");
        try
        {
            return Directory.Exists(folder)
                ? Directory.GetDirectories(folder, "*Rider*").OrderDescending(StringComparer.OrdinalIgnoreCase)
                    .Select(d => Path.Combine(d, "bin", "rider64.exe")).FirstOrDefault(File.Exists)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>vswhere, which every Visual Studio 2017 or later installs, says where the newest one is.</summary>
    private static string? VisualStudioPath()
    {
        var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere))
        {
            return null;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(vswhere, ["-latest", "-prerelease", "-property", "productPath"])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            });
            var path = process?.StandardOutput.ReadLine()?.Trim();
            return path is not null && File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            return null;
        }
    }
}
