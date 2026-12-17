using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>
/// Finds the Linux package that owns an SDK or runtime folder by asking dpkg, rpm or pacman, and picks the
/// package manager that is actually installed to remove it.
/// </summary>
public sealed class LinuxPackageLookup(
    Func<string, IReadOnlyList<string>, CliResult?> run,
    Func<string, bool> isOnPath) : IInstallOwnerLookup
{
    private static readonly string[] s_rpmFrontEnds = ["dnf", "zypper", "yum"];

    public static LinuxPackageLookup ForCurrentMachine() =>
        new((file, args) => ProcessRunner.Run(file, args), ProcessRunner.IsOnPath);

    public InstallOwner? Find(RemovalTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var dir = target.Directory;

        if (isOnPath("dpkg-query") && Owner(run("dpkg-query", ["-S", dir]), ParseDpkg) is { } deb)
        {
            return new InstallOwner(InstallOwnerKind.LinuxPackage, deb, isOnPath("apt") ? "apt" : "dpkg");
        }

        if (isOnPath("rpm") && Owner(run("rpm", ["-qf", "--queryformat", "%{NAME}\n", dir]), ParseName) is { } rpm)
        {
            var manager = s_rpmFrontEnds.FirstOrDefault(isOnPath) ?? "rpm";
            return new InstallOwner(InstallOwnerKind.LinuxPackage, rpm, manager);
        }

        if (isOnPath("pacman") && Owner(run("pacman", ["-Qoq", dir]), ParseName) is { } pkg)
        {
            return new InstallOwner(InstallOwnerKind.LinuxPackage, pkg, "pacman");
        }

        return null;
    }

    /// <summary>The command that removes <paramref name="package"/> with <paramref name="manager"/>.</summary>
    public static string RemoveCommand(string manager, string package) => manager switch
    {
        "apt" => $"sudo apt remove {package}",
        "dpkg" => $"sudo dpkg -r {package}",
        "dnf" => $"sudo dnf remove {package}",
        "yum" => $"sudo yum remove {package}",
        "zypper" => $"sudo zypper remove {package}",
        "pacman" => $"sudo pacman -R {package}",
        _ => $"sudo rpm -e {package}",
    };

    private static string? Owner(CliResult? result, Func<string, string?> parse) =>
        result is { Succeeded: true } ? parse(result.Output) : null;

    // "dotnet-sdk-10.0: /usr/lib/dotnet/sdk/10.0.116"; multi-arch names keep their ":amd64" suffix.
    internal static string? ParseDpkg(string output)
    {
        var line = FirstLine(output);
        var split = line?.IndexOf(": ", StringComparison.Ordinal) ?? -1;
        if (line is null || split <= 0)
        {
            return null;
        }

        var package = line[..split].Split(',')[0].Trim();
        return package.Length == 0 || package.Contains(' ', StringComparison.Ordinal) ? null : package;
    }

    // rpm and pacman print just the package name.
    internal static string? ParseName(string output)
    {
        var line = FirstLine(output);
        return line is null || line.Contains(' ', StringComparison.Ordinal) ? null : line;
    }

    private static string? FirstLine(string output) =>
        output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
}
