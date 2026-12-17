using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public class DotnetListParserTests
{
    [Fact]
    public void ParsesSdks()
    {
        const string output = """
            8.0.404 [C:\Program Files\dotnet\sdk]
            10.0.116 [C:\Program Files\dotnet\sdk]
            11.0.100-rc.1.25451.107 [C:\Program Files\dotnet\sdk]
            some warning line
            """;

        var sdks = DotnetListParser.ParseSdks(output);

        Assert.Equal(["8.0.404", "10.0.116", "11.0.100-rc.1.25451.107"], sdks.Select(s => s.Version.ToString()));
        Assert.All(sdks, s => Assert.Equal(@"C:\Program Files\dotnet\sdk", s.BasePath));
    }

    [Fact]
    public void ParsesRuntimes()
    {
        const string output = """
            Microsoft.AspNetCore.App 10.0.16 [/usr/lib/dotnet/shared/Microsoft.AspNetCore.App]
            Microsoft.NETCore.App 8.0.11 [/home/me/my [odd] dotnet/shared/Microsoft.NETCore.App]
            Microsoft.NETCore.App 10.0.16 [/usr/lib/dotnet/shared/Microsoft.NETCore.App]
            """;

        var runtimes = DotnetListParser.ParseRuntimes(output);

        Assert.Equal(3, runtimes.Count);
        Assert.Equal("Microsoft.AspNetCore.App", runtimes[0].Name);
        Assert.Equal("/home/me/my [odd] dotnet/shared/Microsoft.NETCore.App", runtimes[1].BasePath);
        Assert.Equal("10.0.16", runtimes[2].Version.ToString());
        Assert.Equal(".NET Runtime", runtimes[2].DisplayName);
    }

    [Fact]
    public void EmptyOutputGivesNothing()
    {
        Assert.Empty(DotnetListParser.ParseSdks(string.Empty));
        Assert.Empty(DotnetListParser.ParseRuntimes("\n\n"));
    }
}
