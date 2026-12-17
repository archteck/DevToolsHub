using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public class GlobalJsonScannerTests
{
    [Fact]
    public void FindsProjectFilesAndSkipsOutputFolders()
    {
        using var temp = new TempDir();
        var a = temp.Write(Path.Combine("RepoA", "global.json"));
        var b = temp.Write(Path.Combine("RepoB", "tools", "global.json"));
        temp.Write(Path.Combine("RepoA", "bin", "Debug", "global.json"));
        temp.Write(Path.Combine("RepoA", "node_modules", "x", "global.json"));
        temp.Write(Path.Combine(".git", "global.json"));

        var found = GlobalJsonScanner.Scan(temp.Root, ct: TestContext.Current.CancellationToken);

        Assert.Equal(new[] { a, b }.Order(StringComparer.OrdinalIgnoreCase), found);
    }

    [Fact]
    public void StopsAtMaxDepth()
    {
        using var temp = new TempDir();
        temp.Write(Path.Combine("a", "b", "c", "global.json"));
        Assert.Empty(GlobalJsonScanner.Scan(temp.Root, 2, TestContext.Current.CancellationToken));
        Assert.Single(GlobalJsonScanner.Scan(temp.Root, 3, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void MissingFolderGivesNothing() =>
        Assert.Empty(GlobalJsonScanner.Scan(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            ct: TestContext.Current.CancellationToken));
}
