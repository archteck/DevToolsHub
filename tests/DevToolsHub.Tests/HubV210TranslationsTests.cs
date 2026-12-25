using System.Globalization;
using System.Text;
using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using TempDir = DevToolsHub.Tests.DotnetEnv.TempDir;

namespace DevToolsHub.Tests;

/// <summary>The .resx files of a project with their languages side by side.</summary>
public sealed class HubV210TranslationsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Resx(params (string Key, string Text)[] texts) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<root>\n  <!-- kept -->\n"
        + string.Concat(texts.Select(t => $"  <data name=\"{t.Key}\" xml:space=\"preserve\">\n    <value>{t.Text}</value>\n  </data>\n")) + "</root>\n";

    private void Write(string path, params (string Key, string Text)[] texts) => _temp.Write(path, Resx(texts));

    private ResxScan Scan() => ResxFiles.Scan(_temp.Root, Token);

    /// <summary>Key: a state for each file, in order.</summary>
    private static List<string> States(ResxSet set) =>
        [.. Translations.Compare(set).Select(r => $"{r.Key}: {string.Join(" ", r.Cells.Select(c => c.State))}")];

    // ------------------------------------------------------------ which files go together

    [Theory]
    [InlineData("Strings.resx", "Strings", null)]
    [InlineData("Strings.pt.resx", "Strings", "pt")]
    [InlineData("Strings.PT-pt.resx", "Strings", "pt-PT")]
    [InlineData("Strings.zh-Hans.resx", "Strings", "zh-Hans")]
    [InlineData("Views.Home.Index.fr.resx", "Views.Home.Index", "fr")]
    [InlineData("Index.cshtml.resx", "Index.cshtml", null)]
    [InlineData("Strings.Designer.resx", "Strings.Designer", null)]
    [InlineData("pt.resx", "pt", null)]
    public void The_language_is_the_last_part_of_the_name(string file, string name, string? language) =>
        Assert.Equal((name, language), ResxFiles.NameOf(file));

    [Theory]
    [InlineData("pt-BR", "pt")]
    [InlineData("pt", "pt")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-CN", "zh-Hans")]
    public void The_region_of_a_language_can_go_and_its_script_cannot(string language, string expected) =>
        Assert.Equal(expected, ResxFiles.BaseLanguage(language));

    [Fact]
    public void The_languages_of_a_file_are_together_and_a_file_in_one_language_is_only_counted()
    {
        _temp.Write("Web/Web.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("Web/Strings.resx", ("A", "a"));
        Write("Web/Strings.pt.resx", ("A", "á"));
        Write("Web/bin/Strings.fr.resx", ("A", "à"));
        _temp.Write("Api/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("Api/Errors.resx", ("A", "a"));

        var scan = Scan();

        var set = Assert.Single(scan.Sets);
        Assert.Equal([null, "pt"], set.Files.Select(f => f.Language));
        Assert.Equal(1, scan.Alone);
    }

    [Fact]
    public void A_file_without_a_language_that_the_project_has_lacks_every_text()
    {
        _temp.Write("Web/Web.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write("Web/A/Strings.resx", ("A", "a"));
        Write("Web/A/Strings.pt.resx", ("A", "á"));
        Write("Web/B/Errors.resx", ("B", "b"));
        Write("Web/B/Other.resx", ("C", "c"));
        Write("Web/B/Other.pt-BR.resx", ("C", "ç"));

        var sets = Scan().Sets.ToDictionary(s => s.Name);

        // Said for pt, and not again for pt-BR, which takes its texts from pt.
        Assert.Equal(["B: Translated Missing"], States(sets["Errors"]));
        Assert.EndsWith("Errors.pt.resx", sets["Errors"].PathOf("pt"), StringComparison.Ordinal);
        // Another region of the same language is there: that may be on purpose.
        Assert.Equal(["C: Translated Translated"], States(sets["Other"]));
    }

    // ------------------------------------------------------------ what a language lacks

    [Fact]
    public void Each_cell_says_what_is_wrong_with_it()
    {
        Write("Strings.resx", ("Same", "Menu"), ("Missing", "Text"), ("Empty", "Text"), ("Holes", "{0} of {1:N2}"), ("Order", "{0} of {1}"), ("Blank", ""), ("Escaped", "{{0}} {{{0}}}"));
        Write("Strings.pt.resx", ("Same", "Menu"), ("Empty", ""), ("Holes", "{0} de {2}"), ("Order", "{1}: {0}"), ("Escaped", "{0} {{1}}"), ("Extra", "Só aqui"));

        var set = Assert.Single(Scan().Sets);

        Assert.Equal(
        [
            "Same: Translated Same", "Missing: Translated Missing", "Empty: Translated Empty", "Holes: Translated Placeholders", "Order: Translated Translated",
            "Blank: Translated None", "Escaped: Translated Translated", "Extra: Missing Translated",
        ], States(set));
        Assert.Equal("lacks {1} and has {2} more", Translations.Compare(set)[3].Cells[1].Detail);
    }

    [Fact]
    public void A_region_takes_what_it_lacks_from_its_language()
    {
        Write("Strings.resx", ("A", "a"), ("B", "b"));
        Write("Strings.pt.resx", ("A", "á"));
        Write("Strings.pt-BR.resx", ("C", "ç"));

        var rows = Translations.Compare(Assert.Single(Scan().Sets));

        Assert.Equal((TranslationState.FromParent, "á", "pt"), (rows[0].Cells[2].State, rows[0].Cells[2].Value, rows[0].Cells[2].Detail));
        Assert.Equal((TranslationState.Missing, TranslationState.None, "pt"), (rows[1].Cells[1].State, rows[1].Cells[2].State, rows[1].Cells[2].Detail));
    }

    [Theory]
    [InlineData("Web.csproj", "<Project><PropertyGroup><NeutralLanguage>en-US</NeutralLanguage></PropertyGroup></Project>")]
    [InlineData("Properties/AssemblyInfo.cs", "using System.Resources;\n[assembly: NeutralResourcesLanguage(\"en\")]")]
    public void A_region_of_the_default_language_lacks_nothing(string file, string text)
    {
        _temp.Write("Web.csproj", "<Project />");
        _temp.Write(file, text);
        Write("Strings.resx", ("A", "Color"), ("B", "Book"));
        Write("Strings.en-GB.resx", ("A", "Colour"), ("B", "Book"));
        Write("Strings.fr.resx", ("A", "Couleur"));

        Assert.Equal(["A: Translated Translated Translated", "B: Translated Translated Missing"], States(Assert.Single(Scan().Sets)));
    }

    [Fact]
    public void Without_a_default_file_the_languages_are_compared_with_each_other()
    {
        // The way of ASP.NET Core: the key is the text.
        Write("Shared.en.resx", ("Hello {0}", "Hello {0}"), ("Bye", "Bye"));
        Write("Shared.pt.resx", ("Hello {0}", "Olá"));

        Assert.Equal(["Hello {0}: Translated Placeholders", "Bye: Translated Missing"], States(Assert.Single(Scan().Sets)));
    }

    [Fact]
    public void Only_texts_count_and_a_repeated_key_keeps_the_first()
    {
        var file = ResxFiles.ReadText("Form1.resx", null, """
            <root>
              <data name="$this.Text" xml:space="preserve"><value>Books</value><comment>The title</comment></data>
              <data name="$this.ClientSize" type="System.Drawing.Size, System.Drawing"><value>10, 10</value></data>
              <data name="&gt;&gt;$this.Name" xml:space="preserve"><value>Form1</value></data>
              <data name="Logo" type="System.Drawing.Bitmap" mimetype="application/x-microsoft.net.object.bytearray.base64"><value>AAAA</value></data>
              <data name="Typed" type="System.String, mscorlib"><value>x</value></data>
              <data name="$this.Text" xml:space="preserve"><value>Again</value></data>
              <metadata name="a.Locked" type="System.Boolean"><value>True</value></metadata>
              <data name="None" xml:space="preserve"><value /></data>
            </root>
            """);

        Assert.Equal([("$this.Text", "Books", "The title", 2), ("Typed", "x", null, 6), ("None", "", null, 9)], file.Texts.Select(t => (t.Key, t.Value, t.Comment, t.Line)));
        Assert.Equal(["$this.Text"], file.Repeated);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_said_and_its_texts_are_not_missing()
    {
        Write("Strings.resx", ("A", "a"));
        _temp.Write("Strings.pt.resx", "<root><data name=\"A\">");
        _temp.Write("Strings.fr.resx", "<Project />");

        var set = Assert.Single(Scan().Sets);

        Assert.Equal(["A: Translated Unknown Unknown"], States(set));
        Assert.All(set.Files.Skip(1), f => Assert.NotNull(f.Error));
    }

    // ------------------------------------------------------------ copy and paste

    private ResxSet Books()
    {
        Write("Strings.resx", ("A", "First"), ("B", "Second"), ("C", "=1+1"));
        Write("Strings.fr.resx", ("A", "Premier"));
        Write("Strings.pt.resx", ("A", "Primeiro"), ("B", ""));
        return Assert.Single(Scan().Sets);
    }

    [Fact]
    public void What_is_missing_goes_to_Excel_and_comes_back_translated()
    {
        var set = Books();

        var (text, count) = TranslationTable.CopyMissing(set, Translations.Compare(set), "pt", CultureInfo.InvariantCulture);

        Assert.Equal(2, count);
        Assert.Equal("Key\tDefault\tpt\r\nB\tSecond\t\r\nC\t'=1+1\t\r\n", text);
        var back = TranslationTable.Read(set, "pt", "Key\tDefault\tpt\r\nB\tSecond\t\"Segundo\nlivro\"\r\nC\t=1+1\t\r\nZ\tz\tz\r\n");
        Assert.Null(back.Error);
        Assert.Equal([KeyValuePair.Create("B", "Segundo\nlivro")], back.Texts);
        Assert.Equal(["Z"], back.Unknown);
    }

    [Theory]
    [InlineData("Key\tDefault\tfr\r\nB\tSecond\tDeuxième", "fr")]
    [InlineData("Key\tDefault\tpt\r\nB\tSecond\t", "no translation")]
    [InlineData("X\tDois", "None of the keys")]
    [InlineData("just a text", "two columns")]
    [InlineData("""{ "B": { "text": "Dois" } }""", "one object")]
    public void What_cannot_be_pasted_says_why(string text, string why) =>
        Assert.Contains(why, TranslationTable.Read(Books(), "pt", text).Error, StringComparison.Ordinal);

    [Theory]
    [InlineData("B\tDois")]
    [InlineData("B;Dois")]
    [InlineData("""{ "B": "Dois" }""")]
    [InlineData("Key\tDefault\tfr\tpt\r\nB\tSecond\t\tDois")]
    [InlineData("Key\tDefault\tpt\tfr\r\nB\tSecond\tDois\tDeux")]
    public void Translations_are_read_from_cells_and_from_JSON(string text) =>
        Assert.Equal([KeyValuePair.Create("B", "Dois")], TranslationTable.Read(Books(), "pt", text).Texts);

    [Fact]
    public void The_whole_table_can_be_copied_with_what_is_missing_empty() =>
        Assert.StartsWith("Key\tDefault\tfr\tpt\r\nA\tFirst\tPremier\tPrimeiro\r\nB\tSecond\t\t\r\n",
            TranslationTable.Copy(Books(), Translations.Compare(Books()), CultureInfo.InvariantCulture), StringComparison.Ordinal);

    // ------------------------------------------------------------ writing

    private static KeyValuePair<string, string>[] Texts(params (string Key, string Text)[] texts) => [.. texts.Select(t => KeyValuePair.Create(t.Key, t.Text))];

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Only_the_texts_written_change_in_the_file(string newLine)
    {
        var before = Resx(("A", "a"), ("B", "old &amp; <![CDATA[<b>]]>")).ReplaceLineEndings(newLine);

        var written = ResxWriter.Write(before, Texts(("B", "R&D <é>\n2"), ("C\"", "ç"), ("A", "a")));

        Assert.Equal((1, 1, null), (written.Added, written.Changed, written.Error));
        Assert.Equal(before.Replace("old &amp; <![CDATA[<b>]]>", $"R&amp;D &lt;é&gt;{newLine}2", StringComparison.Ordinal)
            .Replace("</root>", string.Join(newLine, "  <data name=\"C&quot;\" xml:space=\"preserve\">", "    <value>ç</value>", "  </data>", "</root>"), StringComparison.Ordinal), written.Text);
    }

    [Fact]
    public void Any_layout_of_the_file_is_edited_where_it_is()
    {
        Assert.Equal("<root><data name=\"A\"><value>x</value></data>\n  <data name=\"B\" xml:space=\"preserve\">\n    <value>b</value>\n  </data>\n</root>",
            ResxWriter.Write("<root><data name=\"A\"><value /></data></root>", Texts(("A", "x"), ("B", "b"))).Text);
        Assert.Contains("\t<data name=\"B\" xml:space=\"preserve\">\n\t\t<value>b</value>\n\t</data>\n</root>",
            ResxWriter.Write("<root>\n\t<data name=\"A\">\n\t\t<value>a</value>\n\t</data>\n</root>", Texts(("B", "b"))).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_file_has_the_headers_the_build_looks_for()
    {
        var text = ResxWriter.Write(null, Texts(("A", "a"))).Text;

        Assert.Contains("text/microsoft-resx", text, StringComparison.Ordinal);
        Assert.Equal([("A", "a")], ResxFiles.ReadText("x", "pt", text).Texts.Select(t => (t.Key, t.Value)));
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\" encoding=\"windows-1252\"?><root></root>", "a", "UTF-8")]
    [InlineData("<root></root>", "a\u0001", "character")]
    [InlineData("<root><data", "a", "")]
    [InlineData("<root />", "a", "empty")]
    [InlineData("<root><data name=\"A\" /></root>", "a", "<value>")]
    public void What_cannot_be_written_leaves_the_file_as_it_was(string before, string value, string why)
    {
        var written = ResxWriter.Write(before, Texts(("A", value)));

        Assert.Contains(why, written.Error, StringComparison.Ordinal);
        Assert.Equal(before, written.Text);
    }

    // ------------------------------------------------------------ the tool

    [Fact]
    public async Task Pasted_translations_show_before_they_are_written_and_can_be_undone()
    {
        Books();
        var path = Path.Combine(_temp.Root, "Strings.pt.resx");
        var bytes = Encoding.UTF8.Preamble.ToArray().Concat(await File.ReadAllBytesAsync(path, Token)).ToArray();
        await File.WriteAllBytesAsync(path, bytes, Token);
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new TranslationsViewModel(host, () => []);
        await vm.StartAsync();
        Assert.Equal("pt", Assert.Single(vm.Languages, l => l.Code == "pt").ToString());
        vm.Language = vm.Languages.Single(l => l.Code == "pt");
        vm.OnlyProblems = true;
        Assert.Equal(["B", "C"], vm.Rows.Select(r => r.Key));
        Assert.Contains("fr lacks 2, pt lacks 2", vm.TableSummary, StringComparison.Ordinal);

        await host.Clipboard.SetTextAsync("B\tDois {0}\nC\t=2");
        await vm.PasteCommand.ExecuteAsync(null);

        Assert.True(vm.IsPasting);
        Assert.Equal("Strings.pt.resx: 1 new text, 1 changed", vm.PastedTitle);
        Assert.Contains("placeholders aren't the ones of the default in: B.", vm.PastedNote, StringComparison.Ordinal);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Token));

        await vm.WritePastedCommand.ExecuteAsync(null);

        Assert.False(vm.IsPasting);
        Assert.Equal("pt", vm.Language?.Code);
        Assert.StartsWith("\uFEFF", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path, Token)), StringComparison.Ordinal);
        Assert.Contains("fr lacks 2 · 1 with other placeholders", vm.TableSummary, StringComparison.Ordinal);

        await vm.UndoCommand.ExecuteAsync(null);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path, Token));
        Assert.Contains("pt lacks 2", vm.TableSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_language_without_a_file_gets_one_and_undo_takes_it_away()
    {
        Write("A.resx", ("A", "a"));
        Write("A.pt.resx", ("A", "á"));
        Write("B.resx", ("B", "b"));
        var host = TestHost.Memory();
        host.Workspace.SetFolder(_temp.Root);
        using var vm = new TranslationsViewModel(host, () => []);
        await vm.StartAsync();
        Assert.Equal("B", vm.Selected?.Name);

        vm.ShowPasted("B\tbê");
        Assert.Contains("it is created", vm.PastedNote, StringComparison.Ordinal);
        await vm.WritePastedCommand.ExecuteAsync(null);

        var path = Path.Combine(_temp.Root, "B.pt.resx");
        Assert.True(File.Exists(path));
        Assert.Contains("nothing missing", vm.TableSummary, StringComparison.Ordinal);
        await vm.UndoCommand.ExecuteAsync(null);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void The_example_shows_every_kind_of_problem_and_writes_nothing()
    {
        using var vm = new TranslationsViewModel(TestHost.Memory(), () => []);
        vm.LoadExample();

        var states = vm.Selected!.Rows.SelectMany(r => r.Cells).Select(c => c.State).ToHashSet();
        Assert.Superset(new HashSet<TranslationState> { TranslationState.Missing, TranslationState.Empty, TranslationState.Placeholders, TranslationState.Same, TranslationState.FromParent }, states);
        vm.ShowPasted("Checkout\tFinalizar");
        Assert.False(vm.IsPasting);
        vm.SelectedRow = vm.Rows[0];
        Assert.Equal(4, vm.SelectedTexts.Count);
        Assert.All(vm.SelectedTexts, t => Assert.False(t.CanOpen));
    }
}
