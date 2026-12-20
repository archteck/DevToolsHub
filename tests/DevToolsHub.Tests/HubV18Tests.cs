using System.Reflection;
using DevToolsHub.Abstractions;
using DevToolsHub.Services;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;
using DevToolsHub.ViewModels;
using ArchTeck.AppKit.Updates;

namespace DevToolsHub.Tests;

public sealed class HubV18Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v18").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Every_example_loads_without_an_error()
    {
        var host = TestHost.Memory();
        var withExamples = 0;
        foreach (var module in ModuleCatalog.All)
        {
            if (module.CreateViewModel(host) is not IHasExample { HasExample: true } tool)
            {
                continue;
            }

            withExamples++;
            tool.LoadExample();
            var error = tool.GetType().GetProperty("Error", BindingFlags.Public | BindingFlags.Instance)?.GetValue(tool) as string;
            Assert.True(string.IsNullOrEmpty(error), $"{module.Id}: {error}");
            (tool as IDisposable)?.Dispose();
        }

        Assert.True(withExamples >= 25, $"Only {withExamples} tools have an example.");
    }

    [Fact]
    public void Examples_show_what_the_tools_do()
    {
        var host = TestHost.Memory();
        var json = new JsonFormatterViewModel(host);
        json.LoadExample();
        Assert.Contains("\"title\": \"The Pragmatic Programmer\"", json.Output, StringComparison.Ordinal);

        var sql = new SqlFormatterViewModel(host);
        sql.LoadExample();
        Assert.Contains("10.00", sql.Output, StringComparison.Ordinal);

        var transform = new WebConfigTransformViewModel(host);
        transform.LoadExample();
        Assert.Contains("Production", transform.Result, StringComparison.Ordinal);

        var jwt = new JwtViewModel(host);
        jwt.LoadExample();
        Assert.False(jwt.HasError);

        Assert.False(new MachineKeyViewModel(host).HasExample);
    }

    [Fact]
    public void The_example_certificate_is_read()
    {
        var pem = ToolExamples.CertificatePem();
        Assert.StartsWith("-----BEGIN CERTIFICATE-----", pem, StringComparison.Ordinal);
        var result = CertificateReader.Read(System.Text.Encoding.ASCII.GetBytes(pem), null);
        Assert.Contains("localhost", Assert.Single(result.Certificates).Subject, StringComparison.Ordinal);
    }

    [Fact]
    public void Shell_starts_on_home_and_folds_groups()
    {
        var store = new HubSettingsStore(Path.Combine(_dir, "settings.json"));
        var vm = NewShell(store);
        vm.OpenInitialTool();
        Assert.True(vm.IsHome);
        Assert.False(vm.HasCurrentTool);
        Assert.Contains(vm.HomeGroups, g => g.Title == "Repositories" && g.Tools.Count == 3);

        var header = vm.Entries.OfType<GroupHeaderViewModel>().First(h => h.Title == "Text");
        var textTools = vm.Tools.Count(t => t.GroupTitle == "Text");
        var before = vm.Entries.Count;
        vm.ToggleGroupCommand.Execute(header);
        Assert.Equal(before - textTools, vm.Entries.Count);
        Assert.True(vm.Entries.OfType<GroupHeaderViewModel>().First(h => h.Title == "Text").IsCollapsed);
        Assert.Contains("Text", store.LoadShell().CollapsedGroups);

        // Opening a tool of a folded group opens the group again.
        vm.OpenToolCommand.Execute(vm.Tools.First(t => t.GroupTitle == "Text"));
        Assert.False(vm.IsHome);
        Assert.Equal(before, vm.Entries.Count);
        Assert.True(vm.HasExample);

        vm.GoHomeCommand.Execute(null);
        Assert.True(vm.IsHome);
        Assert.Null(store.LoadShell().LastToolId);
    }

    [Fact]
    public void Shell_keeps_the_workspace()
    {
        var store = new HubSettingsStore(Path.Combine(_dir, "settings.json"));
        var vm = NewShell(store);
        Assert.False(vm.HasWorkspace);
        vm.Workspace.SetFolder(_dir);
        Assert.Equal(Path.GetFileName(_dir), vm.WorkspaceName);
        Assert.True(Workspace.SamePath(_dir, new HubSettingsStore(Path.Combine(_dir, "settings.json")).LoadShell().WorkspaceFolder));
        Assert.True(Workspace.SamePath(_dir, NewShell(store).Workspace.Folder));
    }

    private static MainWindowViewModel NewShell(HubSettingsStore store)
    {
        var vm = new MainWindowViewModel(ModuleCatalog.All, store, new NoUpdates());
        vm.Host = TestHost.Create(store, vm);
        return vm;
    }

    private sealed class NoUpdates : IUpdateService
    {
        public Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default) => Task.FromResult<ReleaseInfo?>(null);

        public bool IsUpdateAvailable(Version latest) => false;

        public Task<string> DownloadAssetAsync(string url, IProgress<double>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();

        public string ExtractToNewFolder(string zipPath, string? versionLabel = null) => throw new NotSupportedException();

        public bool StartUpdaterAndExit(string extractedDir) => false;
    }
}

public sealed class AssemblyInfoExampleTests
{
    [Fact]
    public void ExampleAssemblyIsAFileOnDisk()
    {
        var path = AssemblyInfoViewModel.FindExampleAssembly();

        Assert.NotNull(path);
        Assert.True(File.Exists(path));
    }
}
