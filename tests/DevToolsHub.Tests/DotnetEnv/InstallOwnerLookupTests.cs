using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public class InstallOwnerLookupTests
{
    private static RemovalTarget Sdk(string version, string basePath = @"C:\Program Files\dotnet\sdk") =>
        new(ComponentKind.Sdk, "Microsoft.NET.Sdk", DotnetVersion.Parse(version), basePath);

    private static RemovalTarget Runtime(string name, string version, string basePath) =>
        new(ComponentKind.Runtime, name, DotnetVersion.Parse(version), basePath);

    [Fact]
    public void DpkgOwnerAndApt()
    {
        var calls = new List<string>();
        var lookup = new LinuxPackageLookup((file, args) =>
        {
            calls.Add(file);
            return file == "dpkg-query"
                ? new CliResult(0, "dotnet-sdk-10.0: /usr/lib/dotnet/sdk/10.0.116\n", string.Empty)
                : null;
        }, tool => tool is "dpkg-query" or "apt" or "rpm");

        var owner = lookup.Find(Sdk("10.0.116", "/usr/lib/dotnet/sdk"));

        Assert.Equal(new InstallOwner(InstallOwnerKind.LinuxPackage, "dotnet-sdk-10.0", "apt"), owner);
        Assert.Equal(["dpkg-query"], calls);
    }

    [Fact]
    public void DpkgWithoutAptFallsBackToDpkg()
    {
        var lookup = new LinuxPackageLookup((_, _) => new CliResult(0, "dotnet-sdk-10.0:amd64: /x\n", string.Empty),
            tool => tool == "dpkg-query");
        Assert.Equal("dpkg", lookup.Find(Sdk("10.0.116", "/usr/lib/dotnet/sdk"))?.Manager);
        Assert.Equal("dotnet-sdk-10.0:amd64", lookup.Find(Sdk("10.0.116", "/usr/lib/dotnet/sdk"))?.Name);
    }

    [Fact]
    public void RpmOwnerUsesTheInstalledFrontEnd()
    {
        var lookup = new LinuxPackageLookup((file, _) => file == "rpm"
                ? new CliResult(0, "aspnetcore-runtime-8.0\n", string.Empty)
                : new CliResult(1, string.Empty, "dpkg-query: no path found"),
            tool => tool is "dpkg-query" or "rpm" or "zypper");

        var owner = lookup.Find(Runtime("Microsoft.AspNetCore.App", "8.0.22", "/usr/lib64/dotnet/shared/Microsoft.AspNetCore.App"));

        Assert.Equal("aspnetcore-runtime-8.0", owner?.Name);
        Assert.Equal("zypper", owner?.Manager);
    }

    [Fact]
    public void NoOwnerWhenNoToolClaimsTheFolder()
    {
        var lookup = new LinuxPackageLookup((_, _) => new CliResult(1, string.Empty, "not owned"), _ => true);
        Assert.Null(lookup.Find(Sdk("10.0.100", "/opt/dotnet/sdk")));
    }

    [Fact]
    public void NoToolsMeansNoQueries()
    {
        var lookup = new LinuxPackageLookup((_, _) => throw new InvalidOperationException("must not run"), _ => false);
        Assert.Null(lookup.Find(Sdk("10.0.100", "/opt/dotnet/sdk")));
    }

    [Theory]
    [InlineData("apt", "sudo apt remove p")]
    [InlineData("dpkg", "sudo dpkg -r p")]
    [InlineData("dnf", "sudo dnf remove p")]
    [InlineData("pacman", "sudo pacman -R p")]
    [InlineData("rpm", "sudo rpm -e p")]
    public void RemoveCommands(string manager, string expected) =>
        Assert.Equal(expected, LinuxPackageLookup.RemoveCommand(manager, "p"));

    private static readonly UninstallEntry[] s_entries =
    [
        new("Microsoft .NET SDK 8.0.404 (x64)", "MsiExec.exe /X{A}", SystemComponent: true),
        new("Microsoft .NET SDK 8.0.404 (x64)", "\"C:\\ProgramData\\Package Cache\\{B}\\dotnet-sdk-8.0.404-win-x64.exe\"  /uninstall", false),
        new("Microsoft .NET SDK 8.0.4040 (x64)", "\"x.exe\" /uninstall", false),
        new("Microsoft .NET Runtime - 8.0.11 (x64)", "\"rt64.exe\" /uninstall", false),
        new("Microsoft .NET Runtime - 8.0.11 (x86)", "\"rt86.exe\" /uninstall", false),
        new("Microsoft Windows Desktop Runtime - 8.0.11 (x64)", "\"wd.exe\" /uninstall", false),
        new("Microsoft .NET 8.0.11 - Windows Server Hosting", "\"hosting.exe\" /uninstall", false),
        new("Microsoft .NET Core SDK 3.1.426 (x64)", "\"core.exe\" /uninstall", false),
    ];

    private static WindowsUninstallLookup Windows() => new(() => s_entries, "x64");

    [Fact]
    public void WindowsSdkFindsTheVisibleBundle()
    {
        var owner = Windows().Find(Sdk("8.0.404"));
        Assert.Equal(@"C:\ProgramData\Package Cache\{B}\dotnet-sdk-8.0.404-win-x64.exe", owner?.Uninstaller?.FileName);
        Assert.Equal("/uninstall", owner?.Uninstaller?.Arguments);
    }

    [Fact]
    public void WindowsMatchesWholeVersionsAndOldNames()
    {
        Assert.Null(Windows().Find(Sdk("8.0.40")));
        Assert.Equal("core.exe", Windows().Find(Sdk("3.1.426"))?.Uninstaller?.FileName);
    }

    [Fact]
    public void WindowsRuntimesMatchKindAndArchitecture()
    {
        Assert.Equal("rt64.exe", Windows().Find(Runtime("Microsoft.NETCore.App", "8.0.11",
            @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App"))?.Uninstaller?.FileName);
        Assert.Equal("rt86.exe", Windows().Find(Runtime("Microsoft.NETCore.App", "8.0.11",
            @"C:\Program Files (x86)\dotnet\shared\Microsoft.NETCore.App"))?.Uninstaller?.FileName);
        Assert.Equal("wd.exe", Windows().Find(Runtime("Microsoft.WindowsDesktop.App", "8.0.11",
            @"C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App"))?.Uninstaller?.FileName);
        // No shared-framework entry: the Hosting Bundle is what installed ASP.NET Core.
        Assert.Equal("hosting.exe", Windows().Find(Runtime("Microsoft.AspNetCore.App", "8.0.11",
            @"C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App"))?.Uninstaller?.FileName);
    }

    [Fact]
    public void WindowsUnknownVersionHasNoOwner() => Assert.Null(Windows().Find(Sdk("9.0.100")));

    [Theory]
    [InlineData("\"C:\\a b\\setup.exe\" /uninstall /quiet", "C:\\a b\\setup.exe", "/uninstall /quiet")]
    [InlineData("MsiExec.exe /X{GUID}", "MsiExec.exe", "/X{GUID}")]
    [InlineData("C:\\Program Files\\x\\unins.exe /S", "C:\\Program Files\\x\\unins.exe", "/S")]
    public void ParsesUninstallStrings(string text, string file, string args)
    {
        var uninstaller = Uninstaller.Parse(text, "x");
        Assert.Equal(file, uninstaller?.FileName);
        Assert.Equal(args, uninstaller?.Arguments);
    }

    [Fact]
    public void EmptyUninstallStringGivesNothing() => Assert.Null(Uninstaller.Parse("  ", "x"));
}
