using System.Xml.Linq;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Tests.Packages;

namespace DevToolsHub.Tests;

/// <summary>What comes inside other packages, estimated from what the feeds say.</summary>
public sealed class BroughtPackagesTests
{
    private readonly FakeSource _feed = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Project(string items, string framework = "net8.0", string properties = "") =>
        $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>{framework}</TargetFramework>{properties}</PropertyGroup><ItemGroup>{items}</ItemGroup></Project>";

    private static string Uses(string id, string? version = null) => $"<PackageReference Include=\"{id}\"{(version is null ? string.Empty : $" Version=\"{version}\"")} />";

    private async Task<RemotePackages> FillAsync(params (string Path, string Text)[] files)
    {
        var packages = RemotePackages.Read([.. files.Select(f => new RemoteFile(f.Path, f.Path, f.Text))], false);
        await new BroughtPackages(_feed, new NuGetConfigReader(Path.Combine(Path.GetTempPath(), "devtoolshub-no-such.config"))).FillAsync([new("shop/orders", [new("main", packages)])], null, Token);
        return packages;
    }

    private static IEnumerable<string> Found(RemotePackages packages, string id) => packages.Find(id).Select(u => $"{u.Places[0].Path} {u.Kind} {u.Version} {string.Join('+', u.Through)}".TrimEnd());

    [Fact]
    public async Task The_lowest_version_that_is_enough_for_everyone_is_taken()
    {
        _feed.Brings("Contoso.Http/2.0.0", "Contoso.Core 1.0.0");
        _feed.Brings("Contoso.Trace/5.0.0", "Contoso.Core 1.2.0", "Contoso.Old 1.0.0");
        _feed.Brings("Contoso.Core/1.0.0", "Contoso.Gone 1.0.0");
        _feed.Brings("Contoso.Core/1.2.0", "Contoso.Json [3.0.0, 4.0.0)");
        _feed.Brings("Contoso.Core/1.9.0");
        _feed.Brings("Contoso.Gone/1.0.0");
        _feed.Brings("Contoso.Old/1.0.0");
        _feed.Brings("Contoso.Json/3.0.1");
        _feed.Brings("Contoso.Json/3.5.0");
        var packages = await FillAsync(("Shop.csproj", Project(Uses("Contoso.Http", "2.0.0") + Uses("Contoso.Trace", "5.*"))));

        Assert.Equal(["Shop.csproj Estimated 1.2.0 Contoso.Http+Contoso.Trace"], Found(packages, "Contoso.Core"));

        // 3.0.0 was never published: the next one is taken. What only the older version needed is gone.
        Assert.Equal(["Shop.csproj Estimated 3.0.1 Contoso.Http+Contoso.Trace"], Found(packages, "Contoso.Json"));
        Assert.Empty(packages.Find("Contoso.Gone"));
        Assert.Empty(packages.Find("Contoso.Json", withEstimates: false));
        Assert.Empty(packages.Unresolved);
        Assert.Contains("Contoso.Old", packages.Names);
    }

    [Fact]
    public async Task The_version_of_the_project_or_of_one_it_uses_wins()
    {
        _feed.Brings("Contoso.Http/2.0.0", "Contoso.Json 3.0.0");
        _feed.Brings("Contoso.Json/3.0.0");
        _feed.Brings("Contoso.Json/3.1.4");
        var packages = await FillAsync(
            ("src/Data/Data.csproj", Project(Uses("Contoso.Json", "3.1.4"))),
            ("src/Shop/Shop.csproj", Project(Uses("Contoso.Http", "2.0.0") + "<ProjectReference Include=\"..\\Data\\Data.csproj\" />")),
            ("src/Jobs/Jobs.csproj", Project(Uses("Contoso.Http", "2.0.0"))));

        Assert.Equal(["src/Data/Data.csproj Project 3.1.4", "src/Jobs/Jobs.csproj Estimated 3.0.0 Contoso.Http"], Found(packages, "Contoso.Json"));
    }

    [Theory]
    [InlineData("true", "3.1.4")]
    [InlineData("false", "3.0.0")]
    public async Task Central_versions_count_for_the_others_when_they_are_pinned(string isPinned, string version)
    {
        _feed.Brings("Contoso.Http/2.0.0", "Contoso.Json 3.0.0");
        _feed.Brings("Contoso.Json/3.0.0");
        _feed.Brings("Contoso.Json/3.1.4");
        var packages = await FillAsync(
            ("Directory.Packages.props", $"<Project><PropertyGroup><CentralPackageTransitivePinningEnabled>{isPinned}</CentralPackageTransitivePinningEnabled></PropertyGroup><ItemGroup><PackageVersion Include=\"Contoso.Http\" Version=\"2.0.0\" /><PackageVersion Include=\"Contoso.Json\" Version=\"3.1.4\" /></ItemGroup></Project>"),
            ("Shop.csproj", Project(Uses("Contoso.Http"))));

        Assert.Equal([$"Shop.csproj Estimated {version} Contoso.Http"], Found(packages, "Contoso.Json"));
    }

    [Theory]
    [InlineData("net8.0", "", true)]
    [InlineData("net10.0", "", false)]
    [InlineData("net10.0", "<RestoreEnablePackagePruning>false</RestoreEnablePackagePruning>", true)]
    public async Task What_NET_already_has_is_left_out_from_NET_10_on(string framework, string properties, bool isThere)
    {
        _feed.Brings("Contoso.Http/2.0.0", "System.Text.Json 8.0.0", "System.Data.SqlClient 4.8.0");
        _feed.Brings("System.Text.Json/8.0.0");
        _feed.Brings("System.Data.SqlClient/4.8.0");
        var packages = await FillAsync(("Shop.csproj", Project(Uses("Contoso.Http", "2.0.0"), framework, properties)));

        Assert.Equal(isThere, packages.Find("System.Text.Json").Count == 1);
        Assert.Single(packages.Find("System.Data.SqlClient"));
    }

    [Fact]
    public async Task What_no_feed_knows_is_said()
    {
        _feed.Brings("Contoso.Http/2.0.0", "Shop.Internal 1.0.0");
        var packages = await FillAsync(("Shop.csproj", Project(Uses("Contoso.Http", "2.0.0") + Uses("Contoso.Lost", "$(Nowhere)"))));

        Assert.Equal(["Contoso.Lost", "Shop.Internal"], packages.Unresolved);
        Assert.True(packages.NeedsEstimate);
    }

    [Fact]
    public async Task Projects_that_list_everything_arent_asked()
    {
        var packages = await FillAsync(("Shop.csproj", Project(Uses("Contoso.Http", "2.0.0"))), ("packages.lock.json", "{ \"version\": 1, \"dependencies\": { \"net8.0\": {} } }"));
        Assert.Equal((0, false), (_feed.NeedsAsked, packages.IsEstimated));
    }

    [Fact]
    public async Task The_NuGet_Config_of_the_repository_says_who_is_asked()
    {
        await FillAsync(
            ("NuGet.Config", """
                <configuration><packageSources><clear /><add key="shop" value="https://feed.example/index.json" /><add key="folder" value="../packages" /></packageSources>
                <packageSourceMapping><packageSource key="shop"><package pattern="Shop.*" /></packageSource><packageSource key="folder"><package pattern="*" /></packageSource></packageSourceMapping></configuration>
                """),
            ("src/Shop.csproj", Project(Uses("Shop.Mail", "1.0.0") + Uses("Contoso.Http", "2.0.0"))));

        Assert.Equal("https://feed.example/index.json", Assert.Single(_feed.FeedsAsked["Shop.Mail"]).Url);

        // The repository isn't here, and a folder that it names is never opened.
        var folder = Assert.Single(_feed.FeedsAsked["Contoso.Http"]);
        Assert.Equal("folder", folder.Name);
        Assert.NotNull(folder.CredentialProblem);
    }

    [Theory]
    [InlineData("net8.0", "net6.0")]
    [InlineData("net9.0-windows", "net9.0")]
    [InlineData("net5.0", ".NETStandard2.1")]
    [InlineData("netcoreapp2.1", ".NETStandard2.0")]
    [InlineData("net48", ".NETFramework4.6.2")]
    [InlineData("net472", ".NETFramework4.6.2")]
    [InlineData("net461", ".NETStandard2.0")]
    [InlineData("netstandard2.0", ".NETStandard2.0")]
    [InlineData("net35", null)]
    [InlineData(null, "net6.0 net9.0 .NETStandard2.0 .NETStandard2.1 .NETFramework4.6.2")]
    public void The_dependencies_are_the_ones_of_the_framework(string? framework, string? groups)
    {
        string[] all = ["net6.0", "net9.0", ".NETStandard2.0", ".NETStandard2.1", ".NETFramework4.6.2"];
        Assert.Equal(groups?.Split(' ') ?? [], PackageDependencies.For([.. all.Select(f => new DependencyGroup(f, [new(f, "1.0.0")]))], framework).Select(p => p.Id));
    }

    [Fact]
    public void A_nuspec_can_have_groups_or_not()
    {
        static IReadOnlyList<DependencyGroup> Read(string inside) => PackageDependencies.Read(XDocument.Parse($"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata>{inside}</metadata></package>"));

        Assert.Empty(Read("<id>A</id>"));
        Assert.Equal([new PackageDependency("B", "1.0.0"), new PackageDependency("C", "0.0.0")], Assert.Single(Read("<dependencies><dependency id=\"B\" version=\"1.0.0\" /><dependency id=\"C\" /></dependencies>")).Packages);
        Assert.Equal(["net8.0", ".NETStandard2.0"], Read("<dependencies><group targetFramework=\"net8.0\" /><group targetFramework=\".NETStandard2.0\"><dependency id=\"B\" version=\"1.0.0\" /></group></dependencies>").Select(g => g.Framework));
    }

    [Fact]
    public async Task The_feeds_are_asked_in_order_and_a_failure_isnt_kept()
    {
        var handler = new FakeHandler { RequiredAuthorization = "none", RequiredHost = "feed.example" };
        handler.Responses["https://api.nuget.org/v3-flatcontainer/contoso.http/2.0.0/contoso.http.nuspec"] = "<package><metadata><dependencies><dependency id=\"Contoso.Json\" version=\"3.0.0\" /></dependencies></metadata></package>";
        handler.Responses["https://feed.example/index.json"] = """{ "resources": [{ "@id": "https://feed.example/flat", "@type": "PackageBaseAddress/3.0.0" }] }""";
        handler.Responses["https://feed.example/flat/shop.mail/1.0.0/shop.mail.nuspec"] = "<package><metadata /></package>";
        FeedSource nuget = new("nuget.org", "https://api.nuget.org/v3/index.json", null), shop = new("shop", "https://feed.example/index.json", null);
        using var client = new NuGetClient(handler);
        Task<DependencyLookup> Ask(string id, string version) => client.GetDependenciesAsync(id, NuGetVersion.Parse(version), [nuget, shop], Token);

        Assert.Equal("Contoso.Json", (await Ask("Contoso.Http", "2.0")).Groups![0].Packages[0].Id);
        Assert.DoesNotContain(handler.Requests, r => r.Contains("feed.example", StringComparison.Ordinal));

        var refused = await Ask("Shop.Mail", "1.0.0");
        Assert.Null(refused.Groups);
        Assert.StartsWith("shop: ", Assert.Single(refused.Errors), StringComparison.Ordinal);

        handler.RequiredAuthorization = null;
        client.ClearCache();
        Assert.Empty((await Ask("Shop.Mail", "1.0.0")).Groups!);
        Assert.Equal((null, 0), ((await Ask("Nobody.Has", "1.0.0")).Groups, (await Ask("Nobody.Has", "1.0.0")).Errors.Count));
    }
}
