using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;
using TempDir = DevToolsHub.Tests.DotnetEnv.TempDir;

namespace DevToolsHub.Tests;

/// <summary>The log viewer finds the slow endpoints and the times an app was silent, and keeps the events that were marked.</summary>
public sealed class HubV270LogEndpointsAndSilencesTests : IDisposable
{
    private static readonly DateTime s_day = new(2026, 12, 23);

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static JsonLogsViewModel NewViewModel() => new(TestHost.Memory());

    private static LogEntry At(DateTime local, string message, LogLevel level = LogLevel.Information, params (string Name, string Value)[] properties) =>
        new(1, new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)), level, message, null, "Shop.Orders", [.. properties.Select(p => new KeyValuePair<string, string>(p.Name, p.Value))], message);

    private static IReadOnlyList<LogEntry> Parse(string text) => JsonLogs.Parse(text, TextLogFormat.Choose(text, null)).Entries;

    // ------------------------------------------------------------ endpoints

    [Theory]
    [InlineData("Request finished HTTP/1.1 GET http://127.0.0.1:5101/api/orders/1018?x=1 - 200 - application/json;+charset=utf-8 33.9066ms", "GET /api/orders/{id}", 200, 33.9066)]
    [InlineData("Request finished HTTP/1.1 GET http://127.0.0.1:5103/boom/12345 - 500 null null 18.0305ms", "GET /boom/{id}", 500, 18.0305)]
    [InlineData("Request finished HTTP/1.1 POST http://127.0.0.1:5101/api/orders - 503 0 - 8.2781ms", "POST /api/orders", 503, 8.2781)]
    [InlineData("Request finished HTTP/2 POST https://shop/api/orders - application/json 123 - 201 512 application/json;+charset=utf-8 1,204.5ms", "POST /api/orders", 201, 1204.5)]
    [InlineData("Request finished HTTP/1.1 GET http://shop - 404 0 - 0.6397ms", "GET /", 404, 0.6397)]
    [InlineData("HTTP GET /api/orders/1017 responded 200 in 28.0738 ms", "GET /api/orders/{id}", 200, 28.0738)]
    [InlineData("HTTP \"GET\" \"/api/orders/1017\" responded 200 in 28,0738 ms", "GET /api/orders/{id}", 200, 28.0738)]
    [InlineData("Request finished HTTP/1.1 GET http://shop/_blazor?id=a - 101 - - 904512.1ms", "GET /_blazor", 101, null)]
    public void A_request_that_ended_is_read_from_its_text(string message, string endpoint, int status, double? milliseconds)
    {
        var request = LogEndpoints.Read(At(s_day, message))!;
        Assert.Equal((endpoint, status, milliseconds), (request.Endpoint, request.Status, request.Milliseconds));
    }

    [Fact]
    public void A_request_that_ended_is_read_from_the_properties_of_json()
    {
        var log = Parse("""
            {"Timestamp":"2026-12-27T17:12:03.3074599+00:00","EventId":2,"LogLevel":"Information","Category":"Microsoft.AspNetCore.Hosting.Diagnostics","Message":"Request finished HTTP/1.1 GET http://127.0.0.1/shop/api/orders/1017 - 200 - application/json 122.9105ms","State":{"ElapsedMilliseconds":122.9105,"StatusCode":200,"Method":"GET","PathBase":"/shop","Path":"/api/orders/1017"}}
            {"@t":"2026-12-27T17:12:03.3050054Z","@mt":"Answered {RequestPath}","RequestMethod":"PUT","RequestPath":"/api/orders/1017","StatusCode":200,"Elapsed":28.073831}
            {"@t":"2026-12-27T17:12:03.4050054Z","@mt":"End processing HTTP request after {ElapsedMilliseconds}ms - {StatusCode}","RequestPath":"/api/orders/1017","StatusCode":200,"ElapsedMilliseconds":28.0,"SourceContext":"System.Net.Http.HttpClient.Pay.LogicalHandler"}
            {"@t":"2026-12-27T17:12:03.5050054Z","@mt":"The shop responded late","RequestPath":"/api/orders/1017"}
            """);
        Assert.Equal(["GET /shop/api/orders/{id}", "PUT /api/orders/{id}", null, null], log.Select(e => LogEndpoints.Read(e)?.Endpoint));
    }

    [Theory]
    [InlineData("/api/v2/orders/42/lines", "/api/v2/orders/{id}/lines")]
    [InlineData("/connect/oauth2/", "/connect/oauth2")]
    [InlineData("/files/5f0c7a52-9f0e-4a43-8d5e-0a1b2c3d4e5f", "/files/{id}")]
    [InlineData("/orders/ORD-2026-17?a=/b", "/orders/{id}")]
    public void The_ids_of_a_path_are_left_out(string path, string shape) => Assert.Equal(shape, LogEndpoints.ShapeOf(path));

    [Fact]
    public void The_endpoints_have_their_times_and_failures_and_count_each_request_once()
    {
        LogEntry[] log =
        [
            At(s_day, "HTTP GET /orders/1 responded 200 in 100 ms"),
            At(s_day.AddMilliseconds(1), "Request finished HTTP/1.1 GET http://shop/orders/1 - 200 null null 102ms"),
            At(s_day.AddMilliseconds(2), "HTTP GET /orders/2 responded 200 in 200 ms"),
            At(s_day.AddMilliseconds(3), "HTTP GET /Orders/3 responded 500 in 900 ms"),
            At(s_day.AddMilliseconds(4), "Request finished HTTP/1.1 GET http://shop/Orders/3 - 500 null null 902ms"),
            At(s_day.AddMilliseconds(5), "Request finished HTTP/1.1 GET http://shop/orders/2 - 200 null null 202ms"),
            At(s_day.AddMilliseconds(6), "HTTP GET /health responded 503 in 1.25 ms"),
            At(s_day.AddMilliseconds(7), "HTTP GET /health responded 200 in 1.25 ms"),
        ];
        var endpoints = LogEndpoints.Of(log);
        Assert.Equal(["GET /orders/{id}", "GET /health"], endpoints.Select(e => e.Endpoint));
        Assert.Equal(("3", "400 ms", "900 ms", 1, "200: 2, 500: 1"), (endpoints[0].CountText, endpoints[0].AverageText, endpoints[0].SlowestText, endpoints[0].Failed, endpoints[0].Statuses));
        Assert.Same(log[3], endpoints[0].SlowestEntry);
        Assert.Equal("1.3 ms", endpoints[1].AverageText);
    }

    [Fact]
    public void The_viewer_shows_the_slowest_request_and_all_of_its_endpoint()
    {
        using var vm = NewViewModel();
        vm.ReceiveText("""
            2026-12-23 10:00:00.000 +00:00 [INF] HTTP GET /orders/1 responded 200 in 100.0 ms
            2026-12-23 10:00:01.000 +00:00 [INF] Something else
            2026-12-23 10:00:02.000 +00:00 [ERR] HTTP GET /orders/2 responded 500 in 900.0 ms
            2026-12-23 10:00:03.000 +00:00 [INF] HTTP GET /books responded 200 in 5.0 ms
            2026-12-23 10:00:04.000 +00:00 [INF] HTTP GET /books responded 200 in 5.0 ms
            2026-12-23 10:00:05.000 +00:00 [INF] HTTP GET /books responded 200 in 5.0 ms
            """);
        vm.IsRequests = true;
        Assert.Equal("5 requests to 2 endpoints · 1 failed with a 5xx", vm.EndpointsText);
        vm.SortEndpointsCommand.Execute(EndpointSort.Count);
        Assert.Equal("GET /books", vm.Endpoints[0].Endpoint);
        vm.SelectedEndpoint = vm.Endpoints[1];
        Assert.Contains("/orders/2", vm.Selected!.Message, StringComparison.Ordinal);
        vm.ShowEndpointCommand.Execute(vm.SelectedEndpoint);
        Assert.Equal((LogView.Events, 2, "GET /orders/{id}", true), (vm.View, vm.Entries.Count, vm.GroupText, vm.HasFilter));
        vm.ClearGroupCommand.Execute(null);
        Assert.Equal(6, vm.Entries.Count);
        vm.Search = "books";
        vm.IsRequests = true;
        Assert.Single(vm.Endpoints);
    }

    // ------------------------------------------------------------ silences

    /// <summary>An event every so many seconds.</summary>
    private static IEnumerable<LogEntry> Every(int seconds, DateTime from, DateTime to, string? file = null)
    {
        for (var time = from; time < to; time = time.AddSeconds(seconds))
        {
            yield return At(time, "Looking for orders") with { File = file };
        }
    }

    [Fact]
    public void A_service_that_stopped_writing_is_told_from_one_that_started_again()
    {
        LogEntry[] log =
        [
            .. Every(60, s_day, s_day.AddHours(5)),
            .. Every(60, s_day.AddHours(6), s_day.AddHours(8)), // Stuck for an hour.
            At(s_day.AddHours(8), "Application is shutting down..."),
            At(s_day.AddHours(8).AddSeconds(2), "Reading the settings"),
            At(s_day.AddHours(8).AddSeconds(3), "Application started. Hosting environment: Production"),
            .. Every(60, s_day.AddHours(8).AddMinutes(1), s_day.AddHours(9)),
            At(s_day.AddHours(11), "Reading the settings"), // Killed.
            At(s_day.AddHours(11).AddSeconds(1), "Application started. Hosting environment: Production"),
            .. Every(60, s_day.AddHours(11).AddMinutes(1), s_day.AddHours(12)),
            At(s_day.AddHours(12), "Application is shutting down..."),
        ];
        var silences = LogSilences.Of(log);
        Assert.Equal([LogSilenceKind.Stopped, LogSilenceKind.WentDown, LogSilenceKind.Restarted, LogSilenceKind.Silent], silences.Items.Select(s => s.Kind));
        Assert.Equal(["", "2 h 01 min", "2.00 s", "1 h 01 min"], silences.Items.Select(s => s.LengthText));
        Assert.Equal(("2026-12-23 04:59:00", "Looking for orders", "Reading the settings"), (silences.Items[3].FromText, silences.Items[1].Before!.Message, silences.Items[1].After!.Message));
        Assert.Equal((TimeSpan.FromMinutes(5), false), (silences.Least!.Value, silences.HasSeveralApps));
        Assert.Equal("1 time it went down · 1 restart · 1 silence", silences.Summary);
        Assert.Equal(3, LogSilences.Of(log, TimeSpan.FromHours(4)).Items.Count);
    }

    [Fact]
    public void A_quiet_night_is_usual_and_a_quiet_morning_is_not()
    {
        List<LogEntry> log = [];
        for (var day = 0; day < 4; day++)
        {
            var start = s_day.AddDays(day);
            log.AddRange(Every(20, start.AddHours(7), start.AddHours(day == 3 ? 10 : 23)));
            if (day == 3)
            {
                log.AddRange(Every(20, start.AddHours(11), start.AddHours(23)));
            }
        }

        var items = LogSilences.Of(log).Items;
        Assert.Equal([false, true, true, true], items.Select(s => s.IsUsual));
        Assert.Equal(["Other days: about 180 events", "Quiet on other days too"], items.Select(s => s.Note).Distinct());
    }

    [Fact]
    public void A_new_app_that_takes_over_from_the_old_one_did_not_go_down()
    {
        LogEntry[] log =
        [
            .. Every(5, s_day, s_day.AddHours(1)),
            At(s_day.AddHours(1), "Application started. Press Ctrl+C to shut down."),
            At(s_day.AddHours(1).AddSeconds(20), "Application is shutting down..."),
            .. Every(5, s_day.AddHours(1).AddSeconds(25), s_day.AddHours(2)),
        ];
        Assert.Equal([LogSilenceKind.Restarted], LogSilences.Of(log).Items.Select(s => s.Kind));
    }

    [Fact]
    public void Each_app_of_a_folder_has_its_own_silences()
    {
        LogEntry[] log =
        [
            .. Every(10, s_day, s_day.AddHours(1), "api-20261223.log").Concat(Every(10, s_day, s_day.AddMinutes(20), "worker-20261223.log")).OrderBy(e => e.Timestamp),
            .. Every(10, s_day.AddHours(1), s_day.AddHours(2), "api-20261223_001.log"),
        ];
        var silence = Assert.Single(LogSilences.Of(log).Items);
        Assert.Equal((LogSilenceKind.NothingSince, "worker", s_day.AddMinutes(20).AddSeconds(-10)), (silence.Kind, silence.App, silence.From));
        Assert.True(silence.IsBad);
    }

    [Theory]
    [InlineData("Service started", true)]
    [InlineData("Orders worker is starting...", true)]
    [InlineData("Starting web application", true)]
    [InlineData("Service started to read 12 files", false)]
    [InlineData("Started order 12", false)]
    public void Services_of_their_own_say_that_they_start_too(string message, bool isStart)
    {
        LogEntry[] log = [.. Every(10, s_day, s_day.AddMinutes(30)), At(s_day.AddMinutes(30).AddSeconds(5), message), .. Every(10, s_day.AddMinutes(31), s_day.AddMinutes(60))];

        // It never says that it stops, so it can't be told if it went down.
        Assert.Equal(isStart ? [LogSilenceKind.Restarted] : [], LogSilences.Of(log).Items.Select(s => s.Kind));
        LogEntry[] stopping = [.. log, At(s_day.AddMinutes(60), "Service stopped")];
        Assert.Equal(isStart ? LogSilenceKind.WentDown : LogSilenceKind.Stopped, LogSilences.Of(stopping).Items[^1].Kind);
    }

    [Theory]
    [InlineData("orders-20261223.log", "orders")]
    [InlineData("orders-20261223_001.log", "orders")]
    [InlineData("api-2-2026-12-23.log", "api-2")]
    [InlineData("log_001.txt", "log")]
    [InlineData("20261223.log", "20261223")]
    [InlineData("worker.clef", "worker")]
    public void An_app_is_what_its_files_have_in_common(string file, string app) => Assert.Equal(app, LogFolder.AppInName(file));

    [Fact]
    public void A_log_without_times_or_events_has_no_silences()
    {
        Assert.Empty(LogSilences.Of([]).Items);
        Assert.Empty(LogSilences.Of([At(s_day, "a") with { Timestamp = null }]).Items);
        Assert.Empty(LogSilences.Of([At(s_day, "a")]).Items);
        Assert.Equal([LogSilenceKind.Started], LogSilences.Of([At(s_day, "Application started.")]).Items.Select(s => s.Kind));
    }

    [Fact]
    public void The_viewer_goes_to_where_the_silence_was_and_back()
    {
        using var vm = NewViewModel();
        vm.ReceiveText(string.Join('\n', Enumerable.Range(0, 60).Concat(Enumerable.Range(120, 60)).Select(m => $"2026-12-23 {10 + (m / 60):00}:{m % 60:00}:00.000 +00:00 [INF] tick {m}")));
        vm.Search = "nothing has this";
        vm.IsSilences = true;
        var silence = Assert.Single(vm.Silences!.Items);
        Assert.Equal("By the pace of this log, that is 5 min 00 s or more", vm.SilencesHint);
        vm.SelectedSilence = silence;
        Assert.Equal(silence.From, vm.SilenceMark);
        vm.ShowSilenceCommand.Execute(silence);
        Assert.Equal((LogView.Events, true, "tick 59"), (vm.View, vm.IsAround, vm.Selected!.Message));
        Assert.Contains(vm.Entries, e => e.Message == "tick 120");
        vm.LeaveAroundCommand.Execute(null);
        Assert.Equal((LogView.Silences, false), (vm.View, vm.IsAround));
        vm.SilencesFrom = vm.LeastSilences[^1];
        Assert.False(vm.HasSilences);
    }

    [Fact]
    public async Task What_is_around_a_silence_is_of_the_app_that_was_silent() => await SingleThread.RunAsync(async () =>
    {
        Write("api-20261223.log", Enumerable.Range(0, 7200).Select(s => Line(s, "answered")));
        Write("worker-20261223.log", Enumerable.Range(0, 7200).Where(s => s % 60 == 0 && (s < 1800 || s >= 6000)).Select(s => Line(s, "worked")));
        using var vm = NewViewModel();
        await vm.OpenFilesAsync([_temp.Root]);
        vm.IsSilences = true;
        vm.ShowSilenceCommand.Execute(Assert.Single(vm.Silences!.Items, s => s.App == "worker"));
        Assert.Equal("worked", Assert.Single(vm.Entries.Select(e => e.Message).Distinct()));
        Assert.Contains("only worker", vm.AroundText, StringComparison.Ordinal);

        void Write(string name, IEnumerable<string> lines) => File.WriteAllLines(Path.Combine(_temp.Root, name), lines);

        static string Line(int second, string message) => $"{s_day.AddSeconds(second):yyyy-MM-dd HH:mm:ss}.000 +00:00 [INF] {message}";
    });

    // ------------------------------------------------------------ marks

    private const string Log = """
        2026-12-23 10:00:00.000 +00:00 [INF] Paying order 1017 of ana@contoso.pt
        2026-12-23 10:00:02.500 +00:00 [WRN] The payment service is slow
        2026-12-23 10:00:05.000 +00:00 [ERR] Payment failed
        System.TimeoutException: No answer
        """;

    [Fact]
    public async Task Marked_events_are_copied_in_order_with_their_notes()
    {
        var host = TestHost.Memory();
        using var vm = new JsonLogsViewModel(host);
        vm.ReceiveText(Log);
        vm.Selected = vm.Entries[2];
        await vm.ToggleMarkCommand.ExecuteAsync(null);
        vm.PickedMark!.Note = "Here it gives up";
        vm.Selected = vm.Entries[0];
        Assert.False(vm.IsPickedMarked);
        await vm.ToggleMarkCommand.ExecuteAsync(null);
        vm.PickedMark!.Note = "ana@contoso.pt called";
        Assert.Equal(("Marked 2", 2), (vm.MarksTitle, vm.Marked.Count));

        var times = vm.Entries.Select(e => e.Time).ToList();
        vm.IsMarks = true;
        await vm.CopyMarksCommand.ExecuteAsync(null);
        Assert.Equal($"""
            1. {times[0]} · Information
               Note: ana@contoso.pt called
               Paying order 1017 of ana@contoso.pt

            2. {times[2]} · Error · +5 s
               Note: Here it gives up
               Payment failed
               System.TimeoutException: No answer

            """.ReplaceLineEndings("\n"), await host.Clipboard.GetTextAsync());

        vm.HidePrivate = true;
        await vm.CopyMarksAsMarkdownCommand.ExecuteAsync(null);
        var text = (await host.Clipboard.GetTextAsync())!;
        Assert.StartsWith($"**1. {times[0]} · Information**\n\nuser1@example.com called\n\n```\nPaying order 1017 of user1@example.com\n```\n\n**2. ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("contoso", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_of_code_in_the_log_does_not_end_the_one_around_it()
    {
        var text = LogStory.Write([new(At(s_day, "a ``` b"), string.Empty, 0)], markdown: true);
        Assert.Contains("````\na ``` b\n````\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mark_with_a_note_asks_before_it_goes()
    {
        var host = TestHost.Answering(out var dialogs, out _, answer: 1);
        using var vm = new JsonLogsViewModel(host);
        vm.ReceiveText(Log);
        vm.Selected = vm.Entries[0];
        await vm.ToggleMarkCommand.ExecuteAsync(null);
        Assert.Contains(vm.Actions, a => a.Text == "Remove the mark");
        vm.PickedMark!.Note = "mine";
        await vm.ToggleMarkCommand.ExecuteAsync(null);
        await vm.ClearMarksCommand.ExecuteAsync(null);
        Assert.Single(vm.Marks);
        vm.PickedMark!.Note = " ";
        await vm.ToggleMarkCommand.ExecuteAsync(null);
        Assert.Empty(vm.Marks);
        Assert.NotNull(dialogs);
    }

    [Fact]
    public async Task Marks_stay_when_the_log_is_read_again_or_another_is_opened() => await SingleThread.RunAsync(async () =>
    {
        var path = Path.Combine(_temp.Root, "orders.clef");
        await File.WriteAllTextAsync(path, """
            {"@t":"2026-12-23T10:00:00Z","@m":"Signed in","UserName":"rui.costa"}
            {"@t":"2026-12-23T10:00:01Z","@m":"Locked out rui.costa"}
            {"@t":"2026-12-23T10:00:01Z","@m":"Locked out rui.costa"}

            """);
        var host = TestHost.Memory();
        using var vm = new JsonLogsViewModel(host);
        await vm.OpenFilesAsync([path]);
        vm.Selected = vm.Entries[2];
        await vm.ToggleMarkCommand.ExecuteAsync(null);
        vm.PickedMark!.Note = "why?";

        // The same log again: the mark is on the same one of the two.
        await vm.OpenFilesAsync([path]);
        Assert.Same(vm.Entries[2], vm.Marks.Single().Entry);
        Assert.Contains(vm.Entries[2], vm.Marked);
        vm.Selected = vm.Entries[2];
        Assert.Equal("why?", vm.PickedMark!.Note);

        // A filter that hides it, and lines that come, leave it picked.
        vm.IsMarks = true;
        vm.Search = "Signed";
        await File.AppendAllTextAsync(path, """{"@t":"2026-12-23T10:00:09Z","@m":"Signed in"}""" + "\n");
        Assert.Equal(1, await vm.PollAsync());
        Assert.Equal("why?", vm.PickedMark?.Note);

        // Another log, where nothing says that rui.costa is a person.
        vm.ReceiveText(Log);
        Assert.Single(vm.Marks);
        Assert.DoesNotContain(vm.Entries, vm.Marked.Contains);
        vm.IsMarks = true;
        vm.SelectedMark = vm.Marks[0];
        Assert.Contains("Locked out", vm.Details, StringComparison.Ordinal);
        Assert.True(vm is { CanShowAround: false, CanShowRequest: false, HasSameIds: false });
        vm.HidePrivate = true;
        vm.PrivateWords = "Locked";
        await vm.CopyMarksCommand.ExecuteAsync(null);
        var text = (await host.Clipboard.GetTextAsync())!;
        Assert.DoesNotContain("rui.costa", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Locked", text, StringComparison.Ordinal);
    });
}
