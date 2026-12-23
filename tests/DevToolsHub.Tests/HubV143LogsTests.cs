using System.Text.RegularExpressions;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;
using TempDir = DevToolsHub.Tests.DotnetEnv.TempDir;

namespace DevToolsHub.Tests;

/// <summary>The log viewer follows several files and folders, keeps filters with a name, and takes less memory.</summary>
public sealed class HubV143LogsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Write(string name, string text)
    {
        var path = Path.Combine(_temp.Root, name);
        File.WriteAllText(path, text);
        return path;
    }

    private void Append(string name, string text) => File.AppendAllText(Path.Combine(_temp.Root, name), text);

    private static string Messages(JsonLogsViewModel vm) => string.Join(' ', vm.Entries.Select(e => e.Message));

    private static JsonLogsViewModel NewViewModel(int maxFollowed = 200_000) => new(TestHost.Memory()) { MaxFollowedEvents = maxFollowed };

    // ------------------------------------------------------------ the texts of the events

    [Fact]
    public void An_event_gives_back_its_texts()
    {
        var pack = new LogPack();
        var longText = new string('é', 70_000);
        KeyValuePair<string, string>[] properties = [new("Order", "42"), new("City", "Évora 🌞"), new("Empty", ""), new("Long", longText)];
        var time = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.FromMinutes(330));
        var entries = Enumerable.Range(0, 300).Select(i => new LogEntry(i, time, LogLevel.Error, $"order {i} paid", i % 2 == 0 ? null : "boom", "Shop", properties, $"x order {i} paid", pack)).ToList();
        for (var i = 0; i < entries.Count; i++)
        {
            Assert.Equal(($"order {i} paid", $"x order {i} paid", i % 2 == 0 ? null : "boom", time), (entries[i].Message, entries[i].Raw, entries[i].Exception, entries[i].Timestamp));
            Assert.Equal(time.Offset, entries[i].Timestamp!.Value.Offset);
            Assert.Equal(properties, entries[i].Properties);
        }

        Assert.Equal("Évora 🌞", entries[7].Property("City"));
        Assert.Null(entries[7].Property("city"));
        Assert.True(Fits("évora order==42 -order==4"));
        Assert.True(Fits("ORDER=4 " + longText));
        Assert.False(Fits("\"x order\"")); // only in the line it was read from
        Assert.True(JsonLogs.Matches(entries[7], new(new HashSet<LogLevel> { LogLevel.Error }) { Pattern = new("city=é.ora", RegexOptions.IgnoreCase) }));
        Assert.Null(new LogEntry(1, null, LogLevel.Error, "", null, null, [], "").Timestamp);

        bool Fits(string search) => JsonLogs.Matches(entries[7], new(new HashSet<LogLevel> { LogLevel.Error }, search));
    }

    [Fact]
    public void A_stack_trace_goes_with_its_event_and_the_others_stay_whole()
    {
        var entries = new List<LogEntry>();
        TextLogs.ParseLines("2026-12-23 10:00:00 [INF] first\n2026-12-23 10:00:01 [ERR] second\nSystem.Exception: x\n   at Shop.Run()\n2026-12-23 10:00:02 [INF] third\n", 1, entries, TextLogFormat.Choose("2026-12-23 10:00:00 [INF] first")!);
        Assert.Equal(["first", "second", "third"], entries.Select(e => e.Message));
        Assert.Equal("System.Exception: x\n   at Shop.Run()", entries[1].Exception);
        Assert.Equal("2026-12-23 10:00:01 [ERR] second\nSystem.Exception: x\n   at Shop.Run()", entries[1].Raw);
    }

    [Fact]
    public void A_big_log_is_read_in_pieces_and_nothing_is_lost()
    {
        var filler = new string('x', 300);
        var lines = Enumerable.Range(0, 30_000).Select(i => $"2026-12-23 10:00:00 [INF] event {i} {filler}{(i % 10 == 0 ? "\n   at Shop.Run()" : string.Empty)}").ToList();
        lines[15_000] += new string('y', 9_000_000); // longer than a piece
        var path = Write("big.log", string.Join('\n', lines));
        var read = new FollowedLog(path, null).Read(cancel: TestContext.Current.CancellationToken);
        Assert.Equal(lines, read.Added.Select(e => e.Raw));
        Assert.Equal(33_000, read.Added[^1].Line);
        Assert.Equal(0, read.Skipped);
    }

    [Fact]
    public async Task A_file_with_one_json_array_opens() => await SingleThread.RunAsync(async () =>
    {
        var path = Write("seq.json", """
            [
              { "@t": "2026-12-23T10:00:00Z", "@mt": "a" },
              { "@t": "2026-12-23T10:00:01Z", "@mt": "b" }
            ]
            """);
        using var vm = NewViewModel();
        await vm.OpenFilesAsync([path]);
        Assert.Equal("a b", Messages(vm));

        Assert.Equal(0, await vm.PollAsync());
        File.WriteAllText(path, """[{ "@t": "2026-12-23T10:00:00Z", "@mt": "a" }, { "@t": "2026-12-23T10:00:01Z", "@mt": "b" }, { "@t": "2026-12-23T10:00:02Z", "@mt": "c", "Longer": "than before, by a lot" }]""");
        await vm.PollAsync();
        Assert.Equal("a b c", Messages(vm));
    });

    // ------------------------------------------------------------ following several files

    [Fact]
    public async Task Several_files_are_followed_as_one() => await SingleThread.RunAsync(async () =>
    {
        var api = Write("api.log", "2026-12-23 10:00:00 [INF] a1\n2026-12-23 10:00:05 [ERR] a2\n");
        var worker = Write("worker.log", "2026-12-23 10:00:02 [INF] w1\n");
        using var vm = NewViewModel();
        await vm.OpenFilesAsync([api, worker]);
        Assert.Equal("a1 w1 a2", Messages(vm));

        // Written late by one of them: in its place, and each stack trace with its own event.
        Append("worker.log", "2026-12-23 10:00:04 [ERR] w2\n   at Worker.Run()\n");
        Append("api.log", "   at Api.Run()\n2026-12-23 10:00:06 [INF] a3\n");
        vm.Selected = vm.Entries[2];
        Assert.Equal(2, await vm.PollAsync());
        Assert.Equal("a1 w1 w2 a2 a3", Messages(vm));
        Assert.Equal(("   at Worker.Run()", "   at Api.Run()"), (vm.Entries[2].Exception, vm.Entries[3].Exception));
        Assert.Equal("api.log", vm.Entries[4].File);
        Assert.Same(vm.Entries[3], vm.Selected); // it got more lines and is still the one picked
        Assert.Equal(0, await vm.PollAsync());

        // The filter goes on, and a line without its end isn't there twice when it comes.
        vm.Search = "File==worker.log";
        Append("api.log", "2026-12-23 10:00:07 [INF] a4\n");
        Append("worker.log", "2026-12-23 10:00:08 [INF] w3");
        await vm.PollAsync();
        Assert.Equal("w1 w2 w3", Messages(vm));
        Append("worker.log", "more\n2026-12-23 10:00:09 [INF] w4\n");
        await vm.PollAsync();
        Assert.Equal("w1 w2 w3more w4", Messages(vm));
        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal("a1 w1 w2 a2 a3 a4 w3more w4", Messages(vm));

        // One starts over: the events of the other stay.
        File.WriteAllText(api, "2026-12-23 11:00:00 [INF] again\n");
        await vm.PollAsync();
        Assert.Equal("w1 w2 w3more w4 again", Messages(vm));
        Assert.StartsWith("5 events", vm.Summary, StringComparison.Ordinal);
    });

    [Fact]
    public async Task Following_a_folder_goes_on_in_the_file_of_the_next_day() => await SingleThread.RunAsync(async () =>
    {
        Write("app-20261221.log", "[10:00:00 INF] monday\n");
        Write("app-20261222.log", "[10:00:00 INF] tuesday\n[23:59:58 INF] late\n");
        using var vm = NewViewModel();
        await vm.OpenFolderAsync(_temp.Root);
        vm.View = LogView.Events;
        Assert.True(vm.CanFollow);

        Append("app-20261222.log", "[23:59:59 INF] later\n[00:00:01 INF] midnight\n");
        await vm.PollAsync();
        Assert.Equal("monday tuesday late later midnight", Messages(vm));
        Assert.StartsWith("2026-12-23 00:00:01", vm.Entries[^1].Time, StringComparison.Ordinal);

        Write("app-20261223.log", "[00:00:02 INF] wednesday\n");
        Write("app-20261201.log", "[00:00:02 INF] an old one copied there\n");
        await vm.PollAsync();
        Assert.Equal("monday tuesday late later midnight wednesday", Messages(vm));
        Assert.StartsWith("2026-12-23 00:00:02", vm.Entries[^1].Time, StringComparison.Ordinal);
        Assert.Contains("3 files", vm.Summary, StringComparison.Ordinal);
        Assert.Equal(("Last 3 days", new DateOnly(2026, 12, 23)), (vm.Days!.Text, vm.Days.To));

        Append("app-20261223.log", "[09:00:00 INF] morning\n");
        Assert.Equal(1, await vm.PollAsync());
        Assert.EndsWith("wednesday morning", Messages(vm), StringComparison.Ordinal);

        // A single day that was picked stays that day.
        vm.Days = vm.DayChoices.Single(d => d.From == new DateOnly(2026, 12, 22) && d.To == d.From);
        await WaitAsync(() => !vm.IsReading);
        Write("app-20261224.log", "[09:00:00 INF] thursday\n");
        Assert.Equal(0, await vm.PollAsync());
    });

    [Fact]
    public async Task Following_a_log_over_the_limit_keeps_what_was_opened() => await SingleThread.RunAsync(async () =>
    {
        static string Lines(int from, int count) => string.Concat(Enumerable.Range(from, count).Select(i => $"2026-12-23 10:{i:00}:00 [INF] event {i}\n"));
        var path = Write("a.log", Lines(0, 15));
        using var vm = NewViewModel(maxFollowed: 10);
        await vm.OpenFilesAsync([path]);
        Append("a.log", Lines(15, 10));
        Assert.Equal(10, await vm.PollAsync());
        Assert.Equal((25, "event 0"), (vm.Entries.Count, vm.Entries[0].Message));
        Append("a.log", Lines(25, 1));
        Assert.Equal(1, await vm.PollAsync());
        Assert.Contains("the oldest 3 left the list", vm.Summary, StringComparison.Ordinal);
    });

    [Fact]
    public async Task Following_several_files_lets_the_oldest_events_go() => await SingleThread.RunAsync(async () =>
    {
        static string Lines(string who, int from, int count) => string.Concat(Enumerable.Range(from, count).Select(i => $"2026-12-23 10:{i:00}:00 [INF] {who}{i}\n"));
        var paths = new[] { Write("a.log", Lines("a", 0, 5)), Write("b.log", Lines("b", 0, 5)) };
        using var vm = NewViewModel(maxFollowed: 20);
        await vm.OpenFilesAsync(paths);
        Append("a.log", Lines("a", 5, 8));
        Append("b.log", Lines("b", 5, 8));
        Assert.Equal(16, await vm.PollAsync());
        Assert.Equal(18, vm.Entries.Count);
        Assert.Contains("the oldest 8 left the list", vm.Summary, StringComparison.Ordinal);
        Assert.Equal("a4 b4 a5", string.Join(' ', vm.Entries.Take(3).Select(e => e.Message)));
        Append("a.log", Lines("a", 13, 1));
        Assert.Equal(1, await vm.PollAsync());
        Assert.Equal("a13", vm.Entries[^1].Message);
    });

    [Fact]
    public async Task Follow_stays_on_from_one_log_to_the_next() => await SingleThread.RunAsync(async () =>
    {
        var (a, b) = (Write("a.log", "2026-12-23 10:00:00 [INF] a\n"), Write("b.log", "2026-12-23 10:00:01 [INF] b\n"));
        using var vm = NewViewModel();
        vm.FollowInterval = TimeSpan.FromMilliseconds(20);
        await vm.OpenFilesAsync([a]);
        vm.Follow = true;
        await vm.OpenFilesAsync([a, b]);
        Append("b.log", "2026-12-23 10:00:02 [INF] c\n");
        await WaitAsync(() => vm.Entries.Count == 3);
        Assert.Equal("a b c", Messages(vm));

        // A file that can't be read leaves the one that is open, still followed.
        await vm.OpenFilesAsync([Path.Combine(_temp.Root, "gone.log")]);
        Append("a.log", "2026-12-23 10:00:03 [INF] d\n");
        await WaitAsync(() => vm.Entries.Count == 4);
        Assert.Equal("a b c d", Messages(vm));

        vm.ReceiveText("2026-12-23 10:00:00 [INF] pasted\n2026-12-23 10:00:00 [INF] too");
        Assert.False(vm.Follow);
        Assert.False(vm.CanFollow);
    });

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    // ------------------------------------------------------------ saved filters

    [Fact]
    public void A_filter_is_saved_with_a_name_and_used_in_another_log()
    {
        const string Log = "2026-12-23 10:00:00 [INF] order 1\n2026-12-23 10:30:00 [ERR] order 2\n2026-12-23 10:40:00 [ERR] stock 3\n2026-12-23 10:41:00 [WRN] order 4\n";
        var host = TestHost.Memory();
        var vm = new JsonLogsViewModel(host);
        vm.ReceiveText(Log);
        vm.FilterName = "Orders that fail";
        Assert.False(vm.SaveFilterCommand.CanExecute(null)); // nothing to save yet
        Assert.True(vm.HasSaveFilterHint);

        vm.Search = "order";
        vm.From = "-15m";
        vm.Levels.Single(l => l.Level == LogLevel.Information).IsChecked = false;
        vm.Levels.Single(l => l.Level == LogLevel.Warning).IsChecked = false;
        Assert.Equal("order 2", Messages(vm));
        Assert.Equal("Save", vm.SaveFilterText);
        vm.SaveFilterCommand.Execute(null);
        Assert.Equal("Orders that fail", vm.SavedFiltersText);
        Assert.Equal("Without Information, Warning · from -15m · order", Assert.Single(vm.SavedFilters).Description);
        Assert.Empty(vm.FilterName);

        // Another day, another log.
        vm = new JsonLogsViewModel(host);
        vm.ReceiveText(Log.Replace("12-23", "12-24", StringComparison.Ordinal));
        Assert.Equal("Saved filters", vm.SavedFiltersText);
        vm.OnlyExceptions = true;
        vm.UseFilterCommand.Execute(vm.SavedFilters[0]);
        Assert.Equal("order 2", Messages(vm));
        Assert.False(vm.OnlyExceptions);
        Assert.True(vm.SavedFilters[0].IsActive);

        // The order of the list is saved in the same place: neither loses the other.
        vm.SortCommand.Execute(LogSort.Time);
        vm = new JsonLogsViewModel(host);
        Assert.True(vm.IsDescending);
        Assert.Single(vm.SavedFilters);
    }

    [Fact]
    public void A_saved_filter_is_replaced_or_deleted_by_name()
    {
        var host = TestHost.Memory();
        var vm = new JsonLogsViewModel(host);
        vm.ReceiveText("2026-12-23 10:00:00 [INF] a\n2026-12-23 10:30:00 [ERR] b\n");
        foreach (var (name, search) in new[] { ("Zebra", "a"), ("apple", "b") })
        {
            (vm.Search, vm.FilterName) = (search, name);
            vm.SaveFilterCommand.Execute(null);
        }

        Assert.Equal(["apple", "Zebra"], vm.SavedFilters.Select(f => f.Name));
        (vm.Search, vm.FilterName) = ("other", " APPLE ");
        Assert.Equal("Replace", vm.SaveFilterText);
        vm.SaveFilterCommand.Execute(null);
        Assert.Equal(["APPLE other", "Zebra a"], vm.SavedFilters.Select(f => f.Name + " " + f.Description));

        vm.DeleteFilterCommand.Execute(vm.SavedFilters[0]);
        Assert.Equal("APPLE", vm.FilterName); // to save it again
        Assert.Equal("Save", vm.SaveFilterText);
        Assert.Equal(["Zebra"], new JsonLogsViewModel(host).SavedFilters.Select(f => f.Name));

        vm.From = "soon";
        Assert.False(vm.SaveFilterCommand.CanExecute(null)); // no time
        vm.From = string.Empty;
        Assert.True(vm.SaveFilterCommand.CanExecute(null));
    }
}
