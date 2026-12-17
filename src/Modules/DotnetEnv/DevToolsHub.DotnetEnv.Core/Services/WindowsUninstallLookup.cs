using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using DevToolsHub.DotnetEnv.Core.Models;
using Microsoft.Win32;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>An entry under the registry's Uninstall keys: what Settings > Apps > Installed apps lists.</summary>
public sealed record UninstallEntry(string DisplayName, string? UninstallString, bool SystemComponent);

/// <summary>
/// Matches an SDK or runtime with its entry in Windows Installed apps (the .NET installers register one per
/// version), so the app can start Microsoft's own uninstaller for it. Uses only the registry: no extra tools.
/// </summary>
public sealed class WindowsUninstallLookup(Func<IReadOnlyList<UninstallEntry>> entries, string machineArchitecture)
    : IInstallOwnerLookup
{
    private readonly Lazy<IReadOnlyList<UninstallEntry>> _entries = new(entries);

    [SupportedOSPlatform("windows")]
    public static WindowsUninstallLookup ForCurrentMachine() =>
        new(ReadRegistry, RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    public InstallOwner? Find(RemovalTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        // A version under "Program Files (x86)" is the 32-bit install.
        var arch = target.Directory.Contains("(x86)", StringComparison.OrdinalIgnoreCase) ? "x86" : machineArchitecture;
        var version = Regex.Escape(target.Version.ToString());
        var patterns = target.Kind == ComponentKind.Sdk
            ? [$@"^Microsoft \.NET (Core )?SDK (- )?{version} \({arch}\)"]
            : target.Name switch
            {
                "Microsoft.NETCore.App" => new[] { $@"^Microsoft \.NET (Core )?Runtime - {version} \({arch}\)" },
                "Microsoft.AspNetCore.App" =>
                [
                    $@"^Microsoft ASP\.NET Core {version} - Shared Framework \({arch}\)",
                    // The Hosting Bundle installs it too on servers and IIS machines.
                    $@"^Microsoft \.NET (Core )?{version} - Windows Server Hosting",
                ],
                "Microsoft.WindowsDesktop.App" => [$@"^Microsoft Windows Desktop Runtime - {version} \({arch}\)"],
                _ => [],
            };

        foreach (var pattern in patterns)
        {
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            var entry = _entries.Value.FirstOrDefault(e =>
                !e.SystemComponent && !string.IsNullOrWhiteSpace(e.UninstallString) && regex.IsMatch(e.DisplayName));
            if (entry is not null && Uninstaller.Parse(entry.UninstallString, entry.DisplayName) is { } uninstaller)
            {
                return new InstallOwner(InstallOwnerKind.WindowsInstaller, entry.DisplayName, Uninstaller: uninstaller);
            }
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static List<UninstallEntry> ReadRegistry()
    {
        const string uninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var result = new List<UninstallEntry>();
        var sources = new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32), // .NET installer bundles register here
            (RegistryHive.CurrentUser, RegistryView.Default),
        };

        foreach (var (hive, view) in sources)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(uninstallKey);
                if (key is null)
                {
                    continue;
                }

                foreach (var name in key.GetSubKeyNames())
                {
                    using var sub = key.OpenSubKey(name);
                    if (sub?.GetValue("DisplayName") is not string displayName)
                    {
                        continue;
                    }

                    var system = sub.GetValue("SystemComponent") is int flag && flag == 1;
                    result.Add(new UninstallEntry(displayName, sub.GetValue("UninstallString") as string, system));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // A key we can't read just has no entries for us.
            }
        }

        return result;
    }
}
