using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Repos.Core;
using DevToolsHub.Services;
using DevToolsHub.ViewModels;
using NSubstitute;

namespace DevToolsHub.Tests;

/// <summary>1.36: icons and groups by task, the side bar as a rail, and the workspace on the home page.</summary>
public sealed class HubV136Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-tests").FullName;

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Every_tool_has_an_icon_of_its_own_and_a_group_of_a_size_to_read()
    {
        Assert.All(ModuleCatalog.All, m => Assert.True(Icon.Exists(m.Icon), $"{m.Id}: {m.Icon}"));
        Assert.Equal(ModuleCatalog.All.Count, ModuleCatalog.All.Select(m => m.Icon).Distinct(StringComparer.Ordinal).Count());
        Assert.All(ModuleCatalog.All.GroupBy(m => m.Group), g => Assert.InRange(g.Count(), g.Key == ToolGroup.GitHub ? 1 : 3, 10)); // GitHub starts with one, and has room for more
        Assert.Equal(Enum.GetValues<ToolGroup>().Order(), ModuleCatalog.All.Select(m => m.Group).Distinct().Order());
    }

    [Fact]
    public void Folded_groups_of_older_versions_stay_folded()
    {
        var store = new HubSettingsStore(SettingsPath);
        store.SaveShell(new ShellSettings { CollapsedGroups = [".NET projects", "Text", "IIS, web.config and SQL"] });
        var vm = NewShell(store);
        var folded = vm.Entries.OfType<GroupHeaderViewModel>().Where(h => h.IsCollapsed).Select(h => h.Title);
        Assert.Equal(["Packages and SDKs", "Configuration", "Build and diagnose", "Upgrade", "Data and SQL", "Text"], folded);
    }

    [Fact]
    public void The_side_bar_becomes_a_rail_and_remembers_it()
    {
        var store = new HubSettingsStore(SettingsPath);
        var vm = NewShell(store);
        Assert.False(vm.IsRail);
        vm.SearchText = "jwt";
        vm.ToggleSideBarCommand.Execute(null);
        Assert.True(vm.IsRail);
        Assert.Equal(string.Empty, vm.SearchText);
        Assert.True(NewShell(new HubSettingsStore(SettingsPath)).IsRail);

        // Ctrl+K opens it for the search only.
        vm.OpenSearch();
        Assert.False(vm.IsRail);
        vm.SearchText = "jwt";
        vm.OpenFirstResult();
        Assert.True(vm.IsRail);
        Assert.Equal("jwt", vm.SelectedTool?.Id);
        Assert.Equal(string.Empty, vm.SearchText);
    }

    [Fact]
    public void A_narrow_window_shows_the_rail_without_changing_the_setting()
    {
        var store = new HubSettingsStore(SettingsPath);
        var vm = NewShell(store);
        vm.IsNarrow = true;
        Assert.True(vm.IsRail);
        vm.ToggleSideBarCommand.Execute(null);
        Assert.False(vm.IsRail);
        vm.IsNarrow = false;
        Assert.False(vm.IsRail);
        Assert.False(store.LoadShell().SideBarCollapsed);
    }

    [Fact]
    public void Search_marks_the_tool_that_Enter_opens()
    {
        var vm = NewShell(new HubSettingsStore(SettingsPath));
        vm.SearchText = "jwt";
        Assert.Equal(["jwt"], vm.Tools.Where(t => t.IsBestMatch).Select(t => t.Id));
        vm.SearchText = string.Empty;
        Assert.DoesNotContain(vm.Tools, t => t.IsBestMatch);
    }

    [Fact]
    public void Home_keeps_the_favourites_and_forgets_the_tips()
    {
        var store = new HubSettingsStore(SettingsPath);
        var vm = NewShell(store);
        Assert.False(vm.HasFavorites);
        Assert.True(vm.ShowsAllTools);
        vm.ToggleFavoriteCommand.Execute(vm.Tools.Single(t => t.Id == "jwt"));
        Assert.Equal(["jwt"], vm.Favorites.Select(t => t.Id));
        Assert.True(vm.ShowsTips);
        vm.HideTipsCommand.Execute(null);
        Assert.False(vm.ShowsTips);
        var next = NewShell(new HubSettingsStore(SettingsPath));
        Assert.False(next.ShowsTips);
        Assert.False(next.ShowsAllTools);
    }

    [Fact]
    public async Task Home_says_what_the_workspace_needs()
    {
        Repository("shop", "net8.0");
        Repository("stock", "net10.0");
        Repository("tidy", "net10.0");
        var store = new HubSettingsStore(SettingsPath);
        new SettingsStore(store).SaveLastCheck(new PackageCheckResult { Folder = _dir, CheckedAt = Clock.Now.AddHours(-3), Packages = 9, Vulnerable = 1 });
        using var home = NewHome(store, _dir, Git());
        await home.ShowAsync();

        Assert.Equal([("1", "of 3 repositories", "warn"), ("1", "as of the last fetch", "warn"), ("1", "of 3 projects", "bad"), ("1", "checked 3 hours ago", "bad")],
            home.Stats.Select(s => (s.Value, s.Detail, s.State)));
        Assert.Equal(["stock", "shop"], home.Attention.Select(r => r.Name));
        Assert.False(home.IsReading);
    }

    [Fact]
    public async Task Home_only_asks_git_for_what_is_on_the_disk_and_not_again_at_once()
    {
        Repository("shop", "net10.0");
        var git = Git();
        using var home = NewHome(new HubSettingsStore(SettingsPath), _dir, git);
        await home.ShowAsync();
        await home.ShowAsync();
        var commands = git.ReceivedCalls().Select(c => ((IReadOnlyList<string>)c.GetArguments()[1]!)[0]).ToList();
        Assert.Equal(["status", "log", "for-each-ref"], commands);
    }

    [Fact]
    public async Task Home_without_git_or_a_check_doesnt_say_all_is_well()
    {
        Repository("shop", "net10.0");
        var git = Substitute.For<IGitRunner>();
        var store = new HubSettingsStore(SettingsPath);
        new SettingsStore(store).SaveLastCheck(new PackageCheckResult { Folder = Path.Combine(_dir, "other"), Vulnerable = 0 });
        using var home = NewHome(store, _dir, git);
        await home.ShowAsync();
        Assert.Equal(["git didn't answer", "git didn't answer", "of 1 project", "not checked yet"], home.Stats.Select(s => s.Detail));
        Assert.Equal([HomeStatViewModel.Unknown, HomeStatViewModel.Unknown, "0", HomeStatViewModel.Unknown], home.Stats.Select(s => s.Value));
    }

    [Fact]
    public async Task Home_without_a_workspace_reads_nothing_and_a_tool_turned_off_shows_no_number()
    {
        var git = Substitute.For<IGitRunner>();
        using var home = NewHome(new HubSettingsStore(SettingsPath), null, git, "project-inventory");
        Assert.Equal(["Not committed", "Behind the remote", "Vulnerable packages"], home.Stats.Select(s => s.Title));
        await home.ShowAsync();
        Assert.Empty(git.ReceivedCalls());
        Assert.All(home.Stats, s => Assert.Equal(HomeStatViewModel.Unknown, s.Value));
    }

    [Theory]
    [InlineData(null, "Choose a folder...")]
    [InlineData("  ", "Choose a folder...")]
    [InlineData("/code/repos/", "repos")]
    [InlineData("\"/code/my repos\"", "my repos")]
    [InlineData("/", "/")]
    public void The_folder_button_shows_the_folders_own_name(string? folder, string expected) =>
        Assert.Equal(expected, FolderPicker.NameOf(folder));

    private void Repository(string name, string framework)
    {
        Directory.CreateDirectory(Path.Combine(_dir, name, ".git"));
        File.WriteAllText(Path.Combine(_dir, name, name + ".csproj"),
            $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>{framework}</TargetFramework></PropertyGroup></Project>");
    }

    /// <summary>shop has a changed file, stock is two commits behind, any other is clean.</summary>
    private static IGitRunner Git()
    {
        var git = Substitute.For<IGitRunner>();
        git.RunAsync(default!, default!, default, default).ReturnsForAnyArgs(call =>
        {
            var name = Path.GetFileName(call.ArgAt<string>(0));
            if (call.ArgAt<IReadOnlyList<string>>(1)[0] != "status")
            {
                return new GitResult(0, string.Empty, string.Empty);
            }

            var output = "# branch.oid 1234\n# branch.head main\n# branch.upstream origin/main\n"
                + (name == "stock" ? "# branch.ab +0 -2\n" : "# branch.ab +0 -0\n")
                + (name == "shop" ? "1 .M N... 100644 100644 100644 1234 1234 Program.cs\n" : string.Empty);
            return new GitResult(0, output, string.Empty);
        });
        return git;
    }

    private static HomeViewModel NewHome(HubSettingsStore store, string? folder, IGitRunner git, string? off = null)
    {
        var home = new HomeViewModel(new Workspace(folder), store, git, new Clock());
        home.SetTools([.. ModuleCatalog.All.Where(m => m.Id != off).Select(m => new ToolItemViewModel(m))]);
        return home;
    }

    private static MainWindowViewModel NewShell(HubSettingsStore store)
    {
        var vm = new MainWindowViewModel(ModuleCatalog.All, store, Substitute.For<IUpdateService>());
        vm.Host = TestHost.Create(store, vm);
        return vm;
    }

    private sealed class Clock : TimeProvider
    {
        public static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
