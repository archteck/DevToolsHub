using System.Runtime.InteropServices;
using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>
/// Decides how each SDK or runtime can be removed on this OS, using only what the machine has: folders the user
/// owns are deleted by the app, a Linux package is removed with the package manager that owns it, a Windows
/// install with the uninstaller Windows registered for it. Nothing is suggested that the machine can't run.
/// </summary>
public sealed class RemovalPlanner(OSPlatform os, Func<string, bool> canWrite, IInstallOwnerLookup? owners = null)
{
    public static RemovalPlanner ForCurrentMachine()
    {
        var os = CurrentOs();
        IInstallOwnerLookup? owners = null;
        if (OperatingSystem.IsWindows())
        {
            owners = WindowsUninstallLookup.ForCurrentMachine();
        }
        else if (os == OSPlatform.Linux)
        {
            owners = LinuxPackageLookup.ForCurrentMachine();
        }

        return new RemovalPlanner(os, FileSystemProbe.CanWriteTo, owners);
    }

    public RemovalPlan Plan(IEnumerable<RemovalTarget> targets, IEnumerable<InstalledSdk> installedSdks,
        IReadOnlyDictionary<DotnetVersion, IReadOnlyList<string>>? sdkUsage = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(installedSdks);
        var list = targets.ToList();
        var steps = list.Select(PlanOne).ToList();

        var warnings = new List<string>();
        var sdks = installedSdks.Select(s => s.Version).ToHashSet();
        var removedSdks = list.Where(t => t.Kind == ComponentKind.Sdk).Select(t => t.Version).ToHashSet();
        if (sdks.Count > 0 && sdks.All(removedSdks.Contains))
        {
            warnings.Add("This removes every installed SDK: dotnet build, run and test will stop working.");
        }

        if (sdkUsage is not null)
        {
            foreach (var version in removedSdks.Where(sdkUsage.ContainsKey).Order())
            {
                var files = sdkUsage[version];
                warnings.Add($"SDK {version} is what {files.Count} scanned global.json file(s) resolve to today, e.g. {files[0]}. " +
                             "They will roll forward to another SDK or fail.");
            }
        }

        return new RemovalPlan(steps, warnings);
    }

    private RemovalStep PlanOne(RemovalTarget target)
    {
        var dir = target.Directory;
        var owner = owners?.Find(target);

        if (owner?.Kind == InstallOwnerKind.LinuxPackage)
        {
            var command = LinuxPackageLookup.RemoveCommand(owner.Manager ?? "rpm", owner.Name);
            return new RemovalStep(target, false, command,
                $"Installed by the package {owner.Name}: remove the package, not the folder, or {owner.Manager} " +
                "will think it is still there. A package holds one version per channel.");
        }

        if (owner?.Kind == InstallOwnerKind.WindowsInstaller && owner.Uninstaller is { } uninstaller)
        {
            var hosting = owner.Name.Contains("Hosting", StringComparison.OrdinalIgnoreCase)
                ? " This is the Hosting Bundle: it removes the .NET and ASP.NET Core runtimes of this version together."
                : string.Empty;
            var visualStudio = owner.Name.Contains("Visual Studio", StringComparison.OrdinalIgnoreCase)
                ? " It came with Visual Studio, which may put it back: the Visual Studio Installer is the surer way."
                : string.Empty;
            return new RemovalStep(target, false, null,
                $"Listed in Installed apps as \"{owner.Name}\". The button starts Microsoft's uninstaller for it, " +
                "which asks for admin rights." + hosting + visualStudio,
                uninstaller);
        }

        var userOwned = canWrite(target.BasePath) && !(os == OSPlatform.Windows && IsUnderProgramFiles(dir));
        if (userOwned)
        {
            return new RemovalStep(target, true, null, "Your user owns this folder and no installer claims it: the app deletes it.");
        }

        if (os == OSPlatform.Windows)
        {
            return IsUnderProgramFiles(dir)
                ? new RemovalStep(target, false, null,
                    "Not listed in Installed apps: it usually came with Visual Studio. Remove it in the Visual Studio " +
                    "Installer (Modify > Individual components), or by updating Visual Studio.")
                : new RemovalStep(target, false, null,
                    "Your user can't change this folder and no installer claims it: delete it as an administrator.");
        }

        if (dir.StartsWith("/snap/", StringComparison.Ordinal))
        {
            return new RemovalStep(target, false, null,
                "Installed as a snap: snaps can't drop single versions. Remove the whole snap with snap remove if you no longer need it.");
        }

        // No package claims it: a copy made by hand or by an installer that keeps no records (the macOS .pkg).
        return new RemovalStep(target, false, $"sudo rm -rf {Quote(dir)}",
            os == OSPlatform.OSX
                ? "Installed for all users: deleting the folder with sudo is how Microsoft documents removal on macOS."
                : "No package owns this folder and it needs admin rights: delete it with sudo.");
    }

    private static bool IsUnderProgramFiles(string dir) =>
        dir.Contains(@"\Program Files", StringComparison.OrdinalIgnoreCase);

    private static string Quote(string path) => "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static OSPlatform CurrentOs() =>
        OperatingSystem.IsWindows() ? OSPlatform.Windows
        : OperatingSystem.IsMacOS() ? OSPlatform.OSX
        : OSPlatform.Linux;
}
