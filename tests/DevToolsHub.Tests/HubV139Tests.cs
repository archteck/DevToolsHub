using System.Globalization;
using System.Xml.Linq;
using ArchTeck.AppKit.Updates;
using DevToolsHub.Controls;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Services;
using DevToolsHub.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>1.39: every list at the side of a tool can be made wider, and what a tool changed is one look away.</summary>
public sealed class HubV139Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hub-139-" + Guid.NewGuid().ToString("N"));

    public HubV139Tests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---------------------------------------------------------------- panes

    [Theory]
    [InlineData(260, 40, 500, 300)]
    [InlineData(260, 40, 10, 270)]
    [InlineData(260, 40, -5, 260)]
    [InlineData(260, -40, 0, 220)]
    [InlineData(260, -400, 500, 160)]
    public void A_pane_grows_with_the_room_that_is_left(double size, double change, double left, double expected) =>
        Assert.Equal(expected, PaneSplitter.Resized(size, change, 160, left));

    [Fact]
    public void Panes_side_by_side_have_a_splitter_between_them()
    {
        var missing = new List<string>();
        var views = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Repository(), "src"), "*View.axaml", SearchOption.AllDirectories)
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
        {
            views++;
            foreach (var grid in XDocument.Load(file).Descendants().Where(e => e.Name.LocalName == "Grid"))
            {
                var columns = ((string?)grid.Attribute("ColumnDefinitions") ?? string.Empty).Split(',', StringSplitOptions.TrimEntries);
                for (var i = 1; i < columns.Length - 1; i++)
                {
                    var isGap = int.TryParse(columns[i], CultureInfo.InvariantCulture, out var width) && width is >= 8 and <= 24;
                    if (isGap && columns[i - 1] != "Auto" && columns[i + 1] != "Auto"
                        && At(grid, i - 1).Any(IsPane) && At(grid, i + 1).Any(IsPane) && !At(grid, i).Any(e => e.Name.LocalName == "PaneSplitter"))
                    {
                        missing.Add($"{Path.GetFileName(file)}: {string.Join(',', columns)}, column {i}");
                    }
                }
            }
        }

        Assert.True(views > 40, $"Only {views} views were found.");
        Assert.Empty(missing);
    }

    private static IEnumerable<XElement> At(XElement grid, int column) =>
        grid.Elements().Where(e => !e.Name.LocalName.Contains('.', StringComparison.Ordinal) && ((int?)e.Attribute("Grid.Column") ?? 0) == column);

    private static bool IsPane(XElement element) =>
        element.Name.LocalName is "Grid" or "DockPanel" or "ScrollViewer" || ((string?)element.Attribute("Classes") ?? string.Empty).Split(' ').Contains("Card");

    private static string Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "DevToolsHub.Controls")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests don't run from the repository.");
    }

    // ---------------------------------------------------------------- what changed

    [Fact]
    public async Task A_new_pipeline_is_compared_with_nothing_until_it_is_saved()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "bookstore", ".git"));
        await File.WriteAllTextAsync(Path.Combine(_dir, "bookstore", "Bookstore.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""", TestContext.Current.CancellationToken);
        var vm = new AzurePipelinesViewModel(TestHost.Memory()) { Folder = _dir };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Empty(vm.OnDiskText);
        Assert.EndsWith("0 with a pipeline.", vm.Summary, StringComparison.Ordinal);

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.NotEmpty(vm.OnDiskText);
        Assert.Equal(vm.Text, vm.OnDiskText);
        Assert.EndsWith("1 with a pipeline.", vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_tool_said_leaves_with_it()
    {
        var store = new HubSettingsStore(Path.Combine(_dir, "settings.json"));
        var vm = new MainWindowViewModel(ModuleCatalog.All, store, new NoUpdates());
        vm.Host = TestHost.Create(store, vm);
        vm.OpenToolCommand.Execute(vm.Tools.First(t => t.Id == "git-repos"));
        vm.ShowError("That folder isn't there.");
        Assert.True(vm.HasStatus);

        vm.OpenToolCommand.Execute(vm.Tools.First(t => t.Id == "jwt"));
        Assert.False(vm.HasStatus);
        Assert.False(vm.IsStatusError);
        Assert.Equal("That folder isn't there.", Assert.Single(vm.Messages).Message);
    }

    // ---------------------------------------------------------------- names

    [Theory]
    [InlineData("bookstore/src/Bookstore.Api", "Bookstore.Api", "bookstore/src")]
    [InlineData("Shop", "Shop", "")]
    public void A_project_shows_its_own_name_before_where_it_is(string folder, string title, string where)
    {
        var row = new SettingsProjectViewModel(Path.Combine(_dir, folder, "appsettings.json"), _dir, 0);
        Assert.Equal(title, row.Title);
        Assert.Equal(where, row.Folder.Replace('\\', '/'));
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
