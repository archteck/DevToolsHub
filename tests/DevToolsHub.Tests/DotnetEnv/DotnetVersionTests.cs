using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.Tests.DotnetEnv;

public class DotnetVersionTests
{
    [Theory]
    [InlineData("10.0.116", 10, 0, 116, null)]
    [InlineData(" 8.0.404 ", 8, 0, 404, null)]
    [InlineData("11.0.100-preview.7.25380.108", 11, 0, 100, "preview.7.25380.108")]
    [InlineData("10.0.0-rc.1.25451.107+abc", 10, 0, 0, "rc.1.25451.107")]
    public void Parses(string text, int major, int minor, int patch, string? prerelease)
    {
        Assert.True(DotnetVersion.TryParse(text, out var v));
        Assert.Equal(new DotnetVersion(major, minor, patch, prerelease), v);
    }

    [Theory]
    [InlineData("")]
    [InlineData("10.0")]
    [InlineData("10.0.x")]
    [InlineData("10.0.100-")]
    [InlineData("v10.0.100")]
    public void RejectsInvalid(string text) => Assert.False(DotnetVersion.TryParse(text, out _));

    [Fact]
    public void FeatureBandAndPatchLevel()
    {
        var v = DotnetVersion.Parse("10.0.216");
        Assert.Equal(2, v.FeatureBand);
        Assert.Equal(16, v.PatchLevel);
        Assert.Equal("10.0.2xx", v.FeatureBandLabel);
        Assert.Equal("10.0", v.Channel);
    }

    [Theory]
    [InlineData("10.0.100", "10.0.101")]
    [InlineData("9.0.300", "10.0.100")]
    [InlineData("10.0.100-rc.2.1", "10.0.100")]
    [InlineData("10.0.100-preview.7.1", "10.0.100-rc.1.1")]
    [InlineData("10.0.100-rc.2.1", "10.0.100-rc.10.1")]
    [InlineData("10.0.100-rc.1", "10.0.100-rc.1.1")]
    public void OrdersOlderFirst(string older, string newer)
    {
        Assert.True(DotnetVersion.Parse(older) < DotnetVersion.Parse(newer));
        Assert.True(DotnetVersion.Parse(newer) > DotnetVersion.Parse(older));
    }

    [Fact]
    public void RoundTrips() => Assert.Equal("11.0.100-rc.1.2", DotnetVersion.Parse("11.0.100-rc.1.2").ToString());
}
