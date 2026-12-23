using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

public sealed class HubV142Tests
{
    private static readonly DateTime s_start = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Unspecified); // a Wednesday

    // ---------------------------------------------------------------- cron

    private static DateTime Next(string expression, DateTime? after = null)
    {
        var (cron, error) = CronExpression.Parse(expression);
        Assert.Null(error);
        return cron!.Next(after ?? s_start, 1)[0];
    }

    [Theory]
    [InlineData("0 0 12 ? * 2", "2026-12-28 12:00")]        // Quartz: 2 is Monday
    [InlineData("0 0 12 ? * MON", "2026-12-28 12:00")]
    [InlineData("0 0 12 * * 2", "2026-12-29 12:00")]        // Hangfire: 2 is Tuesday
    [InlineData("0 12 * * 2", "2026-12-29 12:00")]
    [InlineData("0 12 * * 7", "2026-12-27 12:00")]          // 7 is Sunday too
    [InlineData("0 0 12 ? * 7", "2026-12-26 12:00")]        // Quartz: Saturday
    [InlineData("0 0 12 L * ?", "2026-12-31 12:00")]
    [InlineData("0 0 12 L-3 * ?", "2026-12-28 12:00")]
    [InlineData("0 0 12 LW 1 ?", "2027-01-29 12:00")]       // the 31st is a Sunday
    [InlineData("0 0 12 15W 5 ?", "2027-05-14 12:00")]      // the 15th is a Saturday
    [InlineData("0 0 12 1W 5 ?", "2027-05-03 12:00")]       // Saturday the 1st: never goes back to April
    [InlineData("0 0 12 ? * 6L", "2026-12-25 12:00")]       // last Friday
    [InlineData("0 0 12 ? * MON#1", "2027-01-04 12:00")]
    [InlineData("0 0 12 ? * 2#1", "2027-01-04 12:00")]
    [InlineData("0 0 12 ? * MON#5", "2027-03-29 12:00")]
    [InlineData("0 0 12 1 1 ? 2030", "2030-01-01 12:00")]
    [InlineData("0 0 12 1 1 ? 2027/2", "2027-01-01 12:00")]
    [InlineData("0 0 12 ? * FRI-MON", "2026-12-25 12:00")]
    public void A_cron_of_Quartz_runs_when_Quartz_says(string expression, string expected) =>
        Assert.Equal(expected, Next(expression).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("0 0 12 ? * MON#6")]
    [InlineData("0 0 12 ? * 0")]
    [InlineData("0 0 12 32W * ?")]
    [InlineData("0 0 12 1 1 ? 1800")]
    [InlineData("0 12 * * FRI-MON")]
    public void What_no_scheduler_takes_is_an_error(string expression) => Assert.NotNull(CronExpression.Parse(expression).Error);

    [Fact]
    public void A_year_that_has_passed_never_runs_again() =>
        Assert.Empty(CronExpression.Parse("0 0 12 1 1 ? 2020").Cron!.Next(s_start, 3));

    [Theory]
    [InlineData("0 0 12 ? * 2", "Monday")]
    [InlineData("0 0 12 ? * MON#1", "the 1st Monday of the month")]
    [InlineData("0 0 12 ? * 6L", "the last Friday of the month")]
    [InlineData("0 0 12 L * ?", "the last day of the month")]
    [InlineData("0 0 12 LW * ?", "the last weekday (Monday to Friday) of the month")]
    [InlineData("0 0 12 1 1 ? 2030", "of 2030")]
    public void It_says_in_words_which_days(string expression, string expected) =>
        Assert.Contains(expected, CronExpression.Parse(expression).Cron!.Describe(), StringComparison.Ordinal);

    [Fact]
    public void The_cron_tool_says_how_it_counted_the_days()
    {
        var vm = new CronViewModel(TestHost.Memory()) { Expression = "0 0 12 ? * 2" };
        Assert.Contains("Read as Quartz", vm.Note, StringComparison.Ordinal);
        vm.Expression = "0 0 12 * * 2";
        Assert.Contains("Hangfire", vm.Note, StringComparison.Ordinal);
        vm.Expression = "0 0 12 ? * MON";
        Assert.False(vm.HasNote);
        vm.Expression = "0 12 * * 2";
        Assert.False(vm.HasNote);
    }

    // ---------------------------------------------------------------- stack trace

    private const string TwoTraces = """
        2026-12-23 10:00:01 [ERR] Unhandled System.InvalidOperationException while saving
        System.InvalidOperationException: No stock
           at Shop.Orders.Save(Order order) in C:\src\Shop\Orders.cs:line 42
           at System.Threading.Tasks.Task.Run()
        2026-12-23 10:00:02 [INF] Something else
        System.ArgumentNullException: Value cannot be null. (Parameter 'id')
           at Shop.Books.Find(String id) in C:\src\Shop\Books.cs:line 7
        """;

    [Fact]
    public void Two_exceptions_keep_their_own_calls()
    {
        var traces = StackTraceParser.ParseAll(TwoTraces);
        Assert.Equal(2, traces.Count);
        var first = Assert.Single(traces[0]);
        Assert.Equal(("System.InvalidOperationException", "No stock", 2), (first.Type, first.Message, first.Frames.Count));
        var second = Assert.Single(traces[1]);
        Assert.Equal("System.ArgumentNullException", second.Type);
        Assert.Equal(7, Assert.Single(second.Frames).Line);
    }

    [Fact]
    public void Every_exception_of_an_AggregateException_keeps_its_calls()
    {
        const string text = """
            System.AggregateException: One or more errors occurred. (A) (B)
             ---> System.InvalidOperationException: A
               at Shop.A.Run() in /src/A.cs:line 1
               --- End of inner exception stack trace ---
               at Shop.Program.Main() in /src/Program.cs:line 9
             ---> (Inner Exception #1) System.ArgumentException: B
               at Shop.B.Run() in /src/B.cs:line 2<---
            """;
        var trace = Assert.Single(StackTraceParser.ParseAll(text));
        Assert.Equal(["System.AggregateException", "System.InvalidOperationException", "System.ArgumentException"], trace.Select(e => e.Type));
        Assert.Equal([9, 1, 2], trace.Select(e => e.Frames[0].Line));
    }

    [Fact]
    public void The_same_exception_again_and_again_shows_once_with_how_many_times()
    {
        var one = "System.InvalidOperationException: No stock\n   at Shop.Orders.Save() in /src/Orders.cs:line 42\n";
        var vm = new StackTraceViewModel(TestHost.Memory()) { Input = one + one + one };
        var title = Assert.Single(vm.Rows.OfType<TraceTitleViewModel>());
        Assert.Equal("3 times", title.TimesText);
        Assert.Single(vm.Rows.OfType<TraceFrameViewModel>());
    }

    // ---------------------------------------------------------------- queries

    private static string Ef(int id, string ms = "12", string time = "2026-12-23 10:00:01.123 +00:00 [INF] ") =>
        $"{time}Executed DbCommand ({ms}ms) [Parameters=[@__id_0='{id}'], CommandType='Text', CommandTimeout='30']\nSELECT [b].[Id], [b].[Title]\nFROM [Books] AS [b]\nWHERE [b].[Id] = @__id_0\n";

    [Fact]
    public void Each_query_of_a_log_keeps_its_own_values()
    {
        var vm = new SqlFormatterViewModel(TestHost.Memory()) { Input = Ef(1) + "2026-12-23 10:00:01.200 +00:00 [INF] Request finished\n" + Ef(2, "1,234") + Ef(3) };
        Assert.Equal(3, vm.Queries.Count);
        Assert.Equal([12L, 1234L, 12L], vm.Queries.Select(q => q.Milliseconds));
        Assert.Contains("= 1", vm.Output, StringComparison.Ordinal);
        vm.SelectedQuery = vm.Queries[1];
        Assert.Contains("= 2", vm.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Request", vm.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("2026", vm.Output, StringComparison.Ordinal);
        Assert.Contains("ran 3 times", vm.QueriesSummary, StringComparison.Ordinal);
        vm.Input = Ef(1);
        Assert.False(vm.HasQueries);
        Assert.Contains("= 1", vm.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void The_console_logger_and_Profiler_are_read_too()
    {
        const string console = """
            info: 23/12/2026 10:00:01.123 RelationalEventId.CommandExecuted[20101] (Microsoft.EntityFrameworkCore.Database.Command)
                  Executed DbCommand (3ms) [Parameters=[], CommandType='Text', CommandTimeout='30']
                  SELECT 1
            info: Microsoft.Hosting.Lifetime[0]
                  Now listening
            fail: Microsoft.EntityFrameworkCore.Database.Command[20102]
                  Failed executing DbCommand (5ms) [Parameters=[], CommandType='Text', CommandTimeout='30']
                  SELECT 2
            """;
        var found = SqlLog.Read(console);
        Assert.Equal(["SELECT 1", "SELECT 2"], found.Select(q => q.Sql));
        Assert.Equal([false, true], found.Select(q => q.Failed));
        Assert.Contains("10:00:01.123", found[0].Time, StringComparison.Ordinal);

        const string profiler = "exec sp_executesql N'SELECT * FROM Books WHERE Id = @id',N'@id int',@id=1\ngo\nexec sp_executesql N'SELECT * FROM Books WHERE Id = @id',N'@id int',@id=2\ngo\n";
        found = SqlLog.Read(profiler);
        Assert.Equal(2, found.Count);
        Assert.Contains("Id = 2", SqlFormatter.Format(found[1].Text, new SqlFormatOptions(true, 4, true)).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT 1 FROM t WHERE a = 'x''y' AND b IN (1, 2, 3)", "SELECT 2\nFROM t WHERE a = N'z' AND b IN (4)")]
    [InlineData("INSERT INTO t VALUES (@p0, @p1)", "INSERT INTO t VALUES (@p12, @p13)")]
    public void Values_do_not_make_another_query(string one, string other) => Assert.Equal(SqlLog.ShapeOf(one), SqlLog.ShapeOf(other));

    [Fact]
    public void Names_do() => Assert.NotEqual(SqlLog.ShapeOf("SELECT * FROM [Books1]"), SqlLog.ShapeOf("SELECT * FROM [Books2]"));

    private static string Clef(int second, int id, int ms, string? request = null) =>
        $$"""{"@t":"2026-12-23T10:00:{{second:00}}.000Z","@mt":"Executed DbCommand ({elapsed}ms) [Parameters=[{parameters}], CommandType='{commandType}', CommandTimeout='{commandTimeout}']{newLine}{commandText}","elapsed":"{{ms}}","parameters":"@__id_0='{{id}}'","commandType":"Text","commandTimeout":30,"newLine":"\n","commandText":"SELECT [b].[Id]\nFROM [Books] AS [b]\nWHERE [b].[Id] = @__id_0"{{(request is null ? "" : $",\"RequestId\":\"{request}\"")}}}""";

    [Fact]
    public async Task The_log_viewer_shows_the_slow_and_the_repeated_queries()
    {
        var host = TestHost.Answering(out _, out var opened);
        using var vm = new JsonLogsViewModel(host);
        var lines = Enumerable.Range(1, 12).Select(i => Clef(1, i, i)).Append(Clef(30, 99, 900)).Append("""{"@t":"2026-12-23T10:00:40Z","@m":"Hello"}""");
        vm.ReceiveText(string.Join('\n', lines));
        await Wait(() => vm.Entries.Count > 0);
        vm.IsQueries = true;
        var query = Assert.Single(vm.Queries);
        Assert.Equal((13, 900L, 978L), (query.Count, query.SlowestMilliseconds, query.TotalMilliseconds));
        Assert.True(query.IsRepeated);
        Assert.Equal(12, query.Burst);

        vm.SelectedQuery = query;
        Assert.True(vm.HasPickedQuery);
        vm.OpenQueryCommand.Execute(null);
        var (tool, text) = Assert.Single(opened.Texts);
        Assert.Equal("sql-formatter", tool);
        Assert.Contains("= 99", SqlFormatter.Format(text, new SqlFormatOptions(true, 4, true)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Requests_at_the_same_time_are_not_a_loop()
    {
        using var vm = new JsonLogsViewModel(TestHost.Memory());
        vm.ReceiveText(string.Join('\n', Enumerable.Range(1, 12).Select(i => Clef(1, i, 1, "r" + i))));
        await Wait(() => vm.Entries.Count > 0);
        vm.IsQueries = true;
        Assert.False(Assert.Single(vm.Queries).IsRepeated);
    }

    [Fact]
    public async Task An_exception_of_the_log_opens_in_Stack_trace()
    {
        var host = TestHost.Answering(out _, out var opened);
        using var vm = new JsonLogsViewModel(host);
        vm.ReceiveText("""{"@t":"2026-12-23T10:00:00Z","@l":"Error","@m":"Broke","@x":"System.Exception: Broke\n   at Shop.A.Run() in /src/A.cs:line 1"}""");
        await Wait(() => vm.Entries.Count > 0);
        vm.Selected = vm.Entries[0];
        Assert.True(vm.HasPickedException);
        Assert.False(vm.HasPickedQuery);
        vm.OpenExceptionCommand.Execute(null);
        Assert.Equal("stack-trace", Assert.Single(opened.Texts).ToolId);
    }

    private static async Task Wait(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        Assert.True(done());
    }
}
