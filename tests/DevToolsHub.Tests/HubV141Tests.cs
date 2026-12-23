using System.Globalization;
using System.Text;
using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;
using NSubstitute;
using TempDir = DevToolsHub.Tests.DotnetEnv.TempDir;

namespace DevToolsHub.Tests;

/// <summary>The log viewer finds things by time, puts them in order, counts them and reads several files as one.</summary>
public sealed class HubV141Tests : IDisposable
{
    private const string Shop = """
        2026-12-22 14:29:59.000 [INF] Shop.Orders: Order 1 paid
        2026-12-22 14:30:00.000 [ERR] Shop.Orders: Order 2 failed
        System.TimeoutException: No answer in 30 s
        2026-12-23 14:30:30.500 [WRN] Shop.Stock: Slow query: 900 ms
        2026-12-23 14:31:00.000 [ERR] Shop.Orders: Order 3 failed
        System.TimeoutException: No answer in 31 s
        2026-12-23 14:45:00.000 [INF] Shop.Stock: Cache refreshed
        """;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static DateTimeOffset At(string time) => new(DateTime.SpecifyKind(DateTime.Parse(time, CultureInfo.InvariantCulture), DateTimeKind.Local));

    private static JsonLogsViewModel Open(string text = Shop, IToolHost? host = null)
    {
        var vm = new JsonLogsViewModel(host ?? TestHost.Memory());
        vm.ReceiveText(text);
        return vm;
    }

    private static string Minutes(JsonLogsViewModel vm) => string.Join(' ', vm.Entries.Select(e => e.Time[8..16]));

    private string Write(string name, string text)
    {
        var path = Path.Combine(_temp.Root, name);
        File.WriteAllText(path, text);
        return path;
    }

    // ------------------------------------------------------------ times

    [Theory]
    [InlineData("2026-12-23 14:30", "2026-12-23 15:00", "2026-12-23T14:30", "2026-12-23T15:01")]
    [InlineData("23/12 14:30", "15:00", "2026-12-23T14:30", "2026-12-23T15:01")]
    [InlineData("23/12/2026", "", "2026-12-23", null)]
    [InlineData("", "2026-12-23", null, "2026-12-24")]
    [InlineData("23/12 23:30", "00:30", "2026-12-23T23:30", "2026-12-24T00:31")]
    [InlineData("23:30", "2026-12-23 00:30", "2026-12-22T23:30", "2026-12-23T00:31")]
    [InlineData("14h30", "2026-12-23 15h", "2026-12-23T14:30", "2026-12-23T16:00")]
    [InlineData("-15m", "", "2026-12-23T11:45", null)]
    [InlineData("-2h", "-1h", "2026-12-23T10:00", "2026-12-23T11:00:00.0000001")]
    [InlineData("today 9:00", "", "2026-12-25T09:00", null)]
    [InlineData("yesterday", "yesterday", "2026-12-24", "2026-12-25")]
    [InlineData("30/12", "", "2025-12-30", null)]
    [InlineData("2026-12-23T14:30:15,250", "2026-12-23 14:30:15.250", "2026-12-23T14:30:15.250", "2026-12-23T14:30:15.251")]
    public void A_range_is_read_as_it_is_written(string from, string to, string? start, string? end)
    {
        var (range, error) = LogTimeRange.Parse(from, to, At("2026-12-23T12:00"), false, At("2026-12-25T08:00"));

        Assert.Null(error);
        Assert.False(range!.IsDaily);
        Assert.Equal(start is null ? null : At(start), range.From);
        Assert.Equal(end is null ? null : At(end), range.To);
    }

    [Theory]
    [InlineData("14:3")]
    [InlineData("25:00")]
    [InlineData("31/02")]
    [InlineData("2026-13-01")]
    [InlineData("soon")]
    [InlineData("0/1")]
    [InlineData("-99999999999m")]
    public void What_is_no_time_says_so(string text)
    {
        var (range, error) = LogTimeRange.Parse(text, string.Empty, At("2026-12-23T12:00"), false, At("2026-12-25T08:00"));
        Assert.Null(range);
        Assert.Contains(text, error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_time_without_a_date_is_that_time_on_every_day()
    {
        var (range, _) = LogTimeRange.Parse("14:30", "15:00", null, false, DateTimeOffset.Now);
        Assert.True(range!.Contains(At("2026-12-01T14:30")));
        Assert.True(range.Contains(At("2026-12-02T15:00:59")));
        Assert.False(range.Contains(At("2026-12-02T15:01")));

        (range, _) = LogTimeRange.Parse("23:00", "01:00", null, false, DateTimeOffset.Now);
        Assert.True(range!.Contains(At("2026-12-01T23:30")));
        Assert.True(range.Contains(At("2026-12-02T00:30")));
        Assert.False(range.Contains(At("2026-12-02T12:00")));

        Assert.NotNull(LogTimeRange.Parse("2026-12-24", "2026-12-23", null, false, DateTimeOffset.Now).Error);
        Assert.NotNull(LogTimeRange.Parse("2026-12-24", "", null, true, DateTimeOffset.Now).Error); // the log has no dates
    }

    [Fact]
    public void The_list_shows_only_the_time_asked_for()
    {
        var vm = Open();
        vm.From = "14:30";
        vm.To = "14:30";
        Assert.Equal("22 14:30 23 14:30", Minutes(vm));
        Assert.Contains("every day", vm.WhenNote, StringComparison.Ordinal);

        vm.From = "2026-12-23 14:3"; // still typing: the last time that made sense stays
        Assert.True(vm.IsWhenWrong);
        Assert.Equal(2, vm.Entries.Count);

        vm.ShowLastCommand.Execute("-15m");
        Assert.Equal("23 14:30 23 14:31 23 14:45", Minutes(vm));

        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.HasFilter);
        Assert.Equal(5, vm.Entries.Count);

        vm.Search = "14:30";
        Assert.Equal("22 14:30 23 14:30", Minutes(vm));
    }

    // ------------------------------------------------------------ order

    [Fact]
    public void The_list_goes_by_time_level_or_source_and_newest_first_is_remembered()
    {
        var host = TestHost.Memory();
        var vm = Open(host: host);
        vm.SortCommand.Execute(LogSort.Level);
        Assert.Equal("22 14:30 23 14:31 23 14:30 22 14:29 23 14:45", Minutes(vm));
        vm.SortCommand.Execute(LogSort.Source);
        Assert.Equal(["Orders", "Orders", "Orders", "Stock", "Stock"], vm.Entries.Select(e => e.ShortCategory));
        vm.SortCommand.Execute(LogSort.Time);
        vm.SortCommand.Execute(LogSort.Time);
        Assert.Equal("23 14:45 23 14:31 23 14:30 22 14:30 22 14:29", Minutes(vm));
        Assert.Equal("TIME ↓", vm.TimeTitle);

        vm.OutputTemplate = "half a templ"; // not applied, so not remembered either
        vm.SortCommand.Execute(LogSort.Level);
        vm.SortCommand.Execute(LogSort.Time);
        vm.SortCommand.Execute(LogSort.Time);
        var again = Open(host: host);
        Assert.Equal("23 14:45", Minutes(again)[..8]);
        Assert.Equal(string.Empty, again.OutputTemplate);
    }

    [Fact]
    public void Lines_written_late_go_to_their_time_and_midnight_passes_in_a_log_without_dates()
    {
        var late = JsonLogs.Parse("""
            {"@t":"2026-12-23T10:00:02Z","@mt":"c"}
            {"@t":"2026-12-23T10:00:00Z","@mt":"a"}
            {"@mt":"goes with a"}
            {"@t":"2026-12-23T10:00:01Z","@mt":"b"}
            """).Entries;
        Assert.Equal(["a", "goes with a", "b", "c"], LogOrder.Sort(late, LogSort.Time, false).Select(e => e.Message));

        var night = Open("[23:59:58 INF] a\n[23:59:59 INF] b\n[00:00:01 INF] d\n[23:59:59 INF] c\n[00:00:02 INF] e");
        Assert.Equal(["a", "b", "c", "d", "e"], night.Entries.Select(e => e.Message));
        night.ShowLastCommand.Execute("-2s");
        Assert.Equal(["d", "e"], night.Entries.Select(e => e.Message).Where(m => m is "d" or "e"));
        Assert.DoesNotContain("a", night.Entries.Select(e => e.Message));
    }

    [Fact]
    public async Task Following_goes_on_with_the_newest_first_and_a_time_back_from_it() => await SingleThread.RunAsync(async () =>
    {
        var path = Write("app.log", "2026-12-23 10:00:00 [INF] a\n2026-12-23 10:10:00 [INF] b\n");
        using var vm = new JsonLogsViewModel(TestHost.Memory());
        await vm.OpenFilesAsync([path]);
        vm.SortCommand.Execute(LogSort.Time);
        await File.AppendAllTextAsync(path, "2026-12-23 10:11:00 [INF] c\n", TestContext.Current.CancellationToken);
        await vm.PollAsync();
        Assert.Equal(["c", "b", "a"], vm.Entries.Select(e => e.Message));

        vm.From = "-5m";
        Assert.Equal(["c", "b"], vm.Entries.Select(e => e.Message));
        await File.AppendAllTextAsync(path, "2026-12-23 10:15:30 [INF] d\n", TestContext.Current.CancellationToken);
        await vm.PollAsync();
        Assert.Equal(["d", "c"], vm.Entries.Select(e => e.Message));
    });

    // ------------------------------------------------------------ search

    [Fact]
    public void A_property_can_be_asked_for_whole_and_a_pattern_looks_everywhere()
    {
        var vm = Open("""
            {"@t":"2026-12-23T10:00:00Z","@mt":"a","OrderId":1,"Path":"/api/my orders"}
            {"@t":"2026-12-23T10:00:01Z","@mt":"b","OrderId":1017,"@x":"System.IO.IOException: disk"}
            """);
        vm.Search = "OrderId=1";
        Assert.Equal(2, vm.Entries.Count);
        vm.Search = "OrderId==1";
        Assert.Equal("a", Assert.Single(vm.Entries).Message);
        vm.Search = "-OrderId==1";
        Assert.Equal("b", Assert.Single(vm.Entries).Message);

        vm.UseRegex = true;
        vm.Search = @"OrderId=1$";
        Assert.Equal("a", Assert.Single(vm.Entries).Message);
        vm.Search = @"io\w+: DISK";
        Assert.Equal("b", Assert.Single(vm.Entries).Message);
        vm.Search = "(";
        Assert.True(vm.HasSearchError);
        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.HasSearchError);

        // From the picked event, a value with a space too.
        vm.Selected = vm.Entries[0];
        vm.Choices.Single(c => c.Text.StartsWith("Only Path", StringComparison.Ordinal)).Command.Execute(null);
        Assert.Equal("\"Path==/api/my orders\"", vm.Search);
        Assert.Equal("a", Assert.Single(vm.Entries).Message);
    }

    [Fact]
    public void A_big_log_is_filtered_in_order()
    {
        var text = string.Join('\n', Enumerable.Range(0, 30_000).Select(i => $"2026-12-23 {i / 3600:00}:{i / 60 % 60:00}:{i % 60:00} [INF] Shop.Orders: Order {i}"));
        var entries = JsonLogs.Parse(text, TextLogFormat.Choose(text)).Entries;
        var found = JsonLogs.Filter(entries, new LogFilter(Enum.GetValues<LogLevel>().ToHashSet(), "7"));
        Assert.Equal(entries.Where(e => e.Message.Contains('7', StringComparison.Ordinal)), found);
        Assert.Equal("2026-12-23 00:00:07 [INF] Shop.Orders: Order 7", found[0].Raw);
        Assert.Same(found[0].Category, found[^1].Category);
    }

    [Fact]
    public void The_picked_event_offers_filters_that_keep_it()
    {
        var vm = Open();
        for (var i = 0; i < 5; i++)
        {
            foreach (var text in Pick(i).Choices.Select(c => c.Text).Where(t => !t.StartsWith("Without", StringComparison.Ordinal)).ToList())
            {
                var picked = Pick(i).Selected;
                vm.Choices.Single(c => c.Text == text).Command.Execute(null);
                Assert.True(vm.HasFilter, text);
                Assert.Same(picked, vm.Selected);
            }
        }

        JsonLogsViewModel Pick(int index)
        {
            vm.ClearFiltersCommand.Execute(null);
            vm.Selected = vm.Entries[index];
            return vm;
        }
    }

    [Fact]
    public void What_happened_around_an_event_shows_also_what_the_filter_hides()
    {
        var vm = Open(string.Join('\n', Enumerable.Range(0, 500).Select(i => $"2026-12-23 10:{i / 60:00}:{i % 60:00} [{(i % 200 == 50 ? "ERR" : "INF")}] n{i}")));
        vm.NextErrorCommand.Execute(null);
        vm.NextErrorCommand.Execute(null);
        Assert.Equal("n250", vm.Selected!.Message);
        vm.PreviousErrorCommand.Execute(null);
        Assert.Equal("n50", vm.Selected!.Message);

        vm.Search = "n50";
        Assert.Single(vm.Entries);
        vm.ShowAroundCommand.Execute(null);
        Assert.Equal(("n0", "n150", "n50"), (vm.Entries[0].Message, vm.Entries[^1].Message, vm.Selected!.Message));
        vm.LeaveAroundCommand.Execute(null);
        Assert.Equal("n50", Assert.Single(vm.Entries).Message);
        Assert.NotNull(vm.Selected);
    }

    // ------------------------------------------------------------ counted

    [Fact]
    public void Messages_that_differ_in_numbers_and_ids_count_together()
    {
        var vm = Open();
        vm.IsRepeated = true;
        Assert.Equal((2, "Order 3 failed"), (vm.Groups[0].Count, vm.Groups[0].Last.Message));
        Assert.Equal(4, vm.Groups.Count);
        vm.SelectedGroup = vm.Groups[0];
        Assert.Equal("Order 3 failed", vm.Selected!.Message);

        vm.ShowGroupCommand.Execute(vm.Groups[0]);
        Assert.True(vm.IsEvents);
        Assert.Equal(["Order 2 failed", "Order 3 failed"], vm.Entries.Select(e => e.Message));
        vm.ClearGroupCommand.Execute(null);
        Assert.Equal(5, vm.Entries.Count);
    }

    [Fact]
    public void The_timeline_counts_every_event_once_and_a_piece_of_it_is_a_filter()
    {
        var vm = Open();
        var timeline = vm.Timeline!;
        Assert.InRange(timeline.Buckets.Count, 2, LogTimeline.MaxBuckets);
        Assert.Equal((5, 2, 1), (timeline.Buckets.Sum(b => b.Total), timeline.Buckets.Sum(b => b.Errors), timeline.Buckets.Sum(b => b.Warnings)));

        var last = timeline.Buckets[^1];
        vm.ShowBetween(last.Start, last.Start + timeline.Width);
        Assert.Equal(last.Total, vm.Entries.Count);
        Assert.All(vm.Timeline!.Buckets, b => Assert.InRange(b.Start, last.Start, last.Start + timeline.Width));

        var century = JsonLogs.Parse("""[{"@t":"1970-01-01T00:00:00Z","@mt":"a"},{"@t":"2026-12-23T10:00:00Z","@mt":"b"}]""").Entries;
        Assert.InRange(LogTimeline.Of(century)!.Buckets.Count, 2, LogTimeline.MaxBuckets);
        Assert.Single(LogTimeline.Of([century[0]])!.Buckets);
        Assert.Null(LogTimeline.Of([]));
    }

    [Fact]
    public void The_overview_has_each_day_and_says_which_errors_are_new()
    {
        var overview = LogOverview.Of(JsonLogs.Parse(Shop + "\n2026-12-23 15:00:00.000 [ERR] Shop.Mail: Can't send mail", TextLogFormat.Choose(Shop)).Entries);
        Assert.Equal([(4, 2, 1), (2, 1, 0)], overview.Days.Select(d => (d.Events, d.Errors, d.Warnings)));
        Assert.Equal((3, 1), (overview.Days[0].Hours[14].Events, overview.Days[0].Hours[14].Errors));
        Assert.Equal([("Can't send mail", 1, true), ("Order 3 failed", 2, false)], overview.Problems.Select(p => (p.Group.Last.Message, p.Days, p.IsNew)));

        var vm = Open();
        vm.Search = "Cache";
        vm.IsOverview = true;
        vm.ShowProblemCommand.Execute(vm.Overview!.Problems[0]);
        Assert.Equal(["Order 2 failed", "Order 3 failed"], vm.Entries.Select(e => e.Message));
        vm.ClearFiltersCommand.Execute(null);
        vm.ShowDayCommand.Execute(vm.Overview.Days[1]);
        Assert.Equal("22 14:29 22 14:30", Minutes(vm));
        vm.ShowHourCommand.Execute(vm.Overview.Days[0].Hours[14]);
        Assert.Equal(3, vm.Entries.Count);
    }

    // ------------------------------------------------------------ files and folders

    [Theory]
    [InlineData("app-20261223.log", "2026-12-23")]
    [InlineData("app20261223_001.log", "2026-12-23")]
    [InlineData("app-2026-12-23.txt", "2026-12-23")]
    [InlineData("app-2026122314.log", "2026-12-23")]
    [InlineData("v20269999-20261223.log", "2026-12-23")]
    [InlineData("app-1234567890123.log", null)]
    [InlineData("app.log", null)]
    public void The_day_of_a_file_is_in_its_name(string name, string? day) =>
        Assert.Equal(day, LogFolder.DayInName(name)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    [Fact]
    public async Task Several_files_are_one_log() => await SingleThread.RunAsync(async () =>
    {
        var api = Write("api.log", "2026-12-23 10:00:00 [INF] a\n2026-12-23 10:00:02 [ERR] c\n   at Shop.Run()\n");
        var worker = Write("worker.clef", $$"""{"@t":"{{At("2026-12-23T10:00:01").UtcDateTime:O}}","@mt":"b"}""");
        using var vm = new JsonLogsViewModel(TestHost.Memory());
        await vm.OpenFilesAsync([api, worker]);

        Assert.Equal([("a", "api.log"), ("b", "worker.clef"), ("c", "api.log")], vm.Entries.Select(e => (e.Message, e.File)));
        Assert.Equal("   at Shop.Run()", vm.Entries[2].Exception);
        Assert.False(vm.CanFollow);
        Assert.False(vm.IsReading);
        vm.Search = "File==worker.clef";
        Assert.Equal("b", Assert.Single(vm.Entries).Message);
        vm.Selected = vm.Entries[0];
        Assert.Contains("worker.clef", vm.Details, StringComparison.Ordinal);
    });

    [Fact]
    public async Task A_folder_opens_at_its_last_three_days_and_reads_others_when_asked() => await SingleThread.RunAsync(async () =>
    {
        for (var day = 1; day <= 23; day++)
        {
            Write($"app-202612{day:00}.log", $"[23:59:59 INF] day {day}\n[00:00:01 ERR] after midnight\n"); // times only: the date is in the name
        }

        Write("appsettings.json", """{ "Logging": {} }""");
        var dialogs = Substitute.For<IDialogService>();
        dialogs.PickFolderAsync(Arg.Any<string>(), Arg.Any<string?>()).Returns(_temp.Root);
        var host = Substitute.For<IToolHost>();
        host.Dialogs.Returns(dialogs);
        host.Notifier.Returns(new TestHost.ListNotifier());
        using var vm = new JsonLogsViewModel(host);
        await vm.OpenFolderCommand.ExecuteAsync(null);

        Assert.True(vm.IsOverview);
        Assert.Equal(6, vm.Entries.Count);
        Assert.Equal("2026-12-21 23:59:59.000", vm.Entries[0].Time);
        Assert.Equal("2026-12-24 00:00:01.000", vm.Entries[^1].Time);

        vm.From = "2026-12-05";
        vm.To = "2026-12-06";
        Assert.Equal("Read 2026-12-05 to 2026-12-06", vm.MissingDaysText);
        vm.ReadMissingDaysCommand.Execute(null);
        while (vm.IsReading)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.False(vm.HasMissingDays);
        Assert.Equal(["day 5", "after midnight", "day 6"], vm.Entries.Select(e => e.Message));
    });

    [Fact]
    public void A_folder_too_big_to_read_whole_gives_its_newest_part()
    {
        var line = "2026-12-{0:00} 10:00:00 [INF] " + new string('x', 70) + "\n";
        for (var day = 1; day <= 4; day++)
        {
            Write($"app-202612{day:00}.log", string.Concat(Enumerable.Repeat(string.Format(CultureInfo.InvariantCulture, line, day), 10)));
        }

        var set = LogSet.Read(LogFolder.List(_temp.Root), null, 2450, TestContext.Current.CancellationToken);
        Assert.Equal((2, 25), (set.LeftOut, set.Entries.Count));
        Assert.Equal([5, 10, 10], set.Entries.GroupBy(e => e.Timestamp!.Value.LocalDateTime.Day).Select(g => g.Count()));
    }

    [Fact]
    public async Task The_events_shown_are_saved_but_never_over_the_open_log() => await SingleThread.RunAsync(async () =>
    {
        var path = Write("app.log", Shop);
        var saved = Path.Combine(_temp.Root, "errors.log");
        var dialogs = Substitute.For<IDialogService>();
        dialogs.SaveFileAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<FileFilter>?>()).Returns(path, saved);
        var host = Substitute.For<IToolHost>();
        host.Dialogs.Returns(dialogs);
        host.Notifier.Returns(new TestHost.ListNotifier());
        using var vm = new JsonLogsViewModel(host);
        await vm.OpenFilesAsync([path]);
        vm.Search = "failed";
        await vm.SaveShownCommand.ExecuteAsync(null);
        Assert.Equal(Shop, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        await vm.SaveShownCommand.ExecuteAsync(null);
        var text = await File.ReadAllTextAsync(saved, Encoding.UTF8, TestContext.Current.CancellationToken);
        Assert.Equal(2, JsonLogs.Parse(text, TextLogFormat.Choose(text)).Entries.Count(e => e.HasException));
    });
}
