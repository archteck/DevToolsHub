using System.Runtime.InteropServices;
using DevToolsHub.DotnetEnv.Core.Models;
using DevToolsHub.DotnetEnv.Core.Services;
using DevToolsHub.DotnetEnv.UI.ViewModels;

namespace DevToolsHub.Tests.DotnetEnv;

public sealed class DotnetEnvViewModelTests : IDisposable
{
    private readonly TempDir _temp = new();
    private readonly FakeCli _cli = new();
    private readonly List<RemovalTarget> _deleted = [];

    public void Dispose() => _temp.Dispose();

    private DotnetEnvViewModel Create(Func<string, bool>? canWrite = null) =>
        new(TestHost.Create(Path.Combine(_temp.Root, "settings.json")), _cli,
            new RemovalPlanner(OSPlatform.Linux, canWrite ?? (_ => true)), _deleted.Add, Path.Combine(_temp.Root, "no-legacy.json"));

    [Fact]
    public async Task MarksDefaultAndSupersededVersions()
    {
        var vm = Create();
        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["10.0.200", "10.0.116", "10.0.110", "8.0.404"], vm.Sdks.Select(s => s.Version));
        Assert.True(vm.Sdks[0].IsDefault);
        Assert.Equal("Default SDK 10.0.200", vm.DefaultSdkText);
        Assert.Equal("10.0.116", vm.Sdks[2].SupersededBy?.ToString());
        Assert.False(vm.Sdks[1].IsSuperseded);
        Assert.Equal("10.0.16", vm.Runtimes.Single(r => r.Version == "10.0.10" && r.Name == ".NET Runtime").SupersededBy?.ToString());
    }

    [Fact]
    public async Task SelectSupersededSkipsSdksAProjectUses()
    {
        var root = _temp.Create("repos");
        _temp.Write(Path.Combine("repos", "App", "global.json"),
            """{ "sdk": { "version": "10.0.110", "rollForward": "disable" } }""");
        var vm = Create();
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.ProjectRoot = root;
        await vm.ScanCommand.ExecuteAsync(null);

        vm.SelectSupersededCommand.Execute(null);

        Assert.True(vm.Sdks.Single(s => s.Version == "10.0.110").IsInUse);
        Assert.DoesNotContain(vm.Sdks, s => s.IsSelected);
        Assert.Equal(1, vm.SelectedCount); // the old .NET runtime patch
        Assert.Single(vm.ScanResults);
        Assert.Equal("10.0.110", vm.ScanResults[0].Resolved);
    }

    [Fact]
    public async Task RemovesWhatTheUserConfirms()
    {
        var vm = Create();
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectSupersededCommand.Execute(null);
        RemovalPlan? shown = null;
        vm.ConfirmRemoval = plan =>
        {
            shown = plan;
            return Task.FromResult(true);
        };

        await vm.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.NotNull(shown);
        Assert.Equal(["10.0.110", "10.0.10"], _deleted.Select(t => t.Version.ToString()));
    }

    [Fact]
    public async Task CancelRemovesNothing()
    {
        var vm = Create();
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.SelectSupersededCommand.Execute(null);
        vm.ConfirmRemoval = _ => Task.FromResult(false);

        await vm.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.Empty(_deleted);
    }

    [Fact]
    public async Task ChecksAFolderAgainstDotnet()
    {
        var repo = _temp.Create("repo");
        _temp.Write(Path.Combine("repo", "global.json"), """{ "sdk": { "version": "10.0.100", "rollForward": "latestPatch" } }""");
        _cli.VersionOutput = "10.0.116";
        var vm = Create();
        await vm.RefreshCommand.ExecuteAsync(null);
        vm.FolderPath = repo;

        await vm.CheckFolderCommand.ExecuteAsync(null);

        Assert.True(vm.ResolutionSucceeded);
        Assert.StartsWith("SDK 10.0.116.", vm.ResolutionText, StringComparison.Ordinal);
        Assert.Contains("matches", vm.DotnetSaysText, StringComparison.Ordinal);
        Assert.Equal(repo, _cli.LastWorkingDirectory);
    }

    [Fact]
    public async Task ShowsWhenDotnetIsMissing()
    {
        _cli.Fail = true;
        var vm = Create();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.NotNull(vm.LoadError);
        Assert.Empty(vm.Sdks);
        Assert.Equal("No SDK installed", vm.DefaultSdkText);
    }

    private sealed class FakeCli : IDotnetCli
    {
        public bool Fail { get; set; }

        public string VersionOutput { get; set; } = "10.0.200";

        public string? LastWorkingDirectory { get; private set; }

        public string DotnetPath => "/home/me/.dotnet/dotnet";

        public Task<int> StreamAsync(string? workingDirectory, IReadOnlyList<string> arguments, TimeSpan timeout,
            Action<string, bool> onLine, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<CliResult> RunAsync(string? workingDirectory, IReadOnlyList<string> arguments, CancellationToken ct = default)
        {
            if (Fail)
            {
                return Task.FromResult(new CliResult(-1, string.Empty, "dotnet was not found."));
            }

            LastWorkingDirectory = workingDirectory;
            var output = arguments[0] switch
            {
                "--list-sdks" => """
                    8.0.404 [/home/me/.dotnet/sdk]
                    10.0.110 [/home/me/.dotnet/sdk]
                    10.0.116 [/home/me/.dotnet/sdk]
                    10.0.200 [/home/me/.dotnet/sdk]
                    """,
                "--list-runtimes" => """
                    Microsoft.NETCore.App 8.0.11 [/home/me/.dotnet/shared/Microsoft.NETCore.App]
                    Microsoft.NETCore.App 10.0.10 [/home/me/.dotnet/shared/Microsoft.NETCore.App]
                    Microsoft.NETCore.App 10.0.16 [/home/me/.dotnet/shared/Microsoft.NETCore.App]
                    Microsoft.AspNetCore.App 10.0.16 [/home/me/.dotnet/shared/Microsoft.AspNetCore.App]
                    """,
                _ => VersionOutput + Environment.NewLine,
            };
            return Task.FromResult(new CliResult(0, output, string.Empty));
        }
    }

}
