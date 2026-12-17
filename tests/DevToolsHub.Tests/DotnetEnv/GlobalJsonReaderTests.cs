using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public class GlobalJsonReaderTests
{
    [Fact]
    public void ReadsSdkAndTestSections()
    {
        const string json = """
            {
              // comments and trailing commas are allowed
              "SDK": {
                "Version": "10.0.100",
                "rollForward": "latestFeature",
                "allowPrerelease": false,
                "paths": [".dotnet", "$host$"],
                "errorMessage": "Run ./install.sh",
              },
              "test": { "runner": "Microsoft.Testing.Platform" }
            }
            """;

        var file = GlobalJsonReader.Parse("/repo/global.json", json);

        Assert.Null(file.ParseError);
        Assert.Equal("10.0.100", file.Version?.ToString());
        Assert.Equal("latestFeature", file.RollForward);
        Assert.False(file.AllowPrerelease);
        Assert.Equal([".dotnet", "$host$"], file.Paths);
        Assert.Equal("Run ./install.sh", file.ErrorMessage);
        Assert.Equal("Microsoft.Testing.Platform", file.TestRunner);
        Assert.True(file.HasSdkSection);
    }

    [Fact]
    public void FileWithoutSdkSection()
    {
        var file = GlobalJsonReader.Parse("/repo/global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");
        Assert.False(file.HasSdkSection);
        Assert.Null(file.ParseError);
        Assert.Equal("Microsoft.Testing.Platform", file.TestRunner);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2]")]
    [InlineData("""{ "sdk": { "version": "10.0" } }""")]
    public void ReportsProblems(string json) =>
        Assert.NotNull(GlobalJsonReader.Parse("/repo/global.json", json).ParseError);

    [Fact]
    public void FindsTheNearestFileUpTheTree()
    {
        using var temp = new TempDir();
        var repo = temp.Create("repo");
        var nested = temp.Create(Path.Combine("repo", "src", "App"));
        File.WriteAllText(Path.Combine(repo, "global.json"), "{}");

        Assert.Equal(Path.Combine(repo, "global.json"), GlobalJsonReader.Find(nested));
        Assert.Equal(Path.Combine(repo, "global.json"), GlobalJsonReader.Find(repo));
    }

    [Fact]
    public void FindReturnsNullWithoutFile()
    {
        var seen = new List<string>();
        var result = GlobalJsonReader.Find(Path.Combine(Path.GetTempPath(), "a", "b"), p =>
        {
            seen.Add(p);
            return false;
        });

        Assert.Null(result);
        Assert.Contains(Path.Combine(Path.GetTempPath(), "a", "b", "global.json"), seen);
    }
}
