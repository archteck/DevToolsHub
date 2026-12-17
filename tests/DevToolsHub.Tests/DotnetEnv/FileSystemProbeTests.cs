using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public class FileSystemProbeTests
{
    [Fact]
    public void DeletesAnSdkFolder()
    {
        using var temp = new TempDir();
        var sdkBase = temp.Create("sdk");
        var dir = temp.Create(Path.Combine("sdk", "10.0.100"));
        File.WriteAllText(Path.Combine(dir, "dotnet.dll"), string.Empty);

        FileSystemProbe.DeleteTarget(new RemovalTarget(ComponentKind.Sdk, "sdk", DotnetVersion.Parse("10.0.100"), sdkBase));

        Assert.False(Directory.Exists(dir));
        Assert.True(Directory.Exists(sdkBase));
    }

    [Fact]
    public void DeletesARuntimeFolder()
    {
        using var temp = new TempDir();
        var runtimeBase = temp.Create(Path.Combine("shared", "Microsoft.NETCore.App"));
        var dir = temp.Create(Path.Combine("shared", "Microsoft.NETCore.App", "10.0.1"));

        FileSystemProbe.DeleteTarget(new RemovalTarget(ComponentKind.Runtime, "Microsoft.NETCore.App",
            DotnetVersion.Parse("10.0.1"), runtimeBase));

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void RefusesFoldersThatAreNotDotnetInstalls()
    {
        using var temp = new TempDir();
        var other = temp.Create("documents");
        var dir = temp.Create(Path.Combine("documents", "10.0.100"));

        Assert.Throws<InvalidOperationException>(() => FileSystemProbe.DeleteTarget(
            new RemovalTarget(ComponentKind.Sdk, "sdk", DotnetVersion.Parse("10.0.100"), other)));
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public void CanWriteToTempButNotToMissingFolder()
    {
        using var temp = new TempDir();
        Assert.True(FileSystemProbe.CanWriteTo(temp.Root));
        Assert.Empty(Directory.GetFiles(temp.Root));
        Assert.False(FileSystemProbe.CanWriteTo(Path.Combine(temp.Root, "missing")));
    }
}
