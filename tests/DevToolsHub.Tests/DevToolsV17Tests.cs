using System.Text.Json.Nodes;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Tests;

public class StringEscaperTests
{
    [Theory]
    [InlineData(EscapeLanguage.CSharp, "Say \"hi\"\n\tC:\\temp", "Say \\\"hi\\\"\\n\\tC:\\\\temp")]
    [InlineData(EscapeLanguage.CSharpVerbatim, "Say \"hi\" C:\\temp", "Say \"\"hi\"\" C:\\temp")]
    [InlineData(EscapeLanguage.Json, "Say \"hi\"\n/é", "Say \\\"hi\\\"\\n/é")]
    [InlineData(EscapeLanguage.Sql, "O'Brien's", "O''Brien''s")]
    [InlineData(EscapeLanguage.Xml, "<a href=\"x\">Tom & Jerry's</a>", "&lt;a href=&quot;x&quot;&gt;Tom &amp; Jerry&apos;s&lt;/a&gt;")]
    [InlineData(EscapeLanguage.Regex, "1+1=2 (really?)", "1\\+1=2\\ \\(really\\?\\)")]
    [InlineData(EscapeLanguage.Csv, "a, \"b\"", "\"a, \"\"b\"\"\"")]
    public void Escapes_and_back(EscapeLanguage language, string text, string escaped)
    {
        Assert.Equal(escaped, StringEscaper.Escape(language, text).Text);
        Assert.Equal(text, StringEscaper.Unescape(language, escaped).Text);
    }

    [Fact]
    public void Quotes_and_unquotes_literals()
    {
        Assert.Equal("N'O''Brien'", StringEscaper.Escape(EscapeLanguage.Sql, "O'Brien", addQuotes: true).Text);
        Assert.Equal("O'Brien", StringEscaper.Unescape(EscapeLanguage.Sql, "N'O''Brien'").Text);
        Assert.Equal("a\"b", StringEscaper.Unescape(EscapeLanguage.CSharpVerbatim, "@\"a\"\"b\"").Text);
        Assert.Equal("é😀", StringEscaper.Unescape(EscapeLanguage.CSharp, "\"\\u00e9\\U0001F600\"").Text);
        Assert.False(StringEscaper.Unescape(EscapeLanguage.CSharp, "bad \\q").Success);
    }
}

public class UrlParserTests
{
    [Fact]
    public void Splits_a_url_into_parts()
    {
        var parts = UrlParser.Parse("https://user@bookstore.example:8443/api/books/42%20x?q=dune+messiah&sort=title&flag#reviews").Parts!;
        Assert.Equal("https", parts.Scheme);
        Assert.Equal("user", parts.UserInfo);
        Assert.Equal("bookstore.example", parts.Host);
        Assert.Equal(8443, parts.Port);
        Assert.Equal(["api", "books", "42 x"], parts.Segments);
        Assert.Equal([new QueryParameter("q", "dune messiah"), new QueryParameter("sort", "title"), new QueryParameter("flag", string.Empty, false)], parts.Query);
        Assert.Equal("reviews", parts.Fragment);
        Assert.Equal("https://bookstore.example:8443", parts.Origin);
    }

    [Fact]
    public void Reads_bare_query_strings_and_rebuilds_urls()
    {
        Assert.Equal(2, UrlParser.Parse("?a=1&b=two%20words").Parts!.Query.Count);
        var parts = UrlParser.Parse("bookstore.example/search?q=x").Parts!;
        Assert.Equal("https", parts.Scheme);
        var rebuilt = UrlParser.WithQuery(parts, [new("q", "dune & co"), new("page", "2")]);
        Assert.Equal("https://bookstore.example/search?q=dune%20%26%20co&page=2", rebuilt);
        Assert.NotNull(UrlParser.Parse("https://exa mple").Error);
    }
}

public class SqlTableToCSharpTests
{
    private const string Script = """
        SET ANSI_NULLS ON
        GO
        CREATE TABLE [dbo].[tblBookCategories](
            [CategoryID] [int] IDENTITY(1,1) NOT NULL,
            [Name] [nvarchar](100) NOT NULL,
            [Code] [varchar](10) NULL,
            [Price] [decimal](18, 2) NOT NULL DEFAULT ((0)),
            [Created_At] [datetime2](7) NOT NULL,
            [IsActive] [bit] NULL,
            [RowVersion] [timestamp] NOT NULL,
            [ExternalId] [uniqueidentifier] NULL,
         CONSTRAINT [PK_tblBookCategories] PRIMARY KEY CLUSTERED ([CategoryID] ASC) WITH (PAD_INDEX = OFF) ON [PRIMARY]
        ) ON [PRIMARY]
        GO
        create table sales.order_lines (order_id int not null, line_no int not null, notes text, primary key (order_id, line_no));
        """;

    [Fact]
    public void Reads_tables_columns_and_keys()
    {
        var tables = SqlTableToCSharp.Parse(Script);
        Assert.Equal(2, tables.Count);
        var books = tables[0];
        Assert.Equal(("dbo", "tblBookCategories"), (books.Schema, books.Name));
        Assert.Equal(["CategoryID"], books.Keys);
        Assert.Equal(8, books.Columns.Count);
        Assert.True(books.Columns[0].Identity);
        Assert.Equal(100, books.Columns[1].MaxLength);
        Assert.Equal("18, 2", books.Columns[3].Precision);
        Assert.True(books.Columns[6].RowVersion);
        Assert.Equal(["order_id", "line_no"], tables[1].Keys);
    }

    [Fact]
    public void Writes_entity_classes_with_annotations()
    {
        var code = SqlTableToCSharp.Generate(Script, new SqlToCSharpOptions("Bookstore.Data", DbContext: true)).Text;
        Assert.Contains("[Table(\"tblBookCategories\")]\npublic class BookCategory", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("    [Key]\n    public int CategoryID { get; set; }", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("[MaxLength(100)]\n    public required string Name { get; set; }", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("[Unicode(false)]\n    public string? Code { get; set; }", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("[Column(TypeName = \"decimal(18, 2)\")]\n    public decimal Price", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("[Column(\"Created_At\")]\n    public DateTime CreatedAt", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("[Timestamp]\n    public byte[] RowVersion", code.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("public Guid? ExternalId", code, StringComparison.Ordinal);
        Assert.Contains("[Table(\"order_lines\", Schema = \"sales\")]", code, StringComparison.Ordinal);
        Assert.Contains("[PrimaryKey(nameof(OrderId), nameof(LineNo))]", code, StringComparison.Ordinal);
        Assert.Contains("public class OrderLine", code, StringComparison.Ordinal);
        Assert.Contains("public DbSet<BookCategory> BookCategories => Set<BookCategory>();", code, StringComparison.Ordinal);
        Assert.Contains("namespace Bookstore.Data;", code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Categories", "Category")]
    [InlineData("Addresses", "Address")]
    [InlineData("OrderStatus", "OrderStatus")]
    [InlineData("Boxes", "Box")]
    [InlineData("Books", "Book")]
    public void Singular_names(string plural, string singular) => Assert.Equal(singular, SqlTableToCSharp.Singular(plural));

    [Fact]
    public void Says_when_there_is_no_table() => Assert.False(SqlTableToCSharp.Generate("SELECT 1").Success);
}

public class JsonLogsTests
{
    [Fact]
    public void Reads_serilog_compact_and_renders_templates()
    {
        const string clef = """
            {"@t":"2026-12-19T10:00:00.123Z","@mt":"Order {OrderId} paid {Amount:N2}","OrderId":42,"Amount":9.5,"SourceContext":"Bookstore.Orders.Service"}
            {"@t":"2026-12-19T10:00:01Z","@mt":"Failed","@l":"Error","@x":"System.Exception: boom\n   at X","RequestPath":"/api/orders"}
            """;
        var result = JsonLogs.Parse(clef);
        Assert.Equal(2, result.Entries.Count);
        var first = result.Entries[0];
        Assert.Equal(LogLevel.Information, first.Level);
        Assert.Equal("Order 42 paid 9.5", first.Message);
        Assert.Equal("Service", first.ShortCategory);
        Assert.Equal(LogLevel.Error, result.Entries[1].Level);
        Assert.True(result.Entries[1].HasException);
        Assert.Equal("Serilog compact (CLEF)", result.Format);
    }

    [Fact]
    public void Reads_microsoft_json_console_and_arrays()
    {
        const string ms = """
            {"Timestamp":"2026-12-19 10:00:00Z","EventId":1,"LogLevel":"Warning","Category":"Microsoft.AspNetCore.Hosting","Message":"Slow request","State":{"Path":"/books","{OriginalFormat}":"Slow request"}}
            not json: a stack line
            """;
        var result = JsonLogs.Parse(ms);
        var entry = Assert.Single(result.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("Microsoft.AspNetCore.Hosting", entry.Category);
        Assert.Contains(entry.Properties, p => p.Key == "Path" && p.Value == "/books");
        Assert.Equal("not json: a stack line", entry.Exception);

        var array = JsonLogs.Parse("""[{"level":"info","msg":"a"},{"level":"error","msg":"b"}]""");
        Assert.Equal([LogLevel.Information, LogLevel.Error], array.Entries.Select(e => e.Level));
    }

    [Fact]
    public void Filters_by_level_text_and_property()
    {
        var entries = JsonLogs.Parse("""
            {"@t":"2026-12-19T10:00:00Z","@m":"Paid order","OrderId":42}
            {"@t":"2026-12-19T10:00:01Z","@m":"Paid order","OrderId":43,"@l":"Warning"}
            {"@t":"2026-12-19T10:00:02Z","@m":"Shipped order","OrderId":42}
            """).Entries;
        var all = new HashSet<LogLevel>(Enum.GetValues<LogLevel>());
        Assert.Equal(2, entries.Count(e => JsonLogs.Matches(e, new LogFilter(all, "OrderId=42"))));
        Assert.Equal(1, entries.Count(e => JsonLogs.Matches(e, new LogFilter(all, "paid -OrderId=43"))));
        Assert.Equal(1, entries.Count(e => JsonLogs.Matches(e, new LogFilter(new HashSet<LogLevel> { LogLevel.Warning }))));
        Assert.Equal(1, entries.Count(e => JsonLogs.Matches(e, new LogFilter(all, "\"shipped order\""))));
        Assert.True(JsonLogs.Looks("{\"@t\":\"x\"}\n{\"@t\":\"y\"}"));
        Assert.False(JsonLogs.Looks("{\"a\":1}"));
    }
}

public class FakeDataTests
{
    private static readonly FakeColumn[] s_columns =
    [
        new(FakeField.Id, "Id"), new(FakeField.FullName, "Name"), new(FakeField.Email, "Email"), new(FakeField.Iban, "Iban"),
        new(FakeField.TaxNumber, "Nif"), new(FakeField.Amount, "Balance"), new(FakeField.Boolean, "IsActive"), new(FakeField.Date, "BirthDate"),
    ];

    [Fact]
    public void Generates_valid_ibans_and_tax_numbers()
    {
        var random = new Random(7);
        for (var i = 0; i < 50; i++)
        {
            Assert.True(FakeData.IsValidNif(FakeData.Nif(random)));
            Assert.True(FakeData.IsValidIban(FakeData.Iban(random, FakeLocale.Portuguese)));
            Assert.True(FakeData.IsValidIban(FakeData.Iban(random, FakeLocale.English)));
        }

        Assert.True(FakeData.IsValidIban("GB82 WEST 1234 5698 7654 32")); // The textbook example.
    }

    [Fact]
    public void Writes_json_csv_sql_and_csharp()
    {
        var rows = FakeData.Rows(s_columns, 3, FakeLocale.Portuguese, new Random(1));
        var json = JsonNode.Parse(FakeData.Format(s_columns, rows, FakeFormat.Json))!.AsArray();
        Assert.Equal(3, json.Count);
        Assert.Equal(1, (int)json[0]!["Id"]!);
        Assert.EndsWith("@example.com", (string?)json[0]!["Email"], StringComparison.Ordinal);
        Assert.Equal(4, FakeData.Format(s_columns, rows, FakeFormat.Csv).Trim().Split('\n').Length);
        var sql = FakeData.Format(s_columns, rows, FakeFormat.SqlInsert, "Customers");
        Assert.StartsWith("INSERT INTO [Customers] ([Id], [Name], [Email]", sql, StringComparison.Ordinal);
        Assert.EndsWith(");", sql.TrimEnd(), StringComparison.Ordinal);
        var cs = FakeData.Format(s_columns, rows, FakeFormat.CSharp, "Customers");
        Assert.StartsWith("var items = new List<Customer>", cs, StringComparison.Ordinal);
        Assert.Contains("BirthDate = new DateOnly(", cs, StringComparison.Ordinal);
    }

    [Fact]
    public void Lorem_ipsum_counts()
    {
        Assert.Equal("Lorem ipsum dolor", FakeData.Lorem(LoremUnit.Words, 3, true));
        Assert.Equal(12, FakeData.Lorem(LoremUnit.Words, 12, false).Split(' ').Length);
        Assert.Equal(3, FakeData.Lorem(LoremUnit.Paragraphs, 3, true).Split("\n\n").Length);
        Assert.StartsWith("Lorem ipsum", FakeData.Lorem(LoremUnit.Sentences, 2, true), StringComparison.Ordinal);
    }
}

public class V17DetectorAndViewModelTests
{
    [Theory]
    [InlineData("https://bookstore.example/api/books?q=dune", "url-parser")]
    [InlineData("CREATE TABLE dbo.Books (Id int NOT NULL PRIMARY KEY, Title nvarchar(200) NOT NULL)", "sql-to-csharp")]
    [InlineData("trigger:\n  - main\npool:\n  vmImage: windows-latest\nsteps:\n  - script: dotnet build\n", "json-yaml")]
    [InlineData("{\"@t\":\"2026-12-19T10:00:00Z\",\"@mt\":\"a\"}\n{\"@t\":\"2026-12-19T10:00:01Z\",\"@mt\":\"b\"}", "json-logs")]
    public void Detects_the_new_kinds(string text, string tool) => Assert.Equal(tool, ContentDetector.Detect(text)[0].ToolId);

    [Fact]
    public void Every_new_tool_is_registered_with_a_view()
    {
        var ids = DevToolsHub.Toolbox.UI.ToolboxModules.All.Select(m => m.Id).ToList();
        foreach (var id in (string[])["json-yaml", "string-escaper", "url-parser", "fake-data", "sql-to-csharp", "json-logs"])
        {
            Assert.Contains(id, ids);
        }

        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Json_yaml_follows_the_input()
    {
        var vm = new DevToolsHub.Toolbox.UI.ViewModels.JsonYamlViewModel(TestHost.Memory());
        vm.Input = "{\"a\": [1, 2]}";
        Assert.Equal("YAML", vm.OutputLabel);
        Assert.Equal("a:\n  - 1\n  - 2\n", vm.Output);
        vm.Input = "a:\n  - 1\n";
        Assert.Equal("JSON", vm.OutputLabel);
        Assert.Contains("\"a\"", vm.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_formatter_runs_jsonpath()
    {
        var vm = new DevToolsHub.Toolbox.UI.ViewModels.JsonFormatterViewModel(TestHost.Memory()) { Input = "{\"items\":[{\"id\":1},{\"id\":2}]}" };
        vm.Path = "$..id";
        Assert.Equal(2, vm.Hits.Count);
        Assert.Equal("2 matches", vm.PathSummary);
    }

    [Fact]
    public void Url_parameters_can_be_edited()
    {
        var vm = new DevToolsHub.Toolbox.UI.ViewModels.UrlParserViewModel(TestHost.Memory()) { Input = "https://bookstore.example/search?q=dune&page=1" };
        Assert.Equal(2, vm.Query.Count);
        vm.Query[1].Value = "2";
        Assert.Equal("https://bookstore.example/search?q=dune&page=2", vm.Rebuilt);
        vm.Query[0].RemoveCommand.Execute(null);
        Assert.Equal("https://bookstore.example/search?page=2", vm.Rebuilt);
    }

    [Fact]
    public void Logs_filter_by_level()
    {
        var vm = new DevToolsHub.Toolbox.UI.ViewModels.JsonLogsViewModel(TestHost.Memory());
        vm.ReceiveText("{\"@t\":\"2026-12-19T10:00:00Z\",\"@m\":\"a\"}\n{\"@t\":\"2026-12-19T10:00:01Z\",\"@m\":\"b\",\"@l\":\"Error\"}");
        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal(2, vm.VisibleLevels.Count);
        vm.VisibleLevels.Single(l => l.Level == LogLevel.Information).IsChecked = false;
        Assert.Equal("b", Assert.Single(vm.Entries).Message);
    }

    [Fact]
    public void Fake_data_follows_the_ticked_columns()
    {
        var vm = new DevToolsHub.Toolbox.UI.ViewModels.FakeDataViewModel(TestHost.Memory());
        var rows = JsonNode.Parse(vm.DataText)!.AsArray();
        Assert.Equal(10, rows.Count);
        Assert.Equal(["Id", "Name", "Email", "City"], rows[0]!.AsObject().Select(p => p.Key));
        vm.Fields.Single(f => f.Field == FakeField.City).IsChecked = false;
        vm.Format = "CSV";
        Assert.StartsWith("Id,Name,Email", vm.DataText, StringComparison.Ordinal);
    }
}
