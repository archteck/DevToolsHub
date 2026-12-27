using System.Text.Json;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;
using TempDir = DevToolsHub.Tests.DotnetEnv.TempDir;

namespace DevToolsHub.Tests;

/// <summary>A log is copied with made-up names in the place of what is private.</summary>
public sealed class HubV270PrivateLogsTests : IDisposable
{
    private const string Jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0In0.c2lnbmF0dXJlLW9mLXRlc3Q";

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static IReadOnlyList<LogEntry> Parse(string text) => JsonLogs.Parse(text, TextLogFormat.Choose(text, null)).Entries;

    private static LogEntry Event(string message, params (string Name, string Value)[] properties) =>
        new(1, DateTimeOffset.UnixEpoch, LogLevel.Information, message, null, "Shop.Orders", [.. properties.Select(p => new KeyValuePair<string, string>(p.Name, p.Value))], message) { IsText = true };

    private static string Scrub(string message, params (string Name, string Value)[] properties) => new LogScrubber().Scrub(Event(message, properties)).Message;

    [Theory]
    [InlineData("Mail to ana.silva@contoso.pt failed", "Mail to user1@example.com failed")]
    [InlineData("GET /find?mail=ana%40contoso.pt&page=2", "GET /find?mail=user1@example.com&page=2")]
    [InlineData("From 10.20.30.40:5123", "From 198.18.0.1:5123")]
    [InlineData("From ::ffff:10.20.30.40 and 10.20.30.40", "From 198.18.0.1 and 198.18.0.1")]
    [InlineData("From [fe80::1c2:3]:443", "From [2001:db8::1]:443")]
    [InlineData("Order 5f0c7a52-9f0e-4a43-8d5e-0a1b2c3d4e5f and 5F0C7A529F0E4A438D5E0A1B2C3D4E5F", "Order 00000000-0000-0000-0000-000000000001 and 00000000000000000000000000000001")]
    [InlineData("Authorization: Bearer abcdef", "Authorization: Bearer secret-1")]
    [InlineData("sent Bearer abc123456 ok", "sent Bearer secret-1 ok")]
    [InlineData("token " + Jwt, "token secret-1")]
    [InlineData("Server=db7;User Id=sales;Password=a b,c!;Encrypt=True", "Server=server-1;User Id=user-1;Password=secret-1;Encrypt=True")]
    [InlineData("Data Source=db7.corp.local,1433;Database=Shop", "Data Source=server-1,1433;Database=Shop")]
    [InlineData("error: password=hunter", "error: password=secret-1")]
    [InlineData("body {\"password\":\"hunter\",\"page\":2}", "body {\"password\":\"secret-1\",\"page\":2}")]
    [InlineData("body {\\\"password\\\":\\\"hunter\\\",\\\"page\\\":2}", "body {\\\"password\\\":\\\"secret-1\\\",\\\"page\\\":2}")]
    [InlineData("cut {\"page\":2,\"password\":\"hun", "cut {\"page\":2,\"password\":\"secret-1")]
    [InlineData("https://ana:pw@pay.contoso.local/x?sig=abc%2F&v=1", "https://secret-2@server-1/x?sig=secret-1&v=1")]
    [InlineData("OrderId=1017, then /api/orders/1017", "OrderId=9000001, then /api/orders/9000001")]
    [InlineData("Login failed for user 'CONTOSO\\ana'.", "Login failed for user 'user-1'.")]
    [InlineData("in C:\\Users\\ana\\src\\A.cs:line 4", "in C:\\Users\\user-1\\src\\A.cs:line 4")]
    [InlineData("[Parameters=[@p0='Rua Nova 1' (Size = 50), @p1='1017', @p2='?'], x]", "[Parameters=[@p0='value-1' (Size = 50), @p1='9000001', @p2='?'], x]")]
    [InlineData("call +351 912 345 678 now", "call number-1 now")]
    [InlineData("card 4111 1111 1111 1111 refused", "card number-1 refused")]
    [InlineData("to PT50000201231234567890154 today", "to number-1 today")]
    [InlineData("key AKIAIOSFODNN7EXAMPLE", "key secret-1")]
    public void What_is_private_gets_a_made_up_name(string text, string expected) => Assert.Equal(expected, Scrub(text));

    [Theory]
    [InlineData("Now listening on: http://localhost:5000")]
    [InlineData("From 127.0.0.1 and ::1")]
    [InlineData("System.Data, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")]
    [InlineData("Mozilla/5.0 Chrome/120.0.0.0 Safari/537.36")]
    [InlineData("Took 1017 ms at 2026-12-23 14:02:11.123 +00:00")]
    [InlineData("SELECT [o].[Id] FROM [Orders] AS [o] WHERE [o].[Id] = @id AND o.OrderId = t1.Id")]
    [InlineData("Paying order {OrderId} with password: {Password}")]
    [InlineData("EventId: 20101, ThreadId=1234, TokenCount: 512, StatusCode=500")]
    [InlineData("Invalid Id: not found")]
    [InlineData("at Shop.Orders.OrdersController.<PayAsync>d__4.MoveNext() in /src/Orders/OrdersController.cs:line 142")]
    [InlineData("See https://learn.microsoft.com/ef/core and https://tools.ietf.org/html/rfc9110#section-15.6.1")]
    public void The_rest_stays_as_it_is(string text) => Assert.Equal(text, Scrub(text));

    [Fact]
    public void The_message_says_the_same_made_up_name_as_the_property()
    {
        Assert.Equal("Order 9000001 of user-1 took 101 ms", Scrub("Order 1017 of ana took 101 ms", ("OrderId", "1017"), ("UserName", "ana")));

        // Not inside another word, a date or a namespace.
        Assert.Equal("2026-12-23 user-1 anagram Orders.ana.Api", Scrub("2026-12-23 ana anagram Orders.ana.Api", ("OrderId", "2026"), ("UserName", "ana")));
        Assert.Equal("System.Exception of system", Scrub("System.Exception of system", ("UserName", "system")));
    }

    [Fact]
    public void Json_keeps_its_shape_its_times_and_its_numbers()
    {
        var entry = Parse("""{"@t":"2026-12-23T10:00:00.1230000Z","@l":"Error","@mt":"Paying {OrderId} for {UserName}","OrderId":1017,"UserName":"ana.silva","Elapsed":12.50,"Ok":true,"EventId":{"Id":20101},"Auth":{"Token":{"Value":"abc"},"Mail":["a@b.pt","c@d.pt"]},"SourceContext":"Contoso.Pay","@x":"System.Exception: ana.silva has no card"}""")[0];
        var report = new ScrubReport();
        var scrubbed = new LogScrubber(["contoso"]).Scrub(entry, report);
        Assert.Equal("""{"@t":"2026-12-23T10:00:00.1230000Z","@l":"Error","@mt":"Paying {OrderId} for {UserName}","OrderId":9000001,"UserName":"user-1","Elapsed":12.50,"Ok":true,"EventId":{"Id":20101},"Auth":{"Token":{"Value":"secret-1"},"Mail":["user1@example.com","user2@example.com"]},"SourceContext":"Name1.Pay","@x":"System.Exception: user-1 has no card"}""", scrubbed.Raw);
        Assert.Equal(("Paying 9000001 for user-1", "Name1.Pay", "System.Exception: user-1 has no card"), (scrubbed.Message, scrubbed.Category, scrubbed.Exception));
        Assert.Equal((entry.Timestamp, entry.Level), (scrubbed.Timestamp, scrubbed.Level));
        Assert.Equal("1 secret, 2 emails, 1 id, 1 person, 1 word of yours", report.ToString());
        Assert.DoesNotContain("ana", JsonLogs.Details(scrubbed), StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_has_the_same_name_in_every_event_also_where_nothing_says_what_it_is()
    {
        var entries = Parse("""
            {"@t":"2026-12-23T10:00:00Z","@m":"Locked out ana.silva from db-07"}
            {"@t":"2026-12-23T10:00:01Z","@m":"Request","UserName":"ana.silva","MachineName":"db-07","RequestId":"0HN1:00000003"}
            {"@t":"2026-12-23T10:00:02Z","@m":"Slow 0HN1:00000003","UserName":"rui"}
            """);
        var lines = new LogScrubber().ScrubRaw(entries, cancel: TestContext.Current.CancellationToken);
        Assert.Contains("Locked out user-1 from server-1", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"RequestId\":\"request-1\"", lines[1], StringComparison.Ordinal);
        Assert.Contains("Slow request-1\",\"UserName\":\"user-2\"", lines[2], StringComparison.Ordinal);
        Assert.All(lines, l => JsonDocument.Parse(l).Dispose());
    }

    [Fact]
    public void A_text_log_can_still_be_read()
    {
        var entries = Parse("""
            2026-12-23 10:00:00.123 +00:00 [INF] Login of ana@contoso.pt from 10.1.2.3
            2026-12-23 10:00:01.123 +00:00 [ERR] Failed UserName=rui.costa OrderId=1017
            System.Exception: rui.costa has no order 1017
               at Shop.Orders.Pay() in /home/rui/src/Orders.cs:line 8
            """);
        var text = string.Join('\n', new LogScrubber().ScrubRaw(entries, cancel: TestContext.Current.CancellationToken));
        Assert.Equal("""
            2026-12-23 10:00:00.123 +00:00 [INF] Login of user1@example.com from 198.18.0.1
            2026-12-23 10:00:01.123 +00:00 [ERR] Failed UserName=user-1 OrderId=9000001
            System.Exception: user-1 has no order 9000001
               at Shop.Orders.Pay() in /home/user-2/src/Orders.cs:line 8
            """.ReplaceLineEndings("\n"), text.ReplaceLineEndings("\n"));
        Assert.Equal(2, Parse(text).Count);
    }

    [Fact]
    public async Task A_name_that_only_another_event_says_is_replaced_too()
    {
        var path = Path.Combine(_temp.Root, "names.clef");
        await File.WriteAllTextAsync(path, """
            {"@t":"2026-12-23T10:00:00Z","@m":"Locked out ana.silva and rui.costa from db-07"}
            {"@t":"2026-12-23T10:00:01Z","@m":"Signed in","UserName":"ana.silva","MachineName":"db-07"}

            """, TestContext.Current.CancellationToken);
        using var vm = new JsonLogsViewModel(TestHost.Memory()) { HidePrivate = true };
        await vm.OpenFilesAsync([path]);
        vm.Selected = vm.Entries[0];
        Assert.Contains("Locked out user-1 and rui.costa from server-1", vm.Details, StringComparison.Ordinal);

        // Also one that comes while it is followed.
        await File.AppendAllTextAsync(path, """{"@t":"2026-12-23T10:00:02Z","@m":"Signed in","UserName":"rui.costa"}""" + "\n", TestContext.Current.CancellationToken);
        Assert.Equal(1, await vm.PollAsync());
        vm.Selected = null;
        vm.Selected = vm.Entries[0];
        Assert.Contains("Locked out user-1 and user-2 from server-1", vm.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_viewer_shows_copies_and_saves_without_what_is_private()
    {
        var host = TestHost.Memory();
        var path = Path.Combine(_temp.Root, "app.clef");
        const string Log = """
            {"@t":"2026-12-23T10:00:00Z","@m":"Mail to ana@contoso.pt","SourceContext":"Contoso.Mail"}
            {"@t":"2026-12-23T10:00:01Z","@m":"Mail to rui@contoso.pt","SourceContext":"Contoso.Mail"}
            """;
        await File.WriteAllTextAsync(path, Log, TestContext.Current.CancellationToken);
        using var vm = new JsonLogsViewModel(host);
        await vm.OpenFilesAsync([path]);
        vm.Selected = vm.Entries[1];
        Assert.Contains("rui@contoso.pt", vm.Details, StringComparison.Ordinal);
        Assert.False(vm.HasPrivateNote);

        vm.HidePrivate = true;
        vm.PrivateWords = "Contoso, ";
        Assert.Contains("Mail to user1@example.com", vm.Details, StringComparison.Ordinal);
        Assert.StartsWith("Replaced: 1 email, 1 word of yours.", vm.PrivateNote, StringComparison.Ordinal);
        await vm.CopyDetailsCommand.ExecuteAsync(null);
        Assert.Equal(vm.Details, await host.Clipboard.GetTextAsync());

        // The one that was already copied keeps its name.
        await vm.CopyShownCommand.ExecuteAsync(null);
        var copied = (await host.Clipboard.GetTextAsync())!.Split('\n');
        Assert.Contains("user2@example.com", copied[0], StringComparison.Ordinal);
        Assert.Contains("user1@example.com", copied[1], StringComparison.Ordinal);
        Assert.DoesNotContain("contoso", string.Join('\n', copied), StringComparison.OrdinalIgnoreCase);

        // What is on the list, and on the disk, is the log.
        Assert.Equal("Mail to ana@contoso.pt", vm.Entries[0].Message);
        Assert.Equal(Log, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));

        using var again = new JsonLogsViewModel(host);
        Assert.Equal((true, "Contoso"), (again.HidePrivate, again.PrivateWords));
        vm.HidePrivate = false;
        Assert.Contains("rui@contoso.pt", vm.Details, StringComparison.Ordinal);
        await vm.CopyShownCommand.ExecuteAsync(null);
        Assert.Equal(Log.ReplaceLineEndings("\n"), await host.Clipboard.GetTextAsync());
    }
}
