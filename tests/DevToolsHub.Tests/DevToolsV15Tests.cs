using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

public class ContentDetectorTests
{
    private static string Best(string text) => ContentDetector.Detect(text)[0].ToolId;

    [Theory]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c2lnbmF0dXJl", "jwt")]
    [InlineData("Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c2lnbmF0dXJl", "jwt")]
    [InlineData("-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----", "certificates")]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301", "guids")]
    [InlineData("{3F2504E0-4F89-11D3-9A0C-0305E82C3301}", "guids")]
    [InlineData("Server=db.bookstore.example;Database=Books;User Id=app;Password=x;", "sql-connection-string")]
    [InlineData("Data Source=.;Initial Catalog=Books;Integrated Security=True", "sql-connection-string")]
    [InlineData("""{ "Logging": { "LogLevel": { "Default": "Warning" } }, "AllowedHosts": "*" }""", "appsettings")]
    [InlineData("""{ "Bookstore": { "PageSize": 20 }, "Payments": { "Url": "https://pay.example" } }""", "appsettings")]
    [InlineData("""[{ "id": 1, "title": "Dune" }]""", "json-formatter")]
    [InlineData("""{ "id": 1, "title": "Dune", "tags": ["a"] }""", "json-formatter")]
    [InlineData("""<configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform"><appSettings /></configuration>""", "web-config-transform")]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup /></Project>""", "xml")]
    [InlineData("SELECT * FROM Books WHERE Id = 1", "sql-formatter")]
    [InlineData("info: Microsoft.EntityFrameworkCore.Database.Command[20101]\n      Executed DbCommand (3ms) [Parameters=[@p0='1'], CommandType='Text', CommandTimeout='30']\n      SELECT 1", "sql-formatter")]
    [InlineData("exec sp_executesql N'SELECT 1 WHERE @a = 1',N'@a int',@a=1", "sql-formatter")]
    [InlineData("0 */5 * * *", "cron")]
    [InlineData("0 30 9 * * MON-FRI", "cron")]
    [InlineData("1734430000", "timestamps")]
    [InlineData("1734430000123", "timestamps")]
    [InlineData("2026-12-17T10:30:00Z", "timestamps")]
    [InlineData("0xFF", "number-base")]
    [InlineData("42", "number-base")]
    [InlineData("SGVsbG8sIGJvb2tzdG9yZSE=", "text-encoder")]
    [InlineData("H4sIAAAAAAAAA/NIzcnJBwCCidH3BQAAAA==", "compression")]
    [InlineData("data:image/png;base64,iVBORw0KGgo=", "base64-file")]
    [InlineData("https%3A%2F%2Fbookstore.example%2F%3Fq%3Ddune", "text-encoder")]
    [InlineData("Bookstore:PageSize=20\nBookstore:Currency=EUR\nLogging__LogLevel__Default=Warning", "appsettings")]
    [InlineData("just some words", "text-tools")]
    public void Picks_the_right_tool(string text, string tool) => Assert.Equal(tool, Best(text));

    [Fact]
    public void Plain_words_are_not_base64() =>
        Assert.DoesNotContain(ContentDetector.Detect("Bookstoreinventory"), m => m.ToolId is "text-encoder" or "base64-file");

    [Fact]
    public void Json_also_offers_the_other_json_tools()
    {
        var tools = ContentDetector.Detect("""{ "Logging": { "LogLevel": { "Default": "Warning" } } }""").Select(m => m.ToolId).ToList();
        Assert.Equal(["appsettings", "json-formatter", "json-to-csharp", "json-yaml", "fake-data"], tools);
    }

    [Fact]
    public void Nothing_for_empty_text() => Assert.Empty(ContentDetector.Detect("   "));

    [Fact]
    public void Files_go_by_name_and_then_by_content()
    {
        var folder = Directory.CreateTempSubdirectory("devtoolshub-detect-").FullName;
        try
        {
            string Make(string name, string text)
            {
                var path = Path.Combine(folder, name);
                File.WriteAllText(path, text);
                return path;
            }

            Assert.Equal("appsettings", ContentDetector.ForFile(Make("appsettings.Production.json", "{}"))[0].ToolId);
            Assert.Equal("json-formatter", ContentDetector.ForFile(Make("books.json", "[]"))[0].ToolId);
            Assert.Equal("web-config-transform", ContentDetector.ForFile(Make("Web.Release.config", "<configuration />"))[0].ToolId);
            Assert.Equal("xml", ContentDetector.ForFile(Make("Bookstore.csproj", "<Project />"))[0].ToolId);
            Assert.Equal("assembly-info", ContentDetector.ForFile(Make("Bookstore.dll", "MZ"))[0].ToolId);
            Assert.Equal("certificates", ContentDetector.ForFile(Make("site.pfx", "x"))[0].ToolId);
            Assert.Equal("sql-formatter", ContentDetector.ForFile(Make("query.sql", "select 1"))[0].ToolId);
            Assert.Equal("sql-formatter", ContentDetector.ForFile(Make("ef.log", "Executed DbCommand (1ms)\nSELECT 1"))[0].ToolId);
            Assert.Equal("text-diff", ContentDetector.ForFile(Make("notes.txt", "one\ntwo"))[1].ToolId);
            File.WriteAllBytes(Path.Combine(folder, "blob.bin"), [1, 0, 2, 0]);
            Assert.Equal("hashes", ContentDetector.ForFile(Path.Combine(folder, "blob.bin"))[0].ToolId);

            // A pasted path opens the file's tool.
            Assert.Equal("xml", Best(Path.Combine(folder, "Bookstore.csproj")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}

public class SettingsComparerTests
{
    private const string Base = """
        {
          "ConnectionStrings": { "Books": "Server=.;Database=Books" },
          "Bookstore": { "PageSize": 20, "Currency": "EUR" },
          "Logging": { "LogLevel": { "Default": "Information" } }
        }
        """;

    private const string Production = """
        {
          "ConnectionStrings": { "books": "Server=sql.bookstore.example;Database=Books" },
          "Bookstore": { "PageSize": 20 },
          "Logging": { "LogLevel": { "Default": "Warning" } },
          "Payments": { "Url": "https://pay.bookstore.example" }
        }
        """;

    [Fact]
    public void Compares_key_by_key_ignoring_case()
    {
        var result = SettingsComparer.Compare(Base, Production);
        Assert.True(result.Success);
        Assert.Equal(2, result.Count(SettingDifferenceKind.Changed));
        Assert.Equal(1, result.Count(SettingDifferenceKind.Same));
        Assert.Equal(1, result.Count(SettingDifferenceKind.OnlyLeft));
        Assert.Equal(1, result.Count(SettingDifferenceKind.OnlyRight));
        var connection = result.Rows.Single(r => r.Key == "ConnectionStrings:Books");
        Assert.Equal("Server=sql.bookstore.example;Database=Books", connection.Right);
        Assert.Equal("Bookstore:Currency", result.Rows.Single(r => r.Kind == SettingDifferenceKind.OnlyLeft).Key);
        Assert.Equal("Payments:Url", result.Rows[^1].Key);
    }

    [Fact]
    public void Changes_are_only_what_the_environment_file_needs()
    {
        var result = SettingsComparer.Changes(Base, Production);
        Assert.Equal(["ConnectionStrings:Books", "Logging:LogLevel:Default", "Payments:Url"], result.Entries.Select(e => e.Key));
    }

    [Fact]
    public void Reports_which_side_is_broken()
    {
        Assert.StartsWith("Right file", SettingsComparer.Compare(Base, "{ oops").Error, StringComparison.Ordinal);
        Assert.StartsWith("Environment file", SettingsComparer.Changes(Base, "{ oops").Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("appsettings.Production.json", "Production", "appsettings.json")]
    [InlineData("/src/Api/appsettings.Development.json", "Development", "appsettings.json")]
    [InlineData("appsettings.json", null, null)]
    [InlineData("books.json", null, null)]
    public void Knows_environment_files(string file, string? environment, string? baseName)
    {
        Assert.Equal(environment, SettingsComparer.EnvironmentOf(file));
        Assert.Equal(baseName, SettingsComparer.BaseNameOf(file));
    }

    [Fact]
    public void Finds_the_environment_files_next_to_the_base()
    {
        var folder = Directory.CreateTempSubdirectory("devtoolshub-env-").FullName;
        try
        {
            foreach (var name in new[] { "appsettings.json", "appsettings.Production.json", "appsettings.Development.json", "other.Production.json", "appsettings.a.b.json" })
            {
                File.WriteAllText(Path.Combine(folder, name), "{}");
            }

            var found = SettingsComparer.EnvironmentFilesNextTo(Path.Combine(folder, "appsettings.json")).Select(Path.GetFileName);
            Assert.Equal(["appsettings.Development.json", "appsettings.Production.json"], found);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}

public class AppSettingsCompareTests
{
    [Fact]
    public void Only_changes_leaves_out_what_the_base_already_has()
    {
        var vm = new AppSettingsViewModel(TestHost.Memory())
        {
            BaseJson = """{ "A": { "B": "1", "C": "2" } }""",
            OverrideJson = """{ "A": { "B": "1", "C": "3" } }""",
            OnlyChanges = true,
        };
        Assert.Equal(["A:C"], vm.Entries.Select(e => e.Key));
        Assert.Contains("changes or adds", vm.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_starts_from_the_flatten_files_and_hides_the_same()
    {
        var vm = new AppSettingsViewModel(TestHost.Memory())
        {
            BaseJson = """{ "A": { "B": "1", "C": "2" } }""",
            OverrideJson = """{ "A": { "C": "3" }, "D": "x" }""",
            KeyStyle = SettingsKeyStyle.Dot,
        };
        vm.Page = 1;
        Assert.Equal(["A.B", "A.C", "D"], vm.CompareRows.Select(r => r.Key));
        Assert.Equal(["left only", "changed", "right only"], vm.CompareRows.Select(r => r.Status));
        vm.CompareShowSame = true;
        vm.SwapSidesCommand.Execute(null);
        Assert.Equal("left only", vm.CompareRows.Single(r => r.Key == "D").Status);
    }

    [Fact]
    public void Pasted_flat_settings_go_to_back_to_json()
    {
        var vm = new AppSettingsViewModel(TestHost.Memory());
        vm.ReceiveText("A:B=1\nA:C=2");
        Assert.Equal(2, vm.Page);
        Assert.Contains("\"B\": 1", vm.JsonOutput, StringComparison.Ordinal);
        vm.ReceiveText("""{ "X": "1" }""");
        Assert.Equal(0, vm.Page);
        Assert.Single(vm.Entries);
    }

    [Fact]
    public async Task Dropping_an_environment_file_opens_its_base_too()
    {
        var folder = Directory.CreateTempSubdirectory("devtoolshub-drop-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "appsettings.json"), """{ "A": "1", "B": "2" }""");
            File.WriteAllText(Path.Combine(folder, "appsettings.Staging.json"), """{ "A": "s" }""");
            File.WriteAllText(Path.Combine(folder, "appsettings.Production.json"), """{ "A": "p" }""");
            var vm = new AppSettingsViewModel(TestHost.Memory());
            await vm.OpenFilesAsync([Path.Combine(folder, "appsettings.Production.json")]);
            Assert.Equal("appsettings.json", vm.BaseFile);
            Assert.Equal("appsettings.Production.json", vm.OverrideFile);
            Assert.Equal(["appsettings.Production.json", "appsettings.Staging.json"], vm.EnvironmentFiles);
            Assert.Equal("p", vm.Entries.Single(e => e.Key == "A").Value);

            await vm.OpenFilesAsync([Path.Combine(folder, "appsettings.Staging.json"), Path.Combine(folder, "appsettings.Production.json")]);
            Assert.Equal(1, vm.Page);
            Assert.Equal("appsettings.Staging.json", vm.LeftFile);
            Assert.Equal("changed", vm.CompareRows.Single().Status);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}

public class WordDiffTests
{
    [Fact]
    public void Marks_the_words_that_changed()
    {
        var (before, after) = TextDiff.WordSegments(
            """    <add key="PageSize" value="20" />""",
            """    <add key="PageSize" value="50" />""");
        Assert.NotNull(before);
        Assert.Equal(["20"], before!.Where(s => s.Changed).Select(s => s.Text));
        Assert.Equal(["50"], after!.Where(s => s.Changed).Select(s => s.Text));
        Assert.Equal("""    <add key="PageSize" value="50" />""", string.Concat(after!.Select(s => s.Text)));
    }

    [Fact]
    public void Joins_neighbouring_changed_words()
    {
        var (_, after) = TextDiff.WordSegments("Server=localhost;Database=Books", "Server=sql stg box;Database=Books");
        Assert.Equal(["sql stg box"], after!.Where(s => s.Changed).Select(s => s.Text));
    }

    [Fact]
    public void Leaves_unrelated_lines_alone() =>
        Assert.Null(TextDiff.WordSegments("public class Book", "    return 42;").Before);

    [Fact]
    public void Pairs_removed_and_added_lines_in_a_diff()
    {
        var result = TextDiff.Compare("a\nPageSize = 20\nb", "a\nPageSize = 50\nb");
        Assert.All(result.Lines.Where(l => l.Kind != DiffKind.Same), l => Assert.NotNull(l.Segments));
        Assert.All(result.Lines.Where(l => l.Kind == DiffKind.Same), l => Assert.Null(l.Segments));
    }
}

public class WordDiffPairingTests
{
    [Fact]
    public void A_deleted_line_does_not_shift_the_pairs()
    {
        var result = TextDiff.Compare(
            "<add key=\"PageSize\" value=\"20\" />\n<add key=\"Currency\" value=\"EUR\" />\n<add key=\"CoverCdn\" value=\"https://localhost/covers\" />",
            "<add key=\"PageSize\" value=\"50\" />\n<add key=\"CoverCdn\" value=\"https://cdn.example/covers\" />");
        var currency = result.Lines.Single(l => l.Text.Contains("Currency", StringComparison.Ordinal));
        Assert.Null(currency.Segments);
        var cdn = result.Lines.Where(l => l.Text.Contains("CoverCdn", StringComparison.Ordinal)).ToList();
        Assert.All(cdn, l => Assert.NotNull(l.Segments));
    }
}

public class FilePreviewTests
{
    [Fact]
    public void Text_files_show_as_text_and_json_formatted()
    {
        var json = System.Text.Encoding.UTF8.GetBytes("{\"a\":1}");
        var preview = FilePreview.For(json, FileTypes.Detect(json));
        Assert.Contains("\"a\": 1", preview.Text, StringComparison.Ordinal);
        Assert.Null(FilePreview.For([1, 2, 0, 4], FileTypes.Binary).Text);
    }

    [Fact]
    public void Zip_files_list_their_files()
    {
        using var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("lib/net10.0/Bookstore.dll").Open()))
            {
                writer.Write("MZ fake");
            }

            zip.CreateEntry("readme.md");
        }

        var bytes = memory.ToArray();
        var preview = FilePreview.For(bytes, FileTypes.Detect(bytes));
        Assert.Equal(["lib/net10.0/Bookstore.dll", "readme.md"], preview.Entries!.Select(e => e.Name));
        Assert.Equal(7, preview.Entries![0].Size);
    }
}
