using System.Runtime.InteropServices;
using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public class RemovalPlannerTests
{
    private static RemovalTarget Sdk(string version, string basePath) =>
        new(ComponentKind.Sdk, "Microsoft.NET.Sdk", DotnetVersion.Parse(version), basePath);

    private static RemovalTarget Runtime(string name, string version, string basePath) =>
        new(ComponentKind.Runtime, name, DotnetVersion.Parse(version), basePath);

    private sealed class FakeOwners(Func<RemovalTarget, InstallOwner?> find) : IInstallOwnerLookup
    {
        public InstallOwner? Find(RemovalTarget target) => find(target);
    }

    [Fact]
    public void UserOwnedFoldersAreDeletedByTheApp()
    {
        var planner = new RemovalPlanner(OSPlatform.Linux, _ => true, new FakeOwners(_ => null));
        var step = planner.Plan([Sdk("10.0.100", "/home/me/.dotnet/sdk")], []).Steps.Single();
        Assert.True(step.CanDeleteDirectly);
        Assert.Null(step.Command);
    }

    [Fact]
    public void LinuxPackagesUseTheManagerThatOwnsThem()
    {
        // Even when root runs the app, a package's files are left to the package manager.
        var owners = new FakeOwners(t => t.Kind == ComponentKind.Sdk
            ? new InstallOwner(InstallOwnerKind.LinuxPackage, "dotnet-sdk-10.0", "apt")
            : new InstallOwner(InstallOwnerKind.LinuxPackage, "aspnetcore-runtime-8.0", "dnf"));
        var planner = new RemovalPlanner(OSPlatform.Linux, _ => true, owners);

        var plan = planner.Plan(
        [
            Sdk("10.0.116", "/usr/lib/dotnet/sdk"),
            Runtime("Microsoft.AspNetCore.App", "8.0.22", "/usr/lib64/dotnet/shared/Microsoft.AspNetCore.App"),
        ], []);

        Assert.All(plan.Steps, s => Assert.False(s.CanDeleteDirectly));
        Assert.Equal("sudo apt remove dotnet-sdk-10.0", plan.Steps[0].Command);
        Assert.Equal("sudo dnf remove aspnetcore-runtime-8.0", plan.Steps[1].Command);
    }

    [Fact]
    public void LinuxFolderNoPackageOwnsNeedsSudoRm()
    {
        var planner = new RemovalPlanner(OSPlatform.Linux, _ => false, new FakeOwners(_ => null));
        var step = planner.Plan([Sdk("8.0.404", "/opt/dot net/sdk")], []).Steps.Single();
        Assert.Equal("sudo rm -rf '/opt/dot net/sdk/8.0.404'", step.Command);
    }

    [Fact]
    public void SnapsGetNoCommand()
    {
        var planner = new RemovalPlanner(OSPlatform.Linux, _ => false, new FakeOwners(_ => null));
        var step = planner.Plan([Sdk("8.0.404", "/snap/dotnet-sdk/current/sdk")], []).Steps.Single();
        Assert.Null(step.Command);
        Assert.Contains("snap", step.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void MacSystemInstallUsesSudoRm()
    {
        var planner = new RemovalPlanner(OSPlatform.OSX, _ => false);
        var step = planner.Plan([Sdk("8.0.404", "/usr/local/share/dotnet/sdk")], []).Steps.Single();
        Assert.Equal("sudo rm -rf '/usr/local/share/dotnet/sdk/8.0.404'", step.Command);
    }

    [Fact]
    public void WindowsInstallsUseTheirRegisteredUninstaller()
    {
        var uninstaller = new Uninstaller(@"C:\ProgramData\Package Cache\{1}\dotnet-sdk-8.0.404-win-x64.exe", "/uninstall",
            "Microsoft .NET SDK 8.0.404 (x64)");
        var owners = new FakeOwners(t => t.Kind == ComponentKind.Sdk
            ? new InstallOwner(InstallOwnerKind.WindowsInstaller, uninstaller.DisplayName, Uninstaller: uninstaller)
            : null);
        // Admin can write to Program Files, but installer-owned folders are still never deleted directly.
        var planner = new RemovalPlanner(OSPlatform.Windows, _ => true, owners);

        var plan = planner.Plan(
        [
            Sdk("8.0.404", @"C:\Program Files\dotnet\sdk"),
            Runtime("Microsoft.NETCore.App", "8.0.11", @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App"),
        ], []);

        Assert.Same(uninstaller, plan.Steps[0].Uninstaller);
        Assert.Null(plan.Steps[0].Command);
        Assert.False(plan.Steps[1].CanDeleteDirectly);
        Assert.Null(plan.Steps[1].Command);
        Assert.Null(plan.Steps[1].Uninstaller);
        Assert.Contains("Visual Studio Installer", plan.Steps[1].Note, StringComparison.Ordinal);
        Assert.Empty(plan.ManualScript);
    }

    [Fact]
    public void WindowsUserInstallIsDeletedByTheApp()
    {
        var planner = new RemovalPlanner(OSPlatform.Windows, _ => true, new FakeOwners(_ => null));
        var step = planner.Plan([Sdk("10.0.100", @"C:\Users\me\.dotnet\sdk")], []).Steps.Single();
        Assert.True(step.CanDeleteDirectly);
    }

    [Fact]
    public void WarnsWhenRemovingEverySdkOrOneInUse()
    {
        var planner = new RemovalPlanner(OSPlatform.Linux, _ => true);
        var installed = new[] { new InstalledSdk(DotnetVersion.Parse("10.0.100"), "/home/me/.dotnet/sdk") };
        var usage = new Dictionary<DotnetVersion, IReadOnlyList<string>>
        {
            [DotnetVersion.Parse("10.0.100")] = ["/src/app/global.json"],
        };

        var plan = planner.Plan([Sdk("10.0.100", "/home/me/.dotnet/sdk")], installed, usage);

        Assert.Equal(2, plan.Warnings.Count);
        Assert.Contains(plan.Warnings, w => w.Contains("every installed SDK", StringComparison.Ordinal));
        Assert.Contains(plan.Warnings, w => w.Contains("/src/app/global.json", StringComparison.Ordinal));
    }

    [Fact]
    public void ManualScriptListsEachCommandOnce()
    {
        var owners = new FakeOwners(_ => new InstallOwner(InstallOwnerKind.LinuxPackage, "dotnet-runtime-8.0", "apt"));
        var planner = new RemovalPlanner(OSPlatform.Linux, _ => false, owners);
        var plan = planner.Plan(
        [
            Runtime("Microsoft.NETCore.App", "8.0.10", "/usr/lib/dotnet/shared/Microsoft.NETCore.App"),
            Runtime("Microsoft.NETCore.App", "8.0.11", "/usr/lib/dotnet/shared/Microsoft.NETCore.App"),
        ], []);

        Assert.Equal("sudo apt remove dotnet-runtime-8.0", plan.ManualScript);
    }
}
