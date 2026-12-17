using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public class SdkResolverTests
{
    private static readonly DotnetVersion[] s_installed =
    [
        .. new[] { "8.0.100", "8.0.404", "8.0.412", "9.0.100-rc.1.1", "9.0.300", "10.0.100", "10.0.116", "10.0.200" }
            .Select(DotnetVersion.Parse),
    ];

    private static GlobalJsonFile File(string? version, string? rollForward = null, bool? allowPrerelease = null) =>
        new("/repo/global.json", version, version is null ? null : DotnetVersion.Parse(version), rollForward,
            allowPrerelease, [], null, null);

    [Fact]
    public void WithoutGlobalJsonUsesNewest() =>
        Assert.Equal("10.0.200", SdkResolver.Resolve(null, s_installed).Selected?.ToString());

    [Theory]
    [InlineData("8.0.404", null, "8.0.404")] // default is patch: exact version
    [InlineData("8.0.405", "patch", "8.0.412")] // else newest patch of the band
    [InlineData("8.0.413", "patch", null)]
    [InlineData("8.0.400", "latestPatch", "8.0.412")]
    [InlineData("8.0.100", "feature", "8.0.100")]
    [InlineData("8.0.101", "feature", "8.0.412")] // next band up, newest patch there
    [InlineData("8.0.500", "feature", null)]
    [InlineData("8.0.500", "minor", null)]
    [InlineData("8.0.500", "major", "9.0.100-rc.1.1")]
    [InlineData("9.0.400", "major", "10.0.116")] // lowest higher band, newest patch of it
    [InlineData("8.0.100", "latestFeature", "8.0.412")]
    [InlineData("8.0.100", "latestMinor", "8.0.412")]
    [InlineData("8.0.100", "latestMajor", "10.0.200")]
    [InlineData("8.0.404", "disable", "8.0.404")]
    [InlineData("8.0.405", "disable", null)]
    [InlineData("10.0.100", "LatestFeature", "10.0.200")] // values are case-insensitive
    public void FollowsRollForwardRules(string version, string? rollForward, string? expected)
    {
        var result = SdkResolver.Resolve(File(version, rollForward), s_installed);
        Assert.Equal(expected, result.Selected?.ToString());
        Assert.Equal(expected is not null, result.Succeeded);
    }

    [Fact]
    public void AllowPrereleaseFalseSkipsPreviews() =>
        Assert.Equal("9.0.300", SdkResolver.Resolve(File("8.0.500", "major", allowPrerelease: false), s_installed).Selected?.ToString());

    [Fact]
    public void RequestedPrereleaseIsAlwaysAcceptable() =>
        Assert.Equal("9.0.100-rc.1.1",
            SdkResolver.Resolve(File("9.0.100-rc.1.1", "disable", allowPrerelease: false), s_installed).Selected?.ToString());

    [Fact]
    public void NoVersionWithoutPrereleasesUsesNewestRelease()
    {
        DotnetVersion[] installed = [DotnetVersion.Parse("10.0.100"), DotnetVersion.Parse("11.0.100-rc.1.1")];
        Assert.Equal("10.0.100", SdkResolver.Resolve(File(null, allowPrerelease: false), installed).Selected?.ToString());
        Assert.Equal("11.0.100-rc.1.1", SdkResolver.Resolve(File(null), installed).Selected?.ToString());
    }

    [Fact]
    public void InvalidRollForwardFails()
    {
        var result = SdkResolver.Resolve(File("10.0.100", "newest"), s_installed);
        Assert.False(result.Succeeded);
        Assert.Contains("not a valid value", result.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void RollForwardWithoutVersionWarns()
    {
        var result = SdkResolver.Resolve(File(null, "latestFeature"), s_installed);
        Assert.Equal("10.0.200", result.Selected?.ToString());
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void FailureIncludesCustomErrorMessage()
    {
        var file = File("12.0.100") with { ErrorMessage = "Run ./install.sh" };
        var result = SdkResolver.Resolve(file, s_installed);
        Assert.False(result.Succeeded);
        Assert.Contains("Run ./install.sh", result.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void PathsWithoutHostWarn()
    {
        var file = File("10.0.100") with { Paths = [".dotnet"] };
        Assert.Contains(SdkResolver.Resolve(file, s_installed).Warnings, w => w.Contains("$host$", StringComparison.Ordinal));
    }
}
