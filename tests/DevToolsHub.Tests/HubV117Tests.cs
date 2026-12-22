using System.Text.Json.Nodes;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

public class TextLogTests
{
    private const string SerilogFile = """
        2026-12-20 09:15:02.113 +00:00 [INF] Starting Bookstore.Api
        2026-12-20 09:15:07.420 +00:00 [DBG] Executed DbCommand (12ms)
        SELECT [b].[Id]
        FROM [Books] AS [b]
        2026-12-20 09:16:12.977 +00:00 [ERR] Payment failed for order 1017
        System.TimeoutException: No answer in 30 s.
         ---> System.IO.IOException: closed
           at Bookstore.Payments.Client.PayAsync()

           at Bookstore.Api.OrdersController.Post()
        2026-12-20 09:17:30.000 +00:00 [WRN] Slow
        """;

    private static IReadOnlyList<LogEntry> Read(string text, string? template = null)
    {
        TextLogFormat? format = null;
        if (template is not null)
        {
            (format, var error) = TextLogFormat.FromTemplate(template);
            Assert.Null(error);
        }

        return JsonLogs.Parse(text, TextLogFormat.Choose(text, format)).Entries;
    }

    [Fact]
    public void Reads_the_default_format_of_the_Serilog_file_sink()
    {
        var entries = Read(SerilogFile);
        Assert.Equal([LogLevel.Information, LogLevel.Debug, LogLevel.Error, LogLevel.Warning], entries.Select(e => e.Level));
        Assert.Equal([1, 2, 5, 11], entries.Select(e => e.Line));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 9, 15, 2, 113, TimeSpan.Zero), entries[0].Timestamp);
        Assert.Equal("Executed DbCommand (12ms)\nSELECT [b].[Id]\nFROM [Books] AS [b]", entries[1].Message);
        Assert.False(entries[1].HasException);
        Assert.Equal("Payment failed for order 1017", entries[2].Message);
        Assert.StartsWith("System.TimeoutException", entries[2].Exception, StringComparison.Ordinal);
        Assert.EndsWith("OrdersController.Post()", entries[2].Exception, StringComparison.Ordinal);
        Assert.Contains("closed", entries[2].Raw, StringComparison.Ordinal);
        Assert.Contains("PayAsync", JsonLogs.Details(entries[2]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[09:15:02 INF] Started", LogLevel.Information, null, "Started")]
    [InlineData("[09:15:02 FTL] Shop.Api.Program: Stopped", LogLevel.Fatal, "Shop.Api.Program", "Stopped")]
    [InlineData("2026-12-20T09:15:02.1134567Z [Warning] [Shop.Api.Orders] Late", LogLevel.Warning, "Shop.Api.Orders", "Late")]
    [InlineData("2026-12-20 09:15:02,113 [12] ERROR Shop.Data.Repo - Failed", LogLevel.Error, "Shop.Data.Repo", "Failed")]
    [InlineData("2026-12-20 09:15:02.1134|INFO|Shop.Web.Home|Listed 3 books", LogLevel.Information, null, "Shop.Web.Home|Listed 3 books")]
    [InlineData("20/12/2026 09:15:02 [VRB] (7) Ping", LogLevel.Trace, null, "(7) Ping")]
    [InlineData("12/20/2026 9:15:02 AM [E] Broken", LogLevel.Error, null, "Broken")]
    [InlineData("[INF] 2026-12-20 09:15:02 Started", LogLevel.Information, null, "Started")]
    [InlineData("2026-12-20 09:15:02 [INF]", LogLevel.Information, null, "")]
    [InlineData("2026-12-20 09:15:02 Started without a level", LogLevel.Unknown, null, "Started without a level")]
    public void Works_out_other_formats(string line, LogLevel level, string? category, string message)
    {
        var entry = Assert.Single(Read(line));
        Assert.Equal((level, category, message), (entry.Level, entry.Category, entry.Message));
        Assert.Equal((9, 15, 2), (entry.Timestamp!.Value.Hour, entry.Timestamp.Value.Minute, entry.Timestamp.Value.Second));
        Assert.Equal(line.StartsWith("[09", StringComparison.Ordinal), entry.IsTimeOnly);
        if (!entry.IsTimeOnly)
        {
            Assert.Equal((2026, 12, 20), (entry.Timestamp.Value.Year, entry.Timestamp.Value.Month, entry.Timestamp.Value.Day));
        }
    }

    [Fact]
    public void One_date_that_can_only_be_month_first_settles_the_whole_file()
    {
        Assert.All(Read("12/05/2026 10:00:00 [INF] a\n12/20/2026 10:00:00 [INF] b"), e => Assert.Equal(12, e.Timestamp!.Value.Month));
        Assert.All(Read("05/12/2026 10:00:00 [INF] a\n20/12/2026 10:00:00 [INF] b"), e => Assert.Equal(12, e.Timestamp!.Value.Month));
    }

    [Fact]
    public void A_word_like_error_in_a_log_without_levels_is_not_a_level()
    {
        var entries = Read("2026-12-20 10:00:00 Started\n2026-12-20 10:00:01 Error reading the file\n2026-12-20 10:00:02 Stopped");
        Assert.Equal(["Started", "Error reading the file", "Stopped"], entries.Select(e => e.Message));
    }

    [Fact]
    public void Properties_at_the_end_of_the_line_can_be_searched()
    {
        var entry = Assert.Single(Read("""2026-12-20 10:00:00 [INF] Paid {"OrderId":1017,"SourceContext":"Shop.Orders"}"""));
        Assert.Equal("Shop.Orders", entry.Category);
        Assert.True(JsonLogs.Matches(entry, new LogFilter(new HashSet<LogLevel> { LogLevel.Information }, "OrderId=1017")));
    }

    [Fact]
    public void Reads_with_the_outputTemplate_of_the_app()
    {
        const string Template = "{Timestamp:dd-MM-yyyy HH:mm:ss.fff} <{ThreadId}> {Level,-11} {MachineName}/{SourceContext} => {Message:lj} {Properties:j}{NewLine}{Exception}";
        const string Log = """
            20-12-2026 09:15:02.113 <7> Information web01/Shop.Api.Orders => Paid 10 EUR {"RequestId":"0HN1:1"}
            20-12-2026 09:15:03.000 <12> Error       web01/Shop.Api.Orders => Failed
            System.InvalidOperationException: boom
               at Shop.Run()
            """;
        foreach (var template in (string[])[Template, "\"outputTemplate\": \"" + Template + "\"", ".WriteTo.File(path, outputTemplate: \"" + Template + "\")"])
        {
            var entries = Read(Log, template);
            Assert.Equal(["Paid 10 EUR", "Failed"], entries.Select(e => e.Message));
            Assert.Equal("Shop.Api.Orders", entries[0].Category);
            Assert.Equal(["ThreadId=7", "MachineName=web01", "RequestId=0HN1:1"], entries[0].Properties.Select(p => p.Key + "=" + p.Value));
            Assert.Equal((LogLevel.Error, 20), (entries[1].Level, entries[1].Timestamp!.Value.Day));
            Assert.Contains("at Shop.Run()", entries[1].Exception, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_template_that_fits_no_line_gives_way_to_what_the_lines_show()
    {
        Assert.Equal(4, Read(SerilogFile, "{Timestamp:HH:mm} {Level:u1}|{Message}").Count);
        Assert.NotNull(TextLogFormat.FromTemplate("{Message:lj}{NewLine}{Exception}").Error);
        Assert.NotNull(TextLogFormat.FromTemplate("{Level} {Level}").Error);
    }

    [Fact]
    public void Json_stays_json_and_text_that_is_no_log_stays_out()
    {
        const string Clef = """{"@t":"2026-12-20T10:00:00Z","@mt":"a"}""";
        Assert.Null(TextLogFormat.Choose(Clef + "\n" + Clef, TextLogFormat.FromTemplate("{Level}{Message}").Format));
        Assert.Null(TextLogFormat.Choose("Shopping list\nmilk\nbread"));
        Assert.False(TextLogFormat.Looks("10:00:00 coffee\n11:00:00 meeting"));
        Assert.True(TextLogFormat.Looks(SerilogFile));
        Assert.Equal("json-logs", ContentDetector.Detect(SerilogFile)[0].ToolId);
        Assert.Equal("json-logs", ContentDetector.Detect("[10:00:00 INF] a\n[10:00:01 INF] b")[0].ToolId);
    }

    [Fact]
    public async Task A_txt_file_is_recognised_while_written_and_followed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"log-{Guid.NewGuid():N}.txt");
        try
        {
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
            await using var writer = new StreamWriter(stream) { AutoFlush = true };
            await writer.WriteAsync("2026-12-20 10:00:00.000 +00:00 [INF] Started\n2026-12-20 10:00:01.000 +00:00 [ERR] Failed\nSystem.Exception: bo");
            Assert.Equal("json-logs", ContentDetector.ForFile(path)[0].ToolId);

            var vm = new JsonLogsViewModel(TestHost.Memory());
            await vm.OpenFilesAsync([path]);
            Assert.True(vm.ShowTemplate);
            Assert.Equal("System.Exception: bo", vm.Entries[1].Exception);

            await writer.WriteAsync("om\n   at Shop.Run()\n2026-12-20 10:00:02.000 +00:00 [INF] Aga");
            Assert.Equal(1, await vm.PollAsync());
            Assert.Equal("System.Exception: boom\n   at Shop.Run()", vm.Entries[1].Exception); // the half line isn't there twice
            await writer.WriteAsync("in\n");
            await vm.PollAsync();
            Assert.Equal(["Started", "Failed", "Again"], vm.Entries.Select(e => e.Message));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_template_is_applied_and_remembered()
    {
        var host = TestHost.Memory();
        var vm = new JsonLogsViewModel(host);
        vm.ReceiveText("2026-12-20 10:00:00 [INF] (Orders) Paid");
        vm.OutputTemplate = "{Message}";
        await vm.ApplyTemplateCommand.ExecuteAsync(null);
        Assert.Contains("{Timestamp}", vm.TemplateNote, StringComparison.Ordinal);

        vm.OutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level:u3}] ({SourceContext}) {Message:lj}{NewLine}{Exception}";
        await vm.ApplyTemplateCommand.ExecuteAsync(null);
        Assert.Equal(("Orders", "Paid"), (vm.Entries[0].Category, vm.Entries[0].Message));
        Assert.Equal(vm.OutputTemplate, new JsonLogsViewModel(host).OutputTemplate);
    }
}

public class FakeJsonTests
{
    private static FakeJsonNode Analyze(string json)
    {
        var (root, error) = FakeJson.Analyze(json);
        Assert.Null(error);
        return root!;
    }

    private static FakeJsonNode At(FakeJsonNode root, string path) =>
        All(root).Single(n => n.Path == path);

    private static IEnumerable<FakeJsonNode> All(FakeJsonNode node) => node.Children.SelectMany(All).Prepend(node);

    private static JsonNode Make(FakeJsonNode root, int? count = null, int seed = 1)
    {
        var result = FakeJson.Generate(root, count, FakeLocale.Portuguese, new Random(seed));
        Assert.Null(result.Error);
        return JsonNode.Parse(result.Text)!;
    }

    [Fact]
    public void Guesses_from_names_and_values_in_nested_objects_and_lists()
    {
        var root = Analyze(ToolExamples.FakeJson);
        FakeField Field(string path)
        {
            Assert.Equal(FakeRuleKind.Field, At(root, path).Rule.Kind);
            return At(root, path).Rule.Field;
        }

        Assert.Equal(FakeField.Id, Field("id"));
        Assert.Equal(FakeField.DateTime, Field("createdAt"));
        Assert.Equal(FakeField.FullName, Field("customer.name"));
        Assert.Equal(FakeField.Email, Field("customer.email"));
        Assert.Equal(FakeField.Date, Field("customer.birthDate"));
        Assert.Equal(FakeField.TaxNumber, Field("customer.nif"));
        Assert.Equal(FakeField.Street, Field("customer.address.street"));
        Assert.Equal(FakeField.PostalCode, Field("customer.address.postalCode"));
        Assert.Equal(FakeField.City, Field("customer.address.city"));
        Assert.Equal(FakeField.Words, Field("lines[].title"));
        Assert.Equal(FakeField.Number, Field("lines[].quantity"));
        Assert.Equal(FakeField.Amount, Field("lines[].price"));
        Assert.Equal(FakeRuleKind.Pattern, At(root, "reference").Rule.Kind);
        Assert.Equal(FakeRuleKind.Pattern, At(root, "lines[].isbn").Rule.Kind);
        Assert.Equal(FakeRuleKind.Sample, At(root, "status").Rule.Kind);
        Assert.Equal(FakeRuleKind.Sample, At(root, "tags[]").Rule.Kind);
    }

    [Theory]
    [InlineData("""{"clientes":[{"nome":"Ana Reis","telemóvel":"912345678","morada":"Rua A, 1","código_postal":"1000-001"}]}""", "clientes[].nome", FakeField.FullName)]
    [InlineData("""{"clientes":[{"telemóvel":"912345678"}]}""", "clientes[].telemóvel", FakeField.Phone)]
    [InlineData("""{"moradaFiscal":"Rua A, 1"}""", "moradaFiscal", FakeField.Street)]
    [InlineData("""{"código_postal":"1000-001"}""", "código_postal", FakeField.PostalCode)]
    [InlineData("""{"product":{"name":"Blue pen"}}""", "product.name", FakeField.Words)]
    [InlineData("""{"supplier":{"name":"Acme"}}""", "supplier.name", FakeField.Company)]
    [InlineData("""{"deletedAt":null}""", "deletedAt", FakeField.DateTime)]
    [InlineData("""{"createdAt":1766224800}""", "createdAt", FakeField.DateTime)]
    public void Guesses_these(string json, string path, FakeField field) =>
        Assert.Equal(new FakeRule(FakeRuleKind.Field, field), At(Analyze(json), path).Rule);

    [Fact]
    public void One_object_keeps_its_shape_types_and_formats()
    {
        var sample = JsonNode.Parse(ToolExamples.FakeJson)!;
        var made = Make(Analyze(ToolExamples.FakeJson));
        SameShape(sample, made);
        Assert.Matches("^ORD-[1-9]?[0-9]{3,4}$", made["reference"]!.GetValue<string>());
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", made["createdAt"]!.GetValue<string>());
        Assert.True(FakeData.IsValidNif(made["customer"]!["nif"]!.GetValue<string>()));
        Assert.InRange(made["lines"]![0]!["price"]!.GetValue<decimal>(), 10m, 99.99m);

        static void SameShape(JsonNode a, JsonNode b)
        {
            Assert.Equal(a.GetValueKind(), b.GetValueKind());
            if (a is JsonObject o)
            {
                Assert.Equal(o.Select(p => p.Key), b.AsObject().Select(p => p.Key));
                foreach (var (key, value) in o)
                {
                    SameShape(value!, b[key]!);
                }
            }
            else if (a is JsonArray list)
            {
                Assert.Equal(list.Count, b.AsArray().Count);
                SameShape(list[0]!, b[0]!);
            }
        }
    }

    [Fact]
    public void Lists_get_the_items_asked_for_at_every_level()
    {
        var root = Analyze("""[{"id":7,"orders":[{"id":1,"lines":[{"id":1}]}],"matrix":[[1,2]],"none":[]}]""");
        At(root, "[].orders").Count = 2;
        At(root, "[].orders[].lines").Count = 3;
        var made = Make(root, 4).AsArray();
        Assert.Equal([1, 2, 3, 4], made.Select(o => o!["id"]!.GetValue<int>()));
        Assert.Equal(Enumerable.Range(1, 24), made.SelectMany(o => o!["orders"]!.AsArray()).SelectMany(o => o!["lines"]!.AsArray()).Select(l => l!["id"]!.GetValue<int>()));
        Assert.Equal(2, made[0]!["matrix"]![0]!.AsArray().Count);
        Assert.Empty(made[0]!["none"]!.AsArray());
        Assert.IsType<JsonObject>(Make(root)); // one item of the list
    }

    [Fact]
    public void Items_with_different_properties_make_one_shape()
    {
        var root = Analyze("""[{"a":null},{"a":"Open","b":1},{"a":"Closed"}]""");
        Assert.Equal(["a", "b"], root.Item!.Children.Select(c => c.Name));
        Assert.All(Make(root, 20).AsArray(), o => Assert.Contains(o!["a"]!.GetValue<string>(), (string[])["Open", "Closed"]));
    }

    [Fact]
    public void Name_and_email_go_together_and_two_people_are_two()
    {
        var root = Analyze("""{"customer":{"firstName":"A","contact":{"email":"a@example.com"}},"seller":{"firstName":"B"}}""");
        var made = Make(root, 30).AsArray();
        Assert.All(made, o =>
        {
            var first = o!["customer"]!["firstName"]!.GetValue<string>();
            var email = o["customer"]!["contact"]!["email"]!.GetValue<string>();
            Assert.Equal(char.ToLowerInvariant(first.Normalize(System.Text.NormalizationForm.FormD)[0]), email[0]);
        });
        Assert.Contains(made, o => o!["customer"]!["firstName"]!.ToString() != o["seller"]!["firstName"]!.ToString());
    }

    [Fact]
    public void Types_and_date_formats_follow_the_sample()
    {
        var made = Make(Analyze("""{"price":"12.50","date":"20/12/2026 10:30","createdAt":1766224800000,"nif":123456789,"at":"10:30","age":34,"rate":0.05,"lat":-9.14}"""));
        Assert.Matches(@"^\d\d/\d\d/\d{4} \d\d:\d\d$", made["date"]!.GetValue<string>());
        Assert.Equal(13, made["createdAt"]!.ToJsonString().Length);
        Assert.True(FakeData.IsValidNif(made["nif"]!.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Matches(@"^([01]\d|2[0-3]):[0-5]\d$", made["at"]!.GetValue<string>());
        Assert.InRange(made["age"]!.GetValue<int>(), 10, 99);
        Assert.InRange(made["rate"]!.GetValue<decimal>(), 0m, 1m);
        Assert.InRange(made["lat"]!.GetValue<decimal>(), -10m, -1m);
        Assert.Equal(System.Text.Json.JsonValueKind.String, made["price"]!.GetValueKind());
    }

    [Fact]
    public void Says_what_is_wrong_with_a_sample()
    {
        Assert.NotNull(FakeJson.Analyze("""{"a":""").Error);
        Assert.NotNull(FakeJson.Analyze("[]").Error);
        Assert.NotNull(FakeJson.Analyze("42").Error);
        Assert.NotNull(FakeJson.Analyze("""{"a":1,"a":2}""").Error);
        var root = Analyze("""{"a":[{"b":[{"c":[1]}]}]}""");
        At(root, "a").Count = At(root, "a[].b").Count = At(root, "a[].b[].c").Count = 1000;
        Assert.NotNull(FakeJson.Generate(root, 10_000, FakeLocale.English).Error);
    }

    [Fact]
    public void The_tool_makes_data_as_the_properties_are_changed()
    {
        var vm = new FakeDataViewModel(TestHost.Memory());
        vm.LoadExample();
        Assert.Equal(1, vm.Page);
        Assert.IsType<JsonObject>(JsonNode.Parse(vm.JsonText));

        FakeJsonRow Row(string path) => vm.JsonRows.Single(r => r.Path == path);
        Assert.All(vm.JsonRows.Where(r => r.HasValue), r => Assert.NotNull(r.Choice));
        Row("status").Choice = vm.Choices.Single(c => c.Rule == new FakeRule(FakeRuleKind.Field, FakeField.City));
        Row("id").Choice = vm.Choices.Single(c => c.Rule.Kind == FakeRuleKind.Omit);
        Row("lines").Count = 5;
        vm.Result = "List";
        vm.JsonCount = 3;
        var list = JsonNode.Parse(vm.JsonText)!.AsArray();
        Assert.Equal(3, list.Count);
        Assert.Null(list[0]!["id"]);
        Assert.Equal(5, list[0]!["lines"]!.AsArray().Count);

        // Editing the sample keeps what was chosen, also through text that doesn't read.
        var edited = vm.SampleJson.Replace("\"id\": 1,", "\"id\": 1, \"extra\": true,", StringComparison.Ordinal);
        vm.SampleJson = edited[..^3];
        Assert.True(vm.HasSampleError);
        vm.SampleJson = edited;
        Assert.False(vm.HasSampleError);
        Assert.Equal(5, Row("lines").Count);
        Assert.Equal("City", Row("status").Choice!.Title);
        Assert.Equal(3, JsonNode.Parse(vm.JsonText)!.AsArray().Count);
    }
}
