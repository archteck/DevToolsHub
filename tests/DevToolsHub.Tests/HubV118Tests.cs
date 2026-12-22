using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>1.18.0: the dependabot.yml tool.</summary>
public sealed class HubV118Tests : IDisposable
{
    private const string File1 = """
        # Our updates
        version: 2

        updates:
          # Packages of the solution
          - package-ecosystem: "nuget" # the main one
            directory: "/"
            schedule:
              interval: "weekly" # not daily!
              day: wednesday
            open-pull-requests-limit: 5
            registries:
              - feed
            groups:
              all-nuget:
                patterns:
                  - "*"

          # Workflows
          - package-ecosystem: 'github-actions'
            directory: /
            schedule: { interval: 'monthly' }

        registries:
          feed:
            type: nuget-feed
            url: https://example.com/index.json

        """;

    private static readonly TimeZoneInfo s_lisbon = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
    private static readonly DateTimeOffset s_now = new(2026, 12, 22, 14, 0, 0, TimeSpan.Zero); // a Tuesday

    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v118-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => s_now;

        public override TimeZoneInfo LocalTimeZone => s_lisbon;
    }

    private sealed class FakeGit(string? remote) : IGitRunner
    {
        public Task<GitResult?> RunAsync(string repository, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult<GitResult?>(remote is null ? new GitResult(2, string.Empty, "error: No such remote 'origin'") : new GitResult(0, remote + "\n", string.Empty));
    }

    private string Repo(params string[] files)
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".git"));
        foreach (var file in files)
        {
            var path = Path.Combine(_dir, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        return _dir;
    }

    // ---------------------------------------------------------------- changing the text

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void A_change_touches_only_its_line(string newLine)
    {
        var text = File1.ReplaceLineEndings(newLine);
        var changed = Dependabot.SetOption(text, 0, ["schedule", "interval"], "daily");
        Assert.Equal(text.Replace("\"weekly\" # not daily!", "\"daily\"  # not daily!", StringComparison.Ordinal), changed);

        changed = Dependabot.SetOption(text, 0, ["schedule", "day"], "friday");
        Assert.Equal(text.Replace("day: wednesday", "day: friday", StringComparison.Ordinal), changed);

        // The same value writes nothing.
        Assert.Same(text, Dependabot.SetOption(text, 0, ["schedule", "day"], "wednesday"));
    }

    [Fact]
    public void New_keys_go_after_the_last_one_and_a_time_is_quoted()
    {
        var changed = Dependabot.SetOption(File1.ReplaceLineEndings("\n"), 0, ["schedule", "time"], "06:00");
        Assert.Contains("      day: wednesday\n      time: \"06:00\"\n    open-pull-requests-limit: 5\n", changed, StringComparison.Ordinal);

        // cooldown doesn't exist yet: made on the way, before the comment of the next entry; and taken out whole.
        var cooled = Dependabot.SetOption(changed, 0, ["cooldown", "default-days"], 7);
        Assert.Contains("          - \"*\"\n    cooldown:\n      default-days: 7\n\n  # Workflows\n", cooled, StringComparison.Ordinal);
        Assert.Equal(changed, Dependabot.SetOption(cooled, 0, ["cooldown", "default-days"], null));
    }

    [Fact]
    public void A_schedule_written_on_one_line_is_opened_to_change_it()
    {
        var changed = Dependabot.SetInterval(File1.ReplaceLineEndings("\n"), 1, "cron");
        Assert.Contains("    schedule:\n      interval: \"cron\"\n      cronjob: \"0 9 * * 1\"\n\nregistries:", changed, StringComparison.Ordinal);
        var back = Dependabot.Parse(Dependabot.SetInterval(changed, 1, "weekly")).Updates[1].Schedule;
        Assert.Equal(new DependabotSchedule("weekly"), back);
    }

    [Fact]
    public void Removing_an_entry_takes_its_comment_and_adding_it_puts_it_at_the_end()
    {
        var text = File1.ReplaceLineEndings("\n");
        var entry = Dependabot.Parse(text).Updates[0].Node;
        var removed = Dependabot.Remove(text, 0);
        Assert.DoesNotContain("Packages of the solution", removed, StringComparison.Ordinal);
        Assert.Contains("# Our updates", removed, StringComparison.Ordinal);
        Assert.Contains("  # Workflows\n  - package-ecosystem: 'github-actions'", removed, StringComparison.Ordinal);

        var added = Dependabot.Parse(Dependabot.Add(removed, entry)).Updates;
        Assert.Equal(["github-actions", "nuget"], added.Select(u => u.Ecosystem));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(entry, added[1].Node));

        // The last ones out leave an empty list, which takes entries again.
        var empty = Dependabot.Remove(Dependabot.Remove(text, 0), 0);
        Assert.Contains("updates: []", empty, StringComparison.Ordinal);
        Assert.Single(Dependabot.Parse(Dependabot.Add(empty, entry)).Updates);
    }

    [Fact]
    public void The_dash_moves_when_the_first_key_of_an_entry_goes()
    {
        const string text = "version: 2\nupdates:\n- labels:\n    - a\n  package-ecosystem: nuget\n  directory: /\n";
        Assert.Equal("version: 2\nupdates:\n- package-ecosystem: nuget\n  directory: /\n", Dependabot.SetList(text, 0, "labels", []));
    }

    [Fact]
    public void Text_shared_by_an_anchor_is_refused_instead_of_changing_both()
    {
        const string text = "version: 2\nupdates:\n  - package-ecosystem: nuget\n    directory: /\n    schedule: &s\n      interval: weekly\n  - package-ecosystem: npm\n    directory: /\n    schedule: *s\n";
        Assert.Throws<YamlPatchException>(() => Dependabot.SetOption(text, 0, ["schedule", "interval"], "daily"));
        Assert.Equal("daily", Dependabot.Parse(Dependabot.SetOption(text, 1, ["schedule", "interval"], "daily")).Updates[1].Schedule.Interval);
    }

    [Fact]
    public void Grouping_and_ignore_rules_go_and_come_back()
    {
        var text = File1.ReplaceLineEndings("\n");
        DependabotUpdate First(string t) => Dependabot.Parse(t).Updates[0];
        Assert.Equal(DependabotGrouping.Together, First(text).Grouping);
        Assert.Equal(DependabotGrouping.Separate, Dependabot.Parse(text).Updates[1].Grouping);

        var apart = Dependabot.SetGrouping(text, 0, DependabotGrouping.MajorsApart);
        Assert.Equal(DependabotGrouping.MajorsApart, First(apart).Grouping);
        Assert.Equal(text, Dependabot.SetGrouping(apart, 0, DependabotGrouping.Together));

        var ignoring = Dependabot.SetIgnoredPackages(Dependabot.SetSkipMajors(text, 0, true), 0, ["Contoso.*", "Fabrikam"]);
        Assert.True(First(ignoring).SkipsMajors);
        Assert.Equal(["Contoso.*", "Fabrikam"], First(ignoring).IgnoredPackages);

        // A rule written by hand stays when the others go.
        var own = Dependabot.SetOption(text, 0, ["ignore"], new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["dependency-name"] = "Northwind", ["versions"] = new System.Text.Json.Nodes.JsonArray("7.*") }));
        var mixed = Dependabot.SetIgnoredPackages(Dependabot.SetSkipMajors(own, 0, true), 0, ["Fabrikam"]);
        Assert.Equal(own, Dependabot.SetIgnoredPackages(Dependabot.SetSkipMajors(mixed, 0, false), 0, []));
        Assert.Equal(text, Dependabot.SetIgnoredPackages(Dependabot.SetSkipMajors(ignoring, 0, false), 0, []));
    }

    [Fact]
    public void Folders_use_directory_for_one_and_directories_for_more()
    {
        var two = Dependabot.SetDirectories(File1, 0, ["/src/A", "/src/B"]);
        Assert.Equal(["/src/A", "/src/B"], Dependabot.Parse(two).Updates[0].Directories);
        Assert.Null(Dependabot.Parse(two).Updates[0].Node["directory"]);
        Assert.Equal(["/"], Dependabot.Parse(Dependabot.SetDirectories(two, 0, ["/"])).Updates[0].Directories);
        Assert.NotNull(Dependabot.Parse(Dependabot.SetDirectories(two, 0, ["/src/*"])).Updates[0].Node["directories"]);
    }

    // ---------------------------------------------------------------- when it runs

    private static string[] Runs(DependabotSchedule schedule, int days) =>
        [.. schedule.Between(s_now, s_now.AddDays(days), s_lisbon).Select(r => r.At?.ToString("yyyy-MM-dd HH:mm zzz", null) ?? r.Day.ToString("yyyy-MM-dd", null))];

    [Fact]
    public void Each_interval_runs_on_the_days_github_documents()
    {
        Assert.Equal(["2026-12-22", "2026-12-23", "2026-12-24", "2026-12-25", "2026-12-28"], Runs(new("daily"), 7));
        Assert.Equal(["2026-12-28", "2027-01-04"], Runs(new("weekly"), 14));
        Assert.Equal(["2026-12-23"], Runs(new("weekly", "wednesday"), 7));
        Assert.Equal(["2027-01-01", "2027-02-01"], Runs(new("monthly"), 60));
        Assert.Equal(["2027-01-01", "2027-04-01", "2027-07-01"], Runs(new("quarterly"), 200));
        Assert.Equal(["2027-01-01", "2027-07-01"], Runs(new("semiannually"), 370));
        Assert.Equal(["2027-01-01", "2028-01-01"], Runs(new("yearly"), 400));
        Assert.Equal(["2026-12-28 09:00 +00:00"], Runs(new("cron", Cron: "0 9 * * 1"), 7));
    }

    [Fact]
    public void Times_are_moved_to_the_local_clock()
    {
        // 14:00 today already passed; the next one is on Wednesday.
        Assert.Equal(["2026-12-23 14:00 +00:00"], Runs(new("daily", Time: "14:00"), 2));

        // Tuesday 02:00 in Tokyo is still Monday in Lisbon, and in summer an hour later there.
        var tokyo = new DependabotSchedule("weekly", "tuesday", "02:00", "Asia/Tokyo");
        Assert.Equal("2026-12-28 17:00 +00:00", Runs(tokyo, 8)[0]);
        Assert.Equal("2027-06-21 18:00 +01:00", Runs(tokyo, 185)[^1]);
        Assert.Equal("Every Tuesday at 02:00 (Asia/Tokyo)", tokyo.Describe());

        // 01:30 doesn't exist in Lisbon on the last Sunday of March.
        Assert.Contains("2027-03-28 02:30 +01:00", Runs(new("weekly", "sunday", "01:30", "Europe/Lisbon"), 100));
    }

    [Theory]
    [InlineData("hourly", null, null, null, null)]
    [InlineData("weekly", "segunda", null, null, null)]
    [InlineData("daily", null, "9h", null, null)]
    [InlineData("daily", null, "09:00", "Lisboa", null)]
    [InlineData("cron", null, null, null, "every day at 5pm")]
    [InlineData(null, null, null, null, null)]
    public void A_schedule_that_cant_be_read_says_why_and_has_no_dates(string? interval, string? day, string? time, string? zone, string? cron)
    {
        var schedule = new DependabotSchedule(interval, day, time, zone, cron);
        Assert.NotNull(schedule.Problem);
        Assert.Equal(schedule.Problem, schedule.Describe());
        Assert.Empty(Runs(schedule, 30));
    }

    // ---------------------------------------------------------------- what the repository has

    [Fact]
    public void Finds_what_the_repository_has_and_the_folders_nuget_starts_from()
    {
        var repo = Repo("src/App.slnx", "src/App/App.csproj", "global.json", ".github/workflows/ci.yml", "web/package.json", "web/node_modules/x/package.json",
            "src/App/Dockerfile", "external/Lib/Lib.csproj");
        File.WriteAllText(Path.Combine(repo, ".gitmodules"), "[submodule \"Lib\"]\n\tpath = external/Lib\n\turl = https://example.com/lib.git\n");
        var sources = Dependabot.Detect(repo, TestContext.Current.CancellationToken);
        Assert.Equal(["nuget /src", "dotnet-sdk /", "github-actions /", "npm /web", "docker /src/App", "gitsubmodule /"],
            sources.Select(s => s.Ecosystem + " " + string.Join(' ', s.Directories)));

        var text = Dependabot.Create(sources, "Europe/Lisbon");
        var file = Dependabot.Parse(text);
        Assert.Equal(6, file.Updates.Count);
        Assert.All(file.Updates, u => Assert.Equal("Every Monday at 09:00 (Europe/Lisbon)", u.Schedule.Describe()));
        Assert.All(file.Updates, u => Assert.Equal(DependabotGrouping.Together, u.Grouping));
        Assert.Empty(Dependabot.Problems(text, file, repo, sources));

        var wrong = Dependabot.SetDirectories(text, 0, ["/"]);
        Assert.Contains("Use /src.", Assert.Single(Dependabot.Problems(wrong, Dependabot.Parse(wrong), repo, sources)), StringComparison.Ordinal);
    }

    [Fact]
    public void Problems_are_said_before_github_refuses_the_file()
    {
        var repo = Repo("App.csproj");
        const string text = "updates:\n  - package-ecosystem: nugget\n    directory: /nowhere\n    schedule:\n      interval: daily\n      time: 09:00\n"
                            + "  - package-ecosystem: nuget\n    directory: /\n    schedule:\n      interval: daily\n  - package-ecosystem: nuget\n    directory: /\n    schedule:\n      interval: daily\n";
        var problems = string.Join('\n', Dependabot.Problems(text, Dependabot.Parse(text), repo, []));
        Assert.Contains("version: 2", problems, StringComparison.Ordinal);
        Assert.Contains("in quotes", problems, StringComparison.Ordinal);
        Assert.Contains("\"nugget\"", problems, StringComparison.Ordinal);
        Assert.Contains("/nowhere doesn't exist", problems, StringComparison.Ordinal);
        Assert.Contains("more than once", problems, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://github.com/contoso/shop.git", "https://github.com/contoso/shop")]
    [InlineData("git@github.com:contoso/shop.api.git", "https://github.com/contoso/shop.api")]
    [InlineData("ssh://git@github.com/contoso/shop", "https://github.com/contoso/shop")]
    [InlineData("https://user@github.com/contoso/shop", "https://github.com/contoso/shop")]
    [InlineData("https://dev.azure.com/contoso/_git/shop", null)]
    [InlineData("https://example.com/github.com/contoso/shop", null)]
    public void Knows_a_github_remote(string remote, string? url) => Assert.Equal(url, Dependabot.GitHubUrl(remote));

    // ---------------------------------------------------------------- the tool

    private async Task<(DependabotViewModel Vm, TestHost.ListNotifier Notes)> OpenAsync(string? remote = "https://github.com/contoso/shop.git")
    {
        var notes = new TestHost.ListNotifier();
        var host = TestHost.Create(Path.Combine(_dir, "settings.json"), notes);
        host.Workspace.SetFolder(_dir);
        var vm = new DependabotViewModel(host, new FakeGit(remote), new Clock());
        await vm.StartAsync();
        for (var i = 0; i < 200 && (vm.Updates.Count == 0 || (vm.GitHubPage ?? vm.HostWarning) is null); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        return (vm, notes);
    }

    [Fact]
    public async Task Creates_changes_and_saves_the_file()
    {
        var repo = Repo("App.slnx", "App/App.csproj", "global.json", ".github/workflows/ci.yml");
        var (vm, _) = await OpenAsync();
        Assert.Equal("Never", vm.NextText);
        Assert.Equal("https://github.com/contoso/shop/network/updates", vm.GitHubPage);
        Assert.All(vm.Updates, u => Assert.False(u.IsOn));

        vm.CreateCommand.Execute(null);
        Assert.Equal(("Mon 28 Dec 2026, 09:00", "NuGet packages, .NET SDK (global.json), GitHub Actions"), (vm.NextText, vm.NextWhat));
        Assert.Equal(["28", "4"], vm.Days.Where(d => d.Runs).Select(d => d.Number));

        var nuget = vm.Updates[0];
        nuget.Interval = nuget.Intervals.Single(i => i.Value == "daily");
        Assert.Same(nuget, vm.Updates[0]);
        Assert.DoesNotContain("day: \"monday\"", vm.Text[..vm.Text.IndexOf("dotnet-sdk", StringComparison.Ordinal)], StringComparison.Ordinal);
        Assert.Equal(("Wed 23 Dec 2026, 09:00", "NuGet packages"), (vm.NextText, vm.NextWhat));

        nuget.Time = nuget.Times[0];
        Assert.Equal("Every weekday, Monday to Friday, at a time GitHub picks", nuget.ScheduleText);
        nuget.SkipMajors = true;
        nuget.Ignored = "Contoso.*, ";
        nuget.Cooldown = nuget.Cooldowns.Single(c => c.Value == "7");

        // Off and on again brings its options back.
        vm.ToggleCommand.Execute(nuget);
        Assert.False(vm.SelectedUpdate!.IsOn);
        Assert.Equal(2, Dependabot.Parse(vm.Text).Updates.Count);
        vm.ToggleCommand.Execute(vm.SelectedUpdate);
        Assert.True(vm.SelectedUpdate!.IsOn);
        Assert.True(vm.SelectedUpdate.SkipMajors);
        Assert.Equal("Contoso.*", vm.SelectedUpdate.Ignored);
        Assert.Equal("7", vm.SelectedUpdate.Cooldown!.Value);

        vm.UseForAllCommand.Execute(null);
        Assert.All(Dependabot.Parse(vm.Text).Updates, u => Assert.Equal(("daily", 7), (u.Schedule.Interval, u.CooldownDays)));

        Assert.True(vm.IsDirty);
        vm.SaveCommand.Execute(null);
        Assert.False(vm.IsDirty);
        Assert.Equal("3 checks", vm.Selected!.StateText);
        Assert.Equal(vm.Text, await File.ReadAllTextAsync(Path.Combine(repo, ".github", "dependabot.yml"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Typing_in_the_text_changes_the_options_and_an_error_is_not_saved()
    {
        Repo("App.csproj");
        Directory.CreateDirectory(Path.Combine(_dir, ".github"));
        await File.WriteAllTextAsync(Path.Combine(_dir, ".github", "dependabot.yaml"), File1, TestContext.Current.CancellationToken);
        var (vm, notes) = await OpenAsync("https://dev.azure.com/contoso/_git/shop");
        Assert.True(vm.HasHostWarning);
        Assert.EndsWith("dependabot.yaml", vm.FilePath, StringComparison.Ordinal);
        Assert.Equal("wednesday", vm.Updates[0].Day!.Value);

        vm.Text = vm.Text.Replace("day: wednesday", "day: friday", StringComparison.Ordinal);
        Assert.Equal("friday", vm.Updates[0].Day!.Value);
        Assert.Equal("Fri 25 Dec 2026, any time", vm.NextText);

        // Lists that leave the screen write null, which changes nothing.
        var before = vm.Text;
        (vm.Updates[0].Interval, vm.Updates[0].Day, vm.Updates[0].Time, vm.Updates[0].TimeZone, vm.Updates[0].Grouping, vm.Updates[0].Limit, vm.Updates[0].Cooldown) = (null, null, null, null, null, null, null);
        Assert.Equal(before, vm.Text);

        // Paused with a limit of 0: not on the calendar.
        vm.Updates[0].Limit = vm.Updates[0].Limits.Single(l => l.Value == "0");
        Assert.Equal(("Fri 1 Jan 2027, any time", "GitHub Actions"), (vm.NextText, vm.NextWhat));

        vm.Text += "  broken: [";
        Assert.True(vm.HasError);
        vm.SaveCommand.Execute(null);
        Assert.Contains(notes.Messages, m => m.StartsWith("Not saved", StringComparison.Ordinal));
        Assert.True(vm.IsDirty);
    }
}
