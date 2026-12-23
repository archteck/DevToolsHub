using DevToolsHub.Abstractions;
using DevToolsHub.Controls;
using DevToolsHub.Controls.Syntax;
using DevToolsHub.Packages.Core.Models;
using DevToolsHub.Packages.Core.Services;
using DevToolsHub.Secrets.UI.ViewModels;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

/// <summary>1.38: what changes in a file, in the colours of the file, in every tool that writes one.</summary>
public sealed class HubV138Tests
{
    [Theory]
    [InlineData("src/Bookstore.Api/Program.cs", SyntaxLanguage.CSharp)]
    [InlineData(@"C:\code\Bookstore.Api.csproj", SyntaxLanguage.Xml)]
    [InlineData("Directory.Packages.props", SyntaxLanguage.Xml)]
    [InlineData("Web.config", SyntaxLanguage.Xml)]
    [InlineData("launchSettings.json", SyntaxLanguage.Json)]
    [InlineData(".github/dependabot.yml", SyntaxLanguage.Yaml)]
    [InlineData(".editorconfig", SyntaxLanguage.Ini)]
    [InlineData(".env.local", SyntaxLanguage.Ini)]
    [InlineData(".gitignore", SyntaxLanguage.Ignore)]
    [InlineData("api.http", SyntaxLanguage.Http)]
    [InlineData("README.md", SyntaxLanguage.None)]
    [InlineData(null, SyntaxLanguage.None)]
    public void The_name_of_a_file_says_its_colours(string? path, SyntaxLanguage expected) =>
        Assert.Equal(expected, SyntaxLanguages.OfFile(path));

    [Theory]
    [InlineData("  { \"a\": 1 }", SyntaxLanguage.Json)]
    [InlineData("<Project />", SyntaxLanguage.Xml)]
    [InlineData("SELECT Id\nFROM Books", SyntaxLanguage.Sql)]
    [InlineData("update Books set Price = 1", SyntaxLanguage.Sql)]
    [InlineData("public decimal Price()\n{\n    return 1;\n}", SyntaxLanguage.CSharp)]
    [InlineData("Update the books when you can.", SyntaxLanguage.None)]
    [InlineData("return the book\nand another line", SyntaxLanguage.None)]
    [InlineData("", SyntaxLanguage.None)]
    public void Pasted_text_is_coloured_by_what_it_looks_like(string text, SyntaxLanguage expected) =>
        Assert.Equal(expected, SyntaxLanguages.Of(null, text));

    [Fact]
    public void Editorconfig_has_colours()
    {
        const string text = "# all\n[*.cs]\nindent_size = 4\ncsharp_style_var_elsewhere = false:warning\r\nroot=true\n";
        Assert.Equal(
        [
            ("# all", SyntaxKind.Comment), ("[*.cs]", SyntaxKind.Separator),
            ("indent_size", SyntaxKind.PropertyName), ("=", SyntaxKind.Punctuation), ("4", SyntaxKind.Number),
            ("csharp_style_var_elsewhere", SyntaxKind.PropertyName), ("=", SyntaxKind.Punctuation), ("false", SyntaxKind.Keyword), (":warning", SyntaxKind.Directive),
            ("root", SyntaxKind.PropertyName), ("=", SyntaxKind.Punctuation), ("true", SyntaxKind.Keyword),
        ], Colours(text, SyntaxLanguage.Ini));
    }

    [Fact]
    public void Gitignore_has_colours()
    {
        Assert.Equal(
        [
            ("# build", SyntaxKind.Comment), ("[Bb]", SyntaxKind.Number), ("/", SyntaxKind.Punctuation),
            ("!", SyntaxKind.Directive), ("*", SyntaxKind.Keyword),
        ], Colours("# build\n[Bb]in/\n\n!*.keep\n", SyntaxLanguage.Ignore));
    }

    [Fact]
    public void Each_side_of_a_diff_keeps_the_colours_of_its_own_text()
    {
        var lines = TextDiff.Compare("/* one\n   two */\nint a = 1;", "/* one\n   three */\nint a = 1;").Lines;
        var rows = DiffView.RowsOf(lines, SyntaxLanguage.CSharp);
        Assert.Equal(lines, rows.Select(r => r.Line));

        // The second line of the comment is one only with the first, on both sides.
        Assert.All(rows.Where(r => r.Line.Text.Contains("*/", StringComparison.Ordinal)),
            r => Assert.Equal(new SyntaxSpan(0, r.Line.Text.Length, SyntaxKind.Comment), Assert.Single(r.Spans)));
        Assert.Contains(rows[^1].Spans, s => s is { Start: 0, Length: 3, Kind: SyntaxKind.Keyword });
        Assert.All(DiffView.RowsOf(lines, SyntaxLanguage.None), r => Assert.Empty(r.Spans));
    }

    [Fact]
    public void A_changed_word_and_its_colour_cut_the_line_without_losing_a_character()
    {
        var lines = TextDiff.Compare("""<Package Version="12.0.1" />""", """<Package Version="13.0.1" />""").Lines;
        foreach (var row in DiffView.RowsOf(lines, SyntaxLanguage.Xml))
        {
            var pieces = DiffTextBlock.Pieces(row).ToList();
            Assert.Equal(row.Line.Text, string.Concat(pieces.Select(p => row.Line.Text.Substring(p.Start, p.Length))));
            var changed = Assert.Single(pieces, p => p.Changed);
            Assert.Equal(SyntaxKind.StringLiteral, changed.Kind);
            Assert.Equal(row.Line.Kind == DiffKind.Removed ? "12" : "13", row.Line.Text.Substring(changed.Start, changed.Length));
        }
    }

    [Fact]
    public void Line_endings_are_not_changes()
    {
        Assert.Empty(FileDiff.Changes("a\r\nb\r\n", "a\nb").Lines);
        Assert.Empty(FileDiff.Changes(null, string.Empty).Lines);
        var (lines, added, removed) = FileDiff.Changes(null, "a\nb\n");
        Assert.Equal((2, 0), (added, removed));
        Assert.All(lines, l => Assert.Equal(DiffKind.Added, l.Kind));
    }

    [Fact]
    public void Package_updates_can_be_seen_before_they_are_written()
    {
        var path = Path.GetTempFileName();
        try
        {
            const string before = """<PackageReference Include="Books" Version="1.0.0" />""";
            File.WriteAllText(path, before);
            var edit = new VersionEdit(new VersionLocation(path, before.IndexOf("1.0.0", StringComparison.Ordinal), "1.0.0", 1), "2.0.0-rc.1");
            var change = Assert.Single(VersionEditor.Preview([edit]));
            Assert.Equal((path, before, before.Replace("1.0.0", "2.0.0-rc.1", StringComparison.Ordinal)), (change.Path, change.Before, change.After));
            Assert.Equal(before, File.ReadAllText(path));
            VersionEditor.Apply([edit]);
            Assert.Equal(change.After, File.ReadAllText(path));
            Assert.Throws<FileChangedOnDiskException>(() => VersionEditor.Preview([edit]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Secrets_that_change_show_without_their_values()
    {
        KeyValuePair<string, string>[] before = [new("Mail:Key", "abc"), new("Db", "same")];
        KeyValuePair<string, string>[] after = [new("Mail:Key", "xyz"), new("Db", "same"), new("New", "1")];
        var hidden = SecretsViewModel.ChangesText(after, before, "a new value", showValues: false);
        Assert.Equal("\"Db\": \"●●●●●●\"\n\"Mail:Key\": \"●●●●●● (a new value)\"\n\"New\": \"●●●●●●\"", hidden);
        Assert.Contains("\"Mail:Key\": \"xyz\"", SecretsViewModel.ChangesText(after, before, "a new value", showValues: true), StringComparison.Ordinal);
        var (_, added, removed) = FileDiff.Changes(SecretsViewModel.ChangesText(before, after, "the old value", false), hidden);
        Assert.Equal((2, 1), (added, removed));
    }

    [Fact]
    public void The_week_map_of_a_cron_counts_the_runs_of_each_hour()
    {
        var cron = CronExpression.Parse("*/15 8-9 * * MON-FRI").Cron!;
        var monday = new DateTime(2026, 12, 21);
        Assert.Equal((8, 4, 4, 0), (cron.RunsByHour(monday).Sum(), cron.RunsByHour(monday)[8], cron.RunsByHour(monday)[9], cron.RunsByHour(monday)[10]));
        Assert.All(cron.RunsByHour(monday.AddDays(-1)), runs => Assert.Equal(0, runs));

        var vm = new CronViewModel(TestHost.Memory()) { Expression = "0 8 * * *" };
        Assert.Equal(7, vm.Week.Count);
        Assert.All(vm.Week, d => Assert.Equal(8, d.Hours.ToList().FindIndex(h => h.Strength > 0)));
        Assert.Equal(("08:00", 10), (vm.NextRuns[0].Time, vm.NextRuns.Count));
        vm.Expression = "nonsense";
        Assert.False(vm.HasRuns);
        Assert.Empty(vm.Week);
    }

    [Theory]
    [InlineData("0x7FFF", 15, "0xFFFF")]
    [InlineData("255", 0, "254")]
    [InlineData("0b1010", 0, "0b1011")]
    [InlineData("0o17", 3, "0o7")]
    [InlineData("-1", 0, "-2")]
    [InlineData("-1", 31, "2147483647")]
    [InlineData("4294967296", 0, "4294967297")]
    public void A_click_on_a_bit_writes_the_number_in_its_own_base(string typed, int bit, string expected)
    {
        var vm = new NumberBaseViewModel(TestHost.Memory()) { Input = typed };
        vm.ToggleBitCommand.Execute(vm.Bytes.SelectMany(b => b.Bits).Single(b => b.Index == bit));
        Assert.Equal(expected, vm.Input);
        Assert.False(vm.HasError);
    }

    [Fact]
    public void Numbers_too_big_for_64_bits_have_no_bit_map()
    {
        var vm = new NumberBaseViewModel(TestHost.Memory()) { Input = "18446744073709551615" };
        Assert.Equal(8, vm.Bytes.Count);
        vm.Input += "0";
        Assert.False(vm.HasBits);
        Assert.False(vm.HasError);
    }

    [Theory]
    [InlineData(-1, "1 second ago")]
    [InlineData(-90, "1 minute ago")]
    [InlineData(7200, "in 2 hours")]
    [InlineData(86400, "in 1 day")]
    [InlineData(-86400 * 368, "1 year ago")]
    [InlineData(-86400 * 730, "2 years ago")]
    public void Relative_times_read_well(int seconds, string expected) =>
        Assert.Equal(expected, Timestamps.Relative(TimeSpan.FromSeconds(seconds)));

    private static IEnumerable<(string, SyntaxKind)> Colours(string text, SyntaxLanguage language) =>
        SyntaxHighlighter.Highlight(text, language).Select(s => (text.Substring(s.Start, s.Length), s.Kind));
}
