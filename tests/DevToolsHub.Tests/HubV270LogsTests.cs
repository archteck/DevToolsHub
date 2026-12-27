using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;
using TempDir = DevToolsHub.Tests.DotnetEnv.TempDir;

namespace DevToolsHub.Tests;

/// <summary>The log viewer shows one request from start to end, and what a deploy changed in the errors.</summary>
public sealed class HubV270LogsTests : IDisposable
{
    private const string Trace = "4bf92f3577b34da6a3ce929d0e0e4736";

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Write(string name, string text)
    {
        var path = Path.Combine(_temp.Root, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static JsonLogsViewModel NewViewModel() => new(TestHost.Memory());

    private static string Messages(JsonLogsViewModel vm) => string.Join(' ', vm.Entries.Select(e => e.Message));

    private static LogEntry At(DateTime local, string message, LogLevel level = LogLevel.Information, params (string Name, string Value)[] properties) =>
        new(1, new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)), level, message, null, "Shop.Orders", [.. properties.Select(p => new KeyValuePair<string, string>(p.Name, p.Value))], message);

    private static IReadOnlyList<LogEntry> Parse(string text) => JsonLogs.Parse(text, TextLogFormat.Choose(text, null)).Entries;

    // ------------------------------------------------------------ one request

    [Fact]
    public void A_request_has_its_events_in_order_and_the_time_between_them()
    {
        var start = new DateTime(2026, 12, 23, 10, 0, 0);
        LogEntry[] log =
        [
            At(start.AddMilliseconds(1300), "finished", LogLevel.Error, ("RequestId", "r1"), ("RequestMethod", "get"), ("RequestPath", "/orders/42"), ("StatusCode", "500")),
            At(start, "started", LogLevel.Information, ("RequestId", "r1"), ("RequestPath", "/orders/42")),
            At(start.AddMilliseconds(50), "of another", LogLevel.Information, ("RequestId", "r10")),
            At(start.AddMilliseconds(100), "query", LogLevel.Information, ("requestid", "r1")),
            At(start.AddMilliseconds(1100), "payment", LogLevel.Information, ("RequestId", "r1")),
            At(start.AddMilliseconds(1200), "of none"),
        ];
        var request = LogRequest.Of(log, new HashSet<string> { "r1" })!;
        Assert.Equal(["started", "query", "payment", "finished"], request.Steps.Select(s => s.Entry.Message));
        Assert.Equal(["start", "+100 ms", "+1.10 s", "+1.30 s"], request.Steps.Select(s => s.AtText));
        Assert.Equal(["", "100 ms", "1.00 s", "200 ms"], request.Steps.Select(s => s.WaitText));
        Assert.Equal("payment", request.Longest!.Entry.Message);
        Assert.Equal(("GET /orders/42 → 500", "4 events in 1.30 s · 1 error · longest wait 1.00 s"), (request.Title, request.Summary));
        Assert.Equal(1, request.Steps.Sum(s => s.Share), 6);
        Assert.Equal(1, request.Steps[^1].From + request.Steps[^1].Share, 6);
        Assert.Null(LogRequest.Of(log, new HashSet<string> { "r2" }));
    }

    [Fact]
    public void The_id_of_a_request_is_found_in_every_format()
    {
        Assert.Equal(["r1", Trace], Ids($$"""{"@t":"2026-12-23T10:00:00Z","@mt":"a","@tr":"{{Trace}}","RequestId":"r1"}"""));
        Assert.Equal([Trace], Ids($$"""{"Timestamp":"2026-12-23T10:00:00Z","Level":"Information","MessageTemplate":"a","TraceId":"{{Trace}}","Properties":{ } }"""));
        Assert.Equal([Trace], Ids($$"""{"@t":"2026-12-23T10:00:00Z","@mt":"a","CorrelationId":"00-{{Trace}}-00f067aa0ba902b7-01"}"""));
        Assert.Empty(Ids("""{"@t":"2026-12-23T10:00:00Z","@mt":"a","TraceId":"00000000000000000000000000000000","RequestId":null,"CorrelationId":""}"""));

        // The JSON console of ASP.NET Core keeps them in a list.
        var console = Parse($$"""{"EventId":1,"LogLevel":"Information","Category":"Shop","Message":"a","State":{"Message":"a"},"Scopes":[{"Message":"SpanId:1, TraceId:{{Trace}}","SpanId":"1","TraceId":"{{Trace}}"},{"Message":"RequestPath:/x RequestId:r1","RequestPath":"/x","RequestId":"r1"},"batch 7"]}""")[0];
        Assert.Equal(["r1", Trace], LogRequests.IdsOf(console));
        Assert.Equal(("/x", "batch 7", "a"), (console.Property("RequestPath"), console.Property("Scope"), console.Message));

        var template = TextLogFormat.FromTemplate("{Timestamp:HH:mm:ss.fff} [{Level:u3}] {TraceId} {Message:lj}{NewLine}{Exception}").Format!;
        var text = $"10:00:00.000 [INF] {Trace} hello\n";
        Assert.Equal([Trace], LogRequests.IdsOf(JsonLogs.Parse(text, TextLogFormat.Choose(text, template)).Entries[0]));

        static IReadOnlyList<string> Ids(string line) => LogRequests.IdsOf(Parse(line)[0]);
    }

    [Theory]
    [InlineData(0, false, "0 ms")]
    [InlineData(0, true, "< 1 s")]
    [InlineData(0.4, false, "< 1 ms")]
    [InlineData(999.9, false, "999 ms")]
    [InlineData(12_340, false, "12.3 s")]
    [InlineData(3_000, true, "3 s")]
    [InlineData(125_000, false, "2 min 05 s")]
    [InlineData(273_900_000, true, "76 h 05 min")]
    public void A_wait_reads_at_a_glance(double milliseconds, bool onlySeconds, string text) =>
        Assert.Equal(text, LogRequests.Text(TimeSpan.FromMilliseconds(milliseconds), onlySeconds));

    [Fact]
    public async Task The_whole_request_shows_what_the_filter_hides_in_every_file() => await SingleThread.RunAsync(async () =>
    {
        var api = Write("api.clef", $$"""
            {"@t":"2026-12-23T10:00:00Z","@mt":"a1","@tr":"{{Trace}}","RequestId":"r1"}
            {"@t":"2026-12-23T10:00:01Z","@mt":"other","@tr":"5bf92f3577b34da6a3ce929d0e0e4736","RequestId":"r2"}
            {"@t":"2026-12-23T10:00:04Z","@mt":"a2","@l":"Error","@tr":"{{Trace}}","RequestId":"r1"}

            """);
        var worker = Write("worker.clef", $$"""{"@t":"2026-12-23T10:00:03Z","@mt":"w1","TraceId":"{{Trace}}","RequestId":"r9"}""" + "\n");
        using var vm = NewViewModel();
        await vm.OpenFilesAsync([api, worker]);
        vm.Search = "a2";
        vm.Selected = vm.Entries.Single();
        vm.ShowRequestCommand.Execute(null);
        Assert.Equal("a1 w1 a2", Messages(vm));
        Assert.True(vm is { IsRequest: true, IsEventList: false, IsDetour: true, IsNothingShown: false });
        Assert.Equal("a2", vm.SelectedStep!.Entry.Message);
        Assert.Equal("3 events in 4 s · 2 requests · 1 error · longest wait 3 s", vm.Request!.Summary);
        vm.SelectedStep = vm.Request.Steps[1];
        Assert.Equal("w1", vm.Selected!.Message);
        vm.NextErrorCommand.Execute(null);
        Assert.Equal("a2", vm.SelectedStep!.Entry.Message);

        // It goes on while it is looked at.
        File.AppendAllText(worker, $$"""{"@t":"2026-12-23T10:00:09Z","@mt":"w2","TraceId":"{{Trace}}"}""" + "\n");
        await vm.PollAsync();
        Assert.Equal("a1 w1 a2 w2", Messages(vm));
        Assert.Equal("a2", vm.SelectedStep!.Entry.Message);

        vm.LeaveAroundCommand.Execute(null);
        Assert.Equal("a2", Messages(vm));
        Assert.False(vm.IsDetour);

        vm.ShowRequestCommand.Execute(null);
        vm.ShowAroundCommand.Execute(null);
        Assert.True(vm is { IsRequest: false, IsAround: true });
        vm.ShowRequestCommand.Execute(null);
        Assert.True(vm is { IsRequest: true, IsAround: false });
        vm.Search = "other";
        Assert.False(vm.IsRequest);
        Assert.Equal("other", Messages(vm));
    });

    [Fact]
    public void A_request_opened_from_the_queries_goes_back_to_them()
    {
        using var vm = NewViewModel();
        vm.ReceiveText("""
            {"@t":"2026-12-23T10:00:00Z","@mt":"a","RequestId":"r1"}
            {"@t":"2026-12-23T10:00:01Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","elapsed":"12","parameters":"","commandType":"Text","commandTimeout":30,"newLine":"\n","commandText":"SELECT 1","RequestId":"r1"}
            """);
        vm.View = LogView.Queries;
        vm.SelectedQuery = vm.Queries.Single();
        vm.ShowRequestCommand.Execute(null);
        Assert.Equal((LogView.Events, 2), (vm.View, vm.Request!.Steps.Count));
        vm.LeaveAroundCommand.Execute(null);
        Assert.Equal((LogView.Queries, false), (vm.View, vm.IsRequest));

        vm.ShowRequestCommand.Execute(null);
        vm.View = LogView.Repeated;
        Assert.False(vm.IsRequest);
        Assert.Equal(2, vm.Entries.Count);
    }

    [Fact]
    public void A_log_without_request_ids_says_how_to_have_them()
    {
        using var vm = NewViewModel();
        vm.ReceiveText("2026-12-23 10:00:00 [INF] a\n2026-12-23 10:00:01 [INF] b\n");
        vm.Selected = vm.Entries[0];
        Assert.DoesNotContain(vm.Actions, c => c.Text == "The whole request");
        vm.ShowRequestCommand.Execute(null);
        Assert.False(vm.IsRequest);
        Assert.Equal("a b", Messages(vm));
    }

    [Fact]
    public void A_job_of_a_service_is_followed_by_an_id_of_its_own()
    {
        using var vm = NewViewModel();
        vm.ReceiveText("""
            {"@t":"2026-12-23T10:00:00Z","@mt":"started","JobId":"7"}
            {"@t":"2026-12-23T10:00:01Z","@mt":"other","JobId":"77"}
            {"@t":"2026-12-23T10:00:05Z","@mt":"done","JobId":"7","Paid":1}
            {"@t":"2026-12-23T10:00:06Z","@mt":"traced","CorrelationId":"c1","JobId":"8"}
            """);
        vm.Selected = vm.Entries[2];
        Assert.False(vm.CanShowRequest);
        Assert.Equal("JobId = 7", vm.SameIds.Single().Text);
        vm.SameIds[0].Command.Execute(null);
        Assert.Equal(("started done", "JobId = 7", "2 events in 5 s"), (Messages(vm), vm.Request!.Title, vm.Request.Summary));
        vm.LeaveAroundCommand.Execute(null);

        vm.Selected = vm.Entries[3];
        Assert.True(vm is { CanShowRequest: true, HasSameIds: true });
        vm.ShowRequestCommand.Execute(null);
        Assert.Equal("CorrelationId = c1", vm.Request!.Title);
    }

    // ------------------------------------------------------------ before and after a deploy

    private static readonly DateTime s_deploy = new(2026, 12, 23, 14, 0, 0);

    /// <summary>Two days of a calm app and three hours after the deploy, 100 events an hour, with the errors asked for.</summary>
    private static List<LogEntry> Log(params (string Message, int Before, int After)[] errors)
    {
        var log = Enumerable.Range(-4800, 5101).Select(i => At(s_deploy.AddSeconds(i * 36), "listed books")).ToList();
        foreach (var (message, before, after) in errors)
        {
            log.AddRange(Enumerable.Range(0, before).Select(i => At(s_deploy.AddHours(-48 + (47.9 * i / before)), $"{message} for order {i}", LogLevel.Error)));
            log.AddRange(Enumerable.Range(0, after).Select(i => At(s_deploy.AddHours(2.9 * i / after), $"{message} for order {i}", LogLevel.Error)));
        }

        return [.. log.OrderBy(e => e.Timestamp)];
    }

    [Theory]
    [InlineData(0, 1, LogChangeKind.New)]
    [InlineData(48, 0, LogChangeKind.Gone)] // three were to come
    [InlineData(20, 0, LogChangeKind.MaybeGone)]
    [InlineData(48, 3, LogChangeKind.Same)]
    [InlineData(48, 5, LogChangeKind.Same)] // chance does that
    [InlineData(48, 12, LogChangeKind.More)]
    [InlineData(1, 1, LogChangeKind.Same)]
    [InlineData(480, 10, LogChangeKind.Fewer)]
    public void An_error_is_compared_by_how_often_it_came(int before, int after, LogChangeKind kind)
    {
        var change = LogComparison.Of(Log(("Payment failed", before, after)), s_deploy).Changes.Single();
        Assert.Equal((before, after, kind), (change.Before, change.After, change.Kind));
    }

    [Fact]
    public void The_worst_changes_come_first()
    {
        var comparison = LogComparison.Of(Log(("Old", 96, 0), ("Usual", 48, 3), ("Fresh", 0, 2), ("Worse", 48, 30)), s_deploy);
        Assert.Equal(["Fresh", "Worse", "Usual", "Old"], comparison.Changes.Select(c => c.Group.Last.Message.Split(' ')[0]));
        Assert.Equal("1 new · 1 more often · 1 the same · 1 gone", comparison.Summary);
        Assert.Equal("48 h 00 min · 4,992 events · 192 errors", comparison.Before.Text);
        Assert.Equal("3 h 00 min · 336 events · 35 errors", comparison.After.Text);
        Assert.Equal("1 → 10", comparison.Changes[1].PerHourText);
    }

    [Fact]
    public void A_busier_hour_or_a_deploy_that_logs_more_is_no_change()
    {
        // Four times the use, four times the errors.
        var busy = Log(("Payment failed", 96, 24));
        busy.AddRange(Enumerable.Range(0, 900).Select(i => At(s_deploy.AddSeconds(i * 12), "listed books")));
        Assert.Equal(LogChangeKind.Same, LogComparison.Of([.. busy.OrderBy(e => e.Timestamp)], s_deploy).Changes.Single().Kind);

        // The same errors, and ten times the lines.
        var chatty = Log(("Payment failed", 480, 30));
        chatty.AddRange(Enumerable.Range(0, 2700).Select(i => At(s_deploy.AddSeconds(i * 4), "debugging")));
        Assert.Equal(LogChangeKind.Same, LogComparison.Of([.. chatty.OrderBy(e => e.Timestamp)], s_deploy).Changes.Single().Kind);

        // A log with nothing but errors: one of them ten times as often isn't hidden by being most of the log.
        var errors = Log(("Payment failed", 96, 60)).Where(e => e.IsBad).ToList();
        Assert.Equal(LogChangeKind.More, LogComparison.Of(errors, s_deploy).Changes.Single().Kind);
    }

    [Theory]
    [InlineData("14:30", "2026-12-23 14:30")]
    [InlineData("18:00", "2026-12-22 18:00")] // the log ends at 16:00
    [InlineData("22/12 9:15", "2026-12-22 09:15")]
    [InlineData("2026-12-22", "2026-12-22 00:00")]
    [InlineData("-2h", "2026-12-23 14:00")]
    [InlineData("yesterday 9:00", "2026-12-23 09:00")]
    public void A_moment_is_read_as_it_is_written(string text, string moment)
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Local));
        var (read, error) = LogTimeRange.ParseMoment(text, new DateTime(2026, 12, 23, 16, 0, 0), false, now);
        Assert.Equal((moment, null), (read?.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), error));
    }

    [Fact]
    public void Apps_that_start_together_are_one_start()
    {
        LogEntry[] log =
        [
            At(s_deploy.AddDays(-1), "Application started. Press Ctrl+C to shut down."),
            At(s_deploy, "Application started. Press Ctrl+C to shut down."),
            At(s_deploy.AddSeconds(20), "Application started. Hosting environment: Production"),
            At(s_deploy.AddMinutes(5), "The Application started a job"),
        ];
        Assert.Equal([s_deploy, s_deploy.AddDays(-1)], LogComparison.Starts(log));
        Assert.Empty(LogComparison.Starts([]));
    }

    [Fact]
    public void The_deploy_view_compares_the_whole_log_and_shows_the_events_of_a_change()
    {
        using var vm = NewViewModel();
        vm.ReceiveText("""
            2026-12-23 09:00:00.000 [INF] Application started. Press Ctrl+C to shut down.
            2026-12-23 10:00:00.000 [ERR] Mail refused for order 1
            2026-12-23 14:00:00.000 [INF] Application started. Press Ctrl+C to shut down.
            2026-12-23 14:10:00.000 [ERR] Payment failed for order 2
            2026-12-23 14:20:00.000 [ERR] Payment failed for order 3
            """);
        vm.Search = "nothing has this";
        vm.View = LogView.Deploy;
        Assert.True(vm is { IsList: false, HasComparison: false, IsDeployWrong: false, HasStarts: true });
        Assert.Equal(["2026-12-23 14:00:00", "2026-12-23 09:00:00"], vm.Starts.Select(s => s.Text));

        vm.Starts[0].Command.Execute(null);
        Assert.Equal("2026-12-23 14:00:00", vm.DeployAt);
        Assert.Equal(("1 new · 1 maybe gone", "After 2026-12-23 14:00:00"), (vm.DeployNote, vm.AfterText));
        Assert.Equal((s_deploy, 2, 1), (vm.DeployMark, vm.Comparison!.Changes[0].After, vm.Comparison.Changes[1].Before));

        vm.DeployAt = "8:00";
        Assert.True(vm is { IsDeployWrong: true, HasComparison: false });
        vm.DeployAt = "soon";
        Assert.StartsWith("Can't read", vm.DeployNote, StringComparison.Ordinal);
        vm.DeployWasAt(s_deploy);
        Assert.True(vm.HasChanges);

        vm.ShowChangeCommand.Execute(vm.Comparison!.Changes[0]);
        Assert.Equal((LogView.Events, 2), (vm.View, vm.Entries.Count));

        // An event of the list says when the deploy was too, and another log has none yet.
        vm.Selected = vm.Entries[1];
        vm.Actions.Single(c => c.Text.StartsWith("Compare the errors", StringComparison.Ordinal)).Command.Execute(null);
        Assert.Equal((LogView.Deploy, "2026-12-23 14:20:00", "1 the same · 1 maybe gone"), (vm.View, vm.DeployAt, vm.DeployNote));
        vm.ClearCommand.Execute(null);
        Assert.Equal(string.Empty, vm.DeployAt);
    }

    [Fact]
    public void A_log_without_dates_is_compared_past_midnight()
    {
        using var vm = NewViewModel();
        vm.ReceiveText("[23:50:00 ERR] Mail refused\n[23:59:00 INF] a\n[00:10:00 ERR] Payment failed\n[00:20:00 INF] b\n");
        vm.View = LogView.Deploy;
        vm.DeployAt = "00:05";
        Assert.Equal("1 new · 1 maybe gone", vm.DeployNote);
        Assert.False(vm.HasCaution); // a quarter of an hour on each side
        vm.DeployAt = "23:55";
        Assert.Equal("1 new · 1 maybe gone", vm.DeployNote);
        Assert.True(vm.HasCaution);
        vm.DeployAt = "23/12 23:55";
        Assert.True(vm.IsDeployWrong);
    }
}
