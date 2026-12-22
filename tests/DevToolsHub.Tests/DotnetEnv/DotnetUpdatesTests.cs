using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;
using DevToolsHub.DotnetEnv.UI.ViewModels;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;

namespace DevToolsHub.Tests.DotnetEnv;

public sealed class InstalledPackageParserTests
{
    [Fact]
    public void Reads_the_global_tools()
    {
        var tools = InstalledPackageParser.ParseTools("""
            Package Id                   Version      Commands
            ---------------------------------------------------------
            dotnet-ef                    9.0.0        dotnet-ef
            acme.suite                   1.2.0-rc.1   one, two
            --version                    1.0.0        nope
            """.ReplaceLineEndings("\r\n"));

        Assert.Equal(["dotnet-ef", "acme.suite"], tools.Select(t => t.Id));
        Assert.Equal("1.2.0-rc.1", tools[1].Version.ToString());
        Assert.Equal(["one", "two"], tools[1].Provides);
        Assert.Empty(InstalledPackageParser.ParseTools("Package Id      Version      Commands\n-------------------------------------\n"));
    }

    [Fact]
    public void Reads_the_template_packages()
    {
        var templates = InstalledPackageParser.ParseTemplates(FakeUpdatesCli.TemplateList("1.0.0"));

        Assert.Equal(["xunit.v3.templates", "NUnit3.DotNetNew.Template"], templates.Select(t => t.Id));
        Assert.Equal(["xunit3", "xunit3-extension"], templates[0].Provides);
        Assert.Equal([true, false], templates.Select(t => t.FromFeed));
        Assert.Empty(InstalledPackageParser.ParseTemplates("Currently installed items:\n(No Items)\n"));
    }
}

public sealed class DotnetUpdatesViewModelTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeUpdatesCli _cli = new();
    private readonly FakeFeeds _feeds = new();
    private readonly DevToolsHub.Services.ToolHost _host = TestHost.Memory();

    public void Dispose() => _temp.Dispose();

    private DotnetUpdatesViewModel Create() =>
        new(_host, new PackageUpdater(_cli, _feeds, new NuGetConfigReader(Path.Combine(_temp.Root, "none", "nuget.config")), _temp.Root, _temp.Root));

    [Fact]
    public async Task Shows_what_is_outdated_and_updates_it()
    {
        using var vm = Create();
        await vm.InitializeAsync();

        Assert.Equal("2 updates available", vm.Title);
        Assert.Equal([PackageState.Outdated, PackageState.UpToDate], vm.Tools.Select(t => t.State));
        Assert.Equal("10.0.1", vm.Tools[0].LatestText); // the preview isn't offered
        Assert.True(vm.Tools[0].IsMajor);
        Assert.Equal([PackageState.Local, PackageState.Outdated], vm.Templates.Select(t => t.State));

        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Equal(["tool update --global dotnet-ef --version 10.0.1", "new install xunit.v3.templates@2.0.0"], _cli.Updates);
        Assert.Equal("Everything is up to date", vm.Title);
        Assert.Equal(("10.0.1", "Updated from 9.0.0"), (vm.Tools[0].Installed, vm.Tools[0].StatusText));
        Assert.Contains(vm.Output, l => l is { IsCommand: true, Text: "> dotnet tool update --global dotnet-ef --version 10.0.1" });
        Assert.False(vm.CanUpdateSelected);
    }

    [Fact]
    public async Task Leaves_out_what_was_unticked_also_the_next_time()
    {
        using (var vm = Create())
        {
            await vm.InitializeAsync();
            vm.Tools[0].IsSelected = false;
            Assert.Equal("Update 1", vm.UpdateText);
        }

        using var again = Create();
        await again.InitializeAsync();
        Assert.False(again.Tools[0].IsSelected);
        await again.UpdateSelectedCommand.ExecuteAsync(null);
        Assert.Equal(["new install xunit.v3.templates@2.0.0"], _cli.Updates);
    }

    [Fact]
    public async Task A_failure_doesnt_stop_the_others()
    {
        _cli.Failing = "dotnet-ef";
        using var vm = Create();
        await vm.InitializeAsync();
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Equal((PackageState.Failed, "No access."), (vm.Tools[0].State, vm.Tools[0].Detail));
        Assert.Equal(PackageState.Updated, vm.Templates[1].State);
        Assert.True(vm.Tools[0].CanUpdate); // it can be tried again
        Assert.Contains(vm.Output, l => l is { IsError: true, Text: "No access." });
    }

    /// <summary>dotnet new install removes the old version before it downloads the new one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Templates_that_dotnet_removed_before_failing_are_put_back(bool hasBackup)
    {
        var package = Path.Combine(_temp.Root, "xunit.v3.templates.1.0.0.nupkg");
        var list = Path.Combine(_temp.Root, "packages.json");
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            Packages = new object[]
            {
                new { Details = (object?)null, MountPointUri = "/home/me/templates/mine" },
                new { Details = new { PackageId = "xunit.v3.templates", Version = "1.0.0" }, MountPointUri = package },
            },
        });
        if (hasBackup)
        {
            await File.WriteAllTextAsync(package, "the package", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(list, json, TestContext.Current.CancellationToken);
        }

        _cli.Failing = "xunit.v3.templates@2.0.0";
        _cli.IsTemplateInstalled = () => _cli.Updates.Count == 0 || (File.Exists(package) && File.ReadAllText(list) == json);
        using var vm = Create();
        await vm.InitializeAsync();
        _cli.OnUpdate = () =>
        {
            File.Delete(package);
            File.WriteAllText(list, """{"Packages":[]}""");
        };
        await vm.UpdateOneCommand.ExecuteAsync(vm.Templates[1]);

        Assert.Equal(hasBackup, File.Exists(package));
        Assert.Contains(vm.Output, l => l.IsError != hasBackup && l.Text.Contains(hasBackup ? "put back" : "dotnet new install xunit.v3.templates@1.0.0", StringComparison.Ordinal));
        Assert.Equal((PackageState.Failed, "1.0.0", true), (vm.Templates[1].State, vm.Templates[1].Installed, vm.Templates[1].CanUpdate));
    }

    [Fact]
    public async Task Stop_finishes_the_one_in_progress_only()
    {
        using var vm = Create();
        await vm.InitializeAsync();
        _cli.OnUpdate = () => vm.StopCommand.Execute(null);
        await vm.UpdateSelectedCommand.ExecuteAsync(null);

        Assert.Single(_cli.Updates);
        Assert.Equal(PackageState.Updated, vm.Tools[0].State);
        Assert.Equal(PackageState.Outdated, vm.Templates[1].State);
    }

    [Fact]
    public async Task Previews_only_when_asked_for()
    {
        using var vm = Create();
        await vm.InitializeAsync();
        vm.IncludePrerelease = true; // checks again on its own
        await vm.CheckCommand.ExecutionTask!;
        Assert.Equal("11.0.0-preview.1", vm.Tools[0].LatestText);
    }

    [Fact]
    public async Task Says_when_the_feeds_or_dotnet_dont_answer()
    {
        _feeds.Error = "nuget.org: no network";
        using (var vm = Create())
        {
            await vm.InitializeAsync();
            Assert.Equal("No updates found", vm.Title);
            Assert.All(vm.Tools, t => Assert.Equal(PackageState.Unknown, t.State));
            Assert.Contains("nuget.org: no network", vm.Problem, StringComparison.Ordinal);
        }

        _cli.SdkVersion = null;
        using var none = Create();
        await none.InitializeAsync();
        Assert.Contains("No SDK here.", none.Problem, StringComparison.Ordinal);
        Assert.Empty(none.Tools);
    }

    [Fact]
    public async Task Older_SDKs_get_the_older_template_syntax()
    {
        _cli.SdkVersion = "8.0.404";
        using var vm = Create();
        await vm.InitializeAsync();
        await vm.UpdateOneCommand.ExecuteAsync(vm.Templates[1]);
        Assert.Equal(["new install xunit.v3.templates::2.0.0"], _cli.Updates);
    }

    private sealed class FakeFeeds : IPackageSource
    {
        private static readonly Dictionary<string, string[]> s_versions = new()
        {
            ["dotnet-ef"] = ["9.0.0", "10.0.1", "11.0.0-preview.1"],
            ["kiota"] = ["1.20.0"],
            ["xunit.v3.templates"] = ["1.0.0", "2.0.0"],
        };

        public string? Error { get; set; }

        public Task<PackageLookup> GetPackageAsync(string id, IReadOnlyList<FeedSource> feeds, CancellationToken ct = default) => Task.FromResult(Error is not null
            ? new PackageLookup(null, [Error])
            : new PackageLookup(new PackageInfo(id, [.. s_versions[id].Select(v => new PackageVersionInfo(NuGetVersion.Parse(v), true, null, []))]), []));

        public void ClearCache()
        {
        }

        public Task<bool> SignInAsync(FeedSource feed, Action<string> message, CancellationToken ct = default) => Task.FromResult(false);
    }
}

public sealed class DotnetCliStreamTests
{
    [Fact]
    public async Task Hands_over_each_line_and_the_exit_code()
    {
        var lines = new List<string>();
        var exit = await new DotnetCli().StreamAsync(Path.GetTempPath(), ["--list-runtimes"], TimeSpan.FromMinutes(1), (line, _) => lines.Add(line), TestContext.Current.CancellationToken);
        Assert.Equal(0, exit);
        Assert.Contains(lines, l => l.StartsWith("Microsoft.NETCore.App ", StringComparison.Ordinal));
    }
}

/// <summary>A dotnet with two tools and three template packages; an update changes the version it lists.</summary>
internal sealed class FakeUpdatesCli : IDotnetCli
{
    private string _ef = "9.0.0";
    private string _xunit = "1.0.0";

    public string? SdkVersion { get; set; } = "10.0.116";

    public string? Failing { get; set; }

    public Action? OnUpdate { get; set; }

    public Func<bool> IsTemplateInstalled { get; set; } = () => true;

    public List<string> Updates { get; } = [];

    public string DotnetPath => "dotnet";

    public static string TemplateList(string xunit) => $"""
        Currently installed items:
           xunit.v3.templates
              Version: {xunit}
              Details:
                 Author: jnewkirk,bradwilson
                 Reserved: ✘
                 NuGetSource: https://api.nuget.org/v3/index.json
              Templates:
                 xUnit.net v3 Test Project (xunit3) C#
                 xUnit.net v3 Test Project (xunit3) F#
                 xUnit.net v3 Extension Project (xunit3-extension) C#
              Uninstall Command:
                 dotnet new uninstall xunit.v3.templates

           NUnit3.DotNetNew.Template
              Version: 1.8.1
              Details:
                 Author: akharlov
              Templates:
                 NUnit 3 Test Item (nunit-test) C#
              Uninstall Command:
                 dotnet new uninstall NUnit3.DotNetNew.Template

           /home/me/templates/mine
              Templates:
                 My template (mine) C#
              Uninstall Command:
                 dotnet new uninstall /home/me/templates/mine
        """;

    public Task<CliResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default) =>
        Task.FromResult(arguments[0] switch
        {
            "--version" => SdkVersion is null ? new CliResult(1, string.Empty, "No SDK here.") : new CliResult(0, SdkVersion + "\n", string.Empty),
            "tool" => new CliResult(0, $"Package Id  Version  Commands\n-----------------\ndotnet-ef  {_ef}  dotnet-ef\nkiota  1.20.0  kiota\n", string.Empty),
            _ => new CliResult(0, IsTemplateInstalled() ? TemplateList(_xunit) : TemplateList(_xunit).Replace("   xunit.v3.templates\n      Version", "   /gone\n      V", StringComparison.Ordinal), string.Empty),
        });

    public Task<int> StreamAsync(string? workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout, Action<string, bool> onLine, CancellationToken ct = default)
    {
        Updates.Add(string.Join(' ', arguments));
        OnUpdate?.Invoke();
        if (Failing is not null && arguments.Contains(Failing))
        {
            onLine("No access.", true);
            return Task.FromResult(1);
        }

        if (arguments[0] == "tool")
        {
            _ef = arguments[^1];
        }
        else
        {
            _xunit = arguments[^1].Split('@', ':')[^1];
        }

        onLine("Done.", false);
        return Task.FromResult(0);
    }
}
