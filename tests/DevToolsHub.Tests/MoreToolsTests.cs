using DevToolsHub.Abstractions;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

public class SettingsFlattenerTests
{
    private const string Base = """
        {
          // comments are fine
          "ConnectionStrings": { "Default": "Server=db;Database=Books" },
          "Logging": { "LogLevel": { "Default": "Information", "Microsoft.AspNetCore": "Warning" } },
          "Bookstore": {
            "Enabled": true,
            "PageSize": 25,
            "Price": 9.5,
            "Origins": [ "https://a.example", "https://b.example" ],
            "Feeds": [ { "Name": "main", "Url": "https://feed" } ],
            "Empty": {},
            "Nothing": null
          }
        }
        """;

    [Fact]
    public void Flattens_like_dotnet_configuration()
    {
        var result = SettingsFlattener.Flatten(Base);
        Assert.True(result.Success);
        var map = result.Entries.ToDictionary(e => e.Key, e => e.Value);
        Assert.Equal("Server=db;Database=Books", map["ConnectionStrings:Default"]);
        Assert.Equal("Warning", map["Logging:LogLevel:Microsoft.AspNetCore"]);
        Assert.Equal("true", map["Bookstore:Enabled"]);
        Assert.Equal("25", map["Bookstore:PageSize"]);
        Assert.Equal("9.5", map["Bookstore:Price"]);
        Assert.Equal("https://b.example", map["Bookstore:Origins:1"]);
        Assert.Equal("https://feed", map["Bookstore:Feeds:0:Url"]);
        Assert.Equal(string.Empty, map["Bookstore:Empty"]);
        Assert.Equal(string.Empty, map["Bookstore:Nothing"]);
        Assert.Equal("ConnectionStrings:Default", result.Entries[0].Key);
    }

    [Fact]
    public void Environment_file_overrides_ignoring_case()
    {
        var result = SettingsFlattener.Merge([Base, """{ "connectionstrings": { "default": "Server=prod" }, "Bookstore": { "Origins": [ "https://prod" ] }, "New": "x" }"""]);
        var map = result.Entries.ToDictionary(e => e.Key, e => e.Value);
        Assert.Equal("Server=prod", map["ConnectionStrings:Default"]);
        Assert.Equal("https://prod", map["Bookstore:Origins:0"]);
        Assert.Equal("https://b.example", map["Bookstore:Origins:1"]);
        Assert.Equal("x", map["New"]);
        Assert.Equal(2, result.Overridden);
    }

    [Fact]
    public void Formats_for_azure_env_and_key_value()
    {
        var entries = SettingsFlattener.Filter(SettingsFlattener.Flatten(Base).Entries, "connectionstrings__");
        Assert.Single(entries);
        Assert.Equal("ConnectionStrings__Default=Server=db;Database=Books" + Environment.NewLine,
            SettingsFlattener.Format(entries, SettingsKeyStyle.DoubleUnderscore, SettingsOutputFormat.KeyValue));
        var azure = SettingsFlattener.Format(entries, SettingsKeyStyle.Colon, SettingsOutputFormat.AzureAppService, slotSetting: true);
        Assert.Contains("\"name\": \"ConnectionStrings:Default\"", azure, StringComparison.Ordinal);
        Assert.Contains("\"slotSetting\": true", azure, StringComparison.Ordinal);
        Assert.Equal("ConnectionStrings__Default=\"Server=db;Database=Books\"" + Environment.NewLine,
            SettingsFlattener.Format(entries, SettingsKeyStyle.Colon, SettingsOutputFormat.DotEnv));
    }

    [Fact]
    public void Back_to_json_from_any_format()
    {
        const string flat = """
            # comment
            ConnectionStrings__Default="Server=db"
            Bookstore:Origins:0=https://a
            Bookstore:Origins:1=https://b
            Bookstore:PageSize=25
            Bookstore:Enabled=true
            Bookstore:Code=007
            """;
        var json = SettingsFlattener.Unflatten(flat).Text;
        var back = SettingsFlattener.Flatten(json).Entries.ToDictionary(e => e.Key, e => e.Value);
        Assert.Equal("Server=db", back["ConnectionStrings:Default"]);
        Assert.Equal("https://b", back["Bookstore:Origins:1"]);
        Assert.Contains("\"PageSize\": 25", json, StringComparison.Ordinal);
        Assert.Contains("\"Enabled\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"Code\": \"007\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Origins\": [", json, StringComparison.Ordinal);

        var azure = SettingsFlattener.Format(SettingsFlattener.Flatten(Base).Entries, SettingsKeyStyle.DoubleUnderscore, SettingsOutputFormat.AzureAppService);
        var roundTrip = SettingsFlattener.Flatten(SettingsFlattener.Unflatten(azure, typedValues: false).Text).Entries;
        Assert.Equal(SettingsFlattener.Flatten(Base).Entries.Select(e => e.Key), roundTrip.Select(e => e.Key));
    }

    [Fact]
    public void Errors_are_explained()
    {
        Assert.Contains("JSON object", SettingsFlattener.Flatten("[1]").Error, StringComparison.Ordinal);
        Assert.StartsWith("line 1", SettingsFlattener.Flatten("{ \"a\": }").Error, StringComparison.Ordinal);
        Assert.False(SettingsFlattener.Unflatten("just words").Success);
    }

    [Fact]
    public void View_model_switches_style_and_format()
    {
        var vm = new AppSettingsViewModel(TestHost.Memory()) { BaseJson = Base, Filter = "ConnectionStrings" };
        Assert.Equal("ConnectionStrings:Default=Server=db;Database=Books" + Environment.NewLine, vm.Output);
        vm.KeyStyle = SettingsKeyStyle.DoubleUnderscore;
        Assert.StartsWith("ConnectionStrings__Default=", vm.Output, StringComparison.Ordinal);
        vm.SelectedFormat = vm.Formats.Single(f => f.Format == SettingsOutputFormat.AzureAppService);
        Assert.Contains("\"name\": \"ConnectionStrings__Default\"", vm.Output, StringComparison.Ordinal);
    }
}

public class CopyCycleTests
{
    private static readonly SettingEntry[] s_items = [new("A", "1"), new("B", "2")];

    [Fact]
    public void Walks_key_value_key_value_and_back()
    {
        var cycle = new CopyCycle(s_items);
        Assert.Equal(new CopyStep(0, CopyPart.Key, "A"), cycle.Upcoming);
        Assert.Equal("A", cycle.Next()!.Text);
        Assert.Equal("1", cycle.Next()!.Text);
        Assert.Equal("B", cycle.Next()!.Text);
        Assert.Equal("2", cycle.Next()!.Text);
        Assert.True(cycle.IsDone);
        Assert.Null(cycle.Next());
        Assert.Equal("B", cycle.Previous()!.Text);
        Assert.Equal("1", cycle.Previous()!.Text);
        Assert.Equal("A", cycle.Previous()!.Text);
        Assert.Equal("A", cycle.Previous()!.Text);
    }

    [Fact]
    public void Jumps_to_a_row()
    {
        var cycle = new CopyCycle(s_items);
        Assert.Equal("2", cycle.MoveTo(1, CopyPart.Value)!.Text);
        Assert.Null(cycle.Upcoming);
        Assert.Null(cycle.MoveTo(5, CopyPart.Key));
        Assert.Null(new CopyCycle([]).Previous());
    }

    [Fact]
    public void View_model_copies_one_by_one_with_the_shortcuts()
    {
        var host = TestHost.Memory();
        var vm = new AppSettingsViewModel(host)
        {
            BaseJson = """{ "Bookstore": { "PageSize": 20, "Name": "Books" } }""",
            KeyStyle = SettingsKeyStyle.Dot,
        };
        vm.CopyMode = true;
        Assert.True(vm.ShowGrid);
        var shortcuts = (TestHost.FakeShortcuts)host.Shortcuts;
        var clipboard = (TestHost.MemoryClipboard)host.Clipboard;
        shortcuts.Run(AppSettingsViewModel.NextCommandName);
        Assert.Equal("Bookstore.PageSize", clipboard.Text);
        Assert.True(vm.Rows[0].IsValueNext);
        shortcuts.Run(AppSettingsViewModel.NextCommandName);
        Assert.Equal("20", clipboard.Text);
        Assert.True(vm.Rows[1].IsKeyNext);
        Assert.Contains("key of Bookstore.Name", vm.CycleStatus, StringComparison.Ordinal);
        shortcuts.Run(AppSettingsViewModel.BackCommandName);
        Assert.Equal("Bookstore.PageSize", clipboard.Text);
        vm.CopyMode = false;
        Assert.Empty(shortcuts.Commands);
    }

    [Fact]
    public void Dotted_keys_warn_about_names_with_dots()
    {
        var vm = new AppSettingsViewModel(TestHost.Memory())
        {
            BaseJson = """{ "Logging": { "LogLevel": { "Default": "Information", "Microsoft.AspNetCore": "Warning" } } }""",
        };
        Assert.Null(vm.DotWarning);
        vm.KeyStyle = SettingsKeyStyle.Dot;
        Assert.NotNull(vm.DotWarning);
        Assert.Equal("Logging.LogLevel.Default", vm.Rows[0].Key);
        Assert.True(vm.Rows[1].DotInName);
        vm.Filter = "loglevel.default";
        Assert.Single(vm.Rows);
    }
}

public class RegexTesterTests
{
    [Fact]
    public void Matches_with_named_groups_and_replace()
    {
        var run = RegexTester.Run(@"(?<user>\w+)@(?<domain>[\w.]+)", "ana@books.example, rui@shop.example", new RegexFlags(), "${user} at ${domain}");
        Assert.Equal(2, run.Matches.Count);
        Assert.Equal("rui", run.Matches[1].Groups.Single(g => g.Name == "user").Value);
        Assert.Equal("ana at books.example, rui at shop.example", run.Replaced);
    }

    [Fact]
    public void Bad_patterns_and_runaway_backtracking_are_reported()
    {
        Assert.NotNull(RegexTester.Run("(", "x", new RegexFlags()).Error);
        var run = RegexTester.Run("(a+)+$", new string('a', 40) + "!", new RegexFlags());
        Assert.True(run.TimedOut);
    }

    [Fact]
    public void View_model_splits_highlights()
    {
        var vm = new RegexViewModel(TestHost.Memory()) { Input = "a1b22", Pattern = @"\d+" };
        Assert.Equal(["a", "1", "b", "22"], vm.Segments.Select(s => s.Text));
        Assert.Equal("2 matches", vm.Summary);
        Assert.Equal("@\"\\d+\"", vm.CSharpLiteral);
    }
}

public class TextDiffTests
{
    [Fact]
    public void Finds_added_and_removed_lines()
    {
        var result = TextDiff.Compare("a\nb\nc\nd", "a\nc\nd\ne");
        Assert.Equal(1, result.Removed);
        Assert.Equal(1, result.Added);
        Assert.Equal(["a", "b", "c", "d", "e"], result.Lines.Select(l => l.Text));
        Assert.Equal(DiffKind.Removed, result.Lines[1].Kind);
        Assert.Equal(DiffKind.Added, result.Lines[4].Kind);
        Assert.Equal(4, result.Lines[4].NewNumber);
    }

    [Fact]
    public void Options_ignore_case_and_spaces()
    {
        Assert.True(TextDiff.Compare("Hello  World", "hello world", new DiffOptions(IgnoreCase: true, IgnoreWhitespace: true)).Identical);
        Assert.False(TextDiff.Compare("Hello", "hello").Identical);
    }

    [Fact]
    public void Random_edits_give_a_consistent_script()
    {
        var rng = new Random(7);
        for (var run = 0; run < 50; run++)
        {
            var a = Enumerable.Range(0, rng.Next(0, 30)).Select(_ => rng.Next(0, 5).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var b = Enumerable.Range(0, rng.Next(0, 30)).Select(_ => rng.Next(0, 5).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var result = TextDiff.Compare(string.Join('\n', a), string.Join('\n', b));
            Assert.Equal(a, result.Lines.Where(l => l.Kind != DiffKind.Added).Select(l => l.Text));
            Assert.Equal(b, result.Lines.Where(l => l.Kind != DiffKind.Removed).Select(l => l.Text));
        }
    }
}

public class JsonToCSharpTests
{
    [Fact]
    public void Writes_classes_with_types_and_names()
    {
        const string json = """
            { "id": 1, "title": "Dune", "price": 9.5, "published": "1965-08-01", "isbn_13": "978", "author": { "name": "Frank" },
              "tags": ["sf"], "reviews": [ { "stars": 5, "text": "great" }, { "stars": 4 } ], "ref": "3f2504e0-4f89-11d3-9a0c-0305e82c3301" }
            """;
        var code = JsonToCSharp.Generate(json, new JsonToCSharpOptions("Book", "Bookstore")).Text;
        Assert.Contains("namespace Bookstore;", code, StringComparison.Ordinal);
        Assert.Contains("public sealed class Book", code, StringComparison.Ordinal);
        Assert.Contains("public int Id { get; set; }", code, StringComparison.Ordinal);
        Assert.Contains("public double Price { get; set; }", code, StringComparison.Ordinal);
        Assert.Contains("public DateOnly Published { get; set; }", code, StringComparison.Ordinal);
        Assert.Contains("[JsonPropertyName(\"isbn_13\")]", code, StringComparison.Ordinal);
        Assert.Contains("public Author Author { get; set; } = new();", code, StringComparison.Ordinal);
        Assert.Contains("public List<string> Tags { get; set; } = [];", code, StringComparison.Ordinal);
        Assert.Contains("public List<Review> Reviews { get; set; } = [];", code, StringComparison.Ordinal);
        Assert.Contains("public string? Text { get; set; }", code, StringComparison.Ordinal);
        Assert.Contains("public Guid Ref { get; set; }", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Records_and_errors()
    {
        Assert.Contains("public sealed record Root", JsonToCSharp.Generate("""{"a":1}""", new JsonToCSharpOptions(Records: true)).Text, StringComparison.Ordinal);
        Assert.False(JsonToCSharp.Generate("42").Success);
        Assert.False(JsonToCSharp.Generate("{").Success);
    }
}

public class CronTests
{
    [Theory]
    [InlineData("0 8 * * 1-5", "At 08:00, Monday through Friday")]
    [InlineData("*/15 * * * *", "Every 15 minutes")]
    [InlineData("0 9,18 * * MON-FRI", "At 09:00, 18:00, Monday through Friday")]
    [InlineData("30 2 1 * *", "At 02:30, on day 1 of the month")]
    [InlineData("@monthly", "At 00:00, on day 1 of the month")]
    [InlineData("0 0 12 * JAN,JUL *", "At 12:00, in January and July")]
    public void Describes(string expression, string expected)
    {
        var (cron, error) = CronExpression.Parse(expression);
        Assert.Null(error);
        Assert.Equal(expected, cron!.Describe());
    }

    [Fact]
    public void Next_runs()
    {
        var (cron, _) = CronExpression.Parse("0 8 * * 1-5");
        var from = new DateTime(2026, 12, 18, 9, 0, 0); // a Friday, after 08:00
        Assert.Equal([new DateTime(2026, 12, 21, 8, 0, 0), new DateTime(2026, 12, 22, 8, 0, 0)], cron!.Next(from, 2));

        var (seconds, _) = CronExpression.Parse("*/20 * * * * *");
        Assert.Equal(new DateTime(2026, 12, 18, 9, 0, 20), seconds!.Next(from, 1)[0]);
    }

    [Theory]
    [InlineData("* * *")]
    [InlineData("60 * * * *")]
    [InlineData("0 5-1 * * *")]
    [InlineData("0 0 * FOO *")]
    public void Rejects_bad_expressions(string expression) => Assert.NotNull(CronExpression.Parse(expression).Error);
}

public class CertificateTests
{
    private static System.Security.Cryptography.X509Certificates.X509Certificate2 Make(int days)
    {
        using var key = System.Security.Cryptography.ECDsa.Create();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=bookstore.example", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddDnsName("bookstore.example");
        san.AddDnsName("www.bookstore.example");
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(days));
    }

    [Fact]
    public void Reads_pem_and_der()
    {
        using var cert = Make(90);
        var pem = System.Security.Cryptography.PemEncoding.WriteString("CERTIFICATE", cert.RawData);
        var fromPem = CertificateReader.ReadPem(pem + "\n" + pem);
        Assert.Equal(2, fromPem.Certificates.Count);
        var info = CertificateReader.Read(cert.RawData).Certificates.Single();
        Assert.Equal("bookstore.example", info.CommonName);
        Assert.True(info.IsSelfSigned);
        Assert.Contains(info.Fields, f => f.Label == "Alternative names" && f.Value == "bookstore.example, www.bookstore.example");
        Assert.Contains(info.Fields, f => f.Label == "Public key" && f.Value.StartsWith("ECDSA", StringComparison.Ordinal));
    }

    [Fact]
    public void Pfx_asks_for_its_password()
    {
        using var cert = Make(10);
        var pfx = cert.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, "secret");
        Assert.True(CertificateReader.Read(pfx).NeedsPassword);
        var info = CertificateReader.Read(pfx, "secret").Certificates.Single();
        Assert.True(info.HasPrivateKey);
        Assert.Equal("warn", new CertificateCard(info, DateTime.Now).StatusKind);
    }

    [Fact]
    public void Junk_is_reported() => Assert.NotNull(CertificateReader.Read([1, 2, 3]).Error);
}

public class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Right", 0x3u, 0x27u)]
    [InlineData("ctrl + shift + F9", 0x6u, 0x78u)]
    [InlineData("Win+Alt+K", 0x9u, (uint)'K')]
    [InlineData("Ctrl+Alt+PageDown", 0x3u, 0x22u)]
    public void Reads_gestures(string gesture, uint modifiers, uint key)
    {
        Assert.True(DevToolsHub.Services.HotkeyGesture.TryParse(gesture, out var m, out var k));
        Assert.Equal(modifiers, m);
        Assert.Equal(key, k);
    }

    [Theory]
    [InlineData("Right")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Nope")]
    [InlineData("Ctrl+A+B")]
    public void Rejects_bad_gestures(string gesture) =>
        Assert.False(DevToolsHub.Services.HotkeyGesture.TryParse(gesture, out _, out _));
}
