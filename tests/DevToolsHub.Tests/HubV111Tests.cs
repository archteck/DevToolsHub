using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;
using DevToolsHub.Toolbox.Core;
using DevToolsHub.Toolbox.UI.ViewModels;

namespace DevToolsHub.Tests;

public sealed class HubV111Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v111").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---------------------------------------------------------------- .editorconfig document

    private const string Sample =
        "# Bookstore conventions\r\nroot = true\r\n\r\n[*]\r\nindent_style = space\r\nmy_tool_option = keep me\r\n\r\n# C# files\r\n[*.cs]\r\n; old-style comment\r\ncsharp_prefer_braces=true:silent\r\nindent_size  =  4\r\n";

    [Fact]
    public void The_document_comes_out_as_it_went_in()
    {
        Assert.Equal(Sample, EditorConfigDocument.Parse(Sample).ToString());
        Assert.Equal("a = 1\nb = 2", EditorConfigDocument.Parse("a = 1\nb = 2").ToString());
        Assert.Equal(string.Empty, EditorConfigDocument.Parse(string.Empty).ToString());

        var doc = EditorConfigDocument.Parse(Sample);
        Assert.True(doc.IsRoot);
        Assert.Equal(["", "*", "*.cs"], doc.Sections.Select(s => s.Glob));
        Assert.Equal(9, doc.Sections[2].LineNumber);
        Assert.Equal("keep me", doc.Get(1, "MY_TOOL_OPTION"));
        Assert.Equal("true:silent", doc.Get(2, "csharp_prefer_braces"));
        Assert.Equal("4", doc.Get(2, "indent_size"));
        Assert.Null(doc.Get(1, "indent_size"));
    }

    [Fact]
    public void Setting_a_key_only_touches_its_line()
    {
        var doc = EditorConfigDocument.Parse(Sample);
        doc.Set(2, "indent_size", "2");
        doc.Set(2, "csharp_prefer_braces", "when_multiline:warning");
        doc.Set(1, "end_of_line", "crlf");
        doc.Set(1, "my_tool_option", null);
        Assert.Equal(
            "# Bookstore conventions\r\nroot = true\r\n\r\n[*]\r\nindent_style = space\r\nend_of_line = crlf\r\n\r\n# C# files\r\n[*.cs]\r\n; old-style comment\r\ncsharp_prefer_braces=when_multiline:warning\r\nindent_size  =  2\r\n",
            doc.ToString());

        // Repeats of a key: the last one is kept and changed, the others go.
        var twice = EditorConfigDocument.Parse("[*]\nindent_size = 2\ncharset = utf-8\nindent_size = 8\n");
        Assert.Equal("8", twice.Get(1, "indent_size"));
        twice.Set(1, "indent_size", "4");
        Assert.Equal("[*]\ncharset = utf-8\nindent_size = 4\n", twice.ToString());
    }

    [Fact]
    public void New_keys_and_sections_go_where_a_person_would_put_them()
    {
        var doc = EditorConfigDocument.Parse("root = true\n\n[*.cs]\n# nothing yet\n\n[*.json]\nindent_size = 2\n");
        doc.Set(1, "csharp_prefer_braces", "true");
        Assert.Equal("root = true\n\n[*.cs]\n# nothing yet\ncsharp_prefer_braces = true\n\n[*.json]\nindent_size = 2\n", doc.ToString());

        var index = doc.AddSection("[*.md]", "Markdown");
        Assert.Equal(3, index);
        Assert.Equal(1, doc.AddSection("*.cs"));
        doc.Set(index, "trim_trailing_whitespace", "false");
        Assert.EndsWith("indent_size = 2\n\n# Markdown\n[*.md]\ntrim_trailing_whitespace = false\n", doc.ToString(), StringComparison.Ordinal);

        var plain = EditorConfigDocument.Parse("[*]\nindent_style = tab\n");
        plain.SetRoot(true);
        Assert.Equal("root = true\n\n[*]\nindent_style = tab\n", plain.ToString());
        plain.SetRoot(false);
        Assert.False(plain.IsRoot);

        var empty = EditorConfigDocument.Parse(string.Empty);
        empty.Set(empty.AddSection("*"), "charset", "utf-8");
        Assert.Equal("[*]\ncharset = utf-8\n", empty.ToString());
    }

    [Theory]
    [InlineData("*", true)]
    [InlineData("*.cs", true)]
    [InlineData("src/**.cs", true)]
    [InlineData("*.{cs,vb}", true)]
    [InlineData("*.{vb, cs}", true)]
    [InlineData("*.{csproj,props,targets}", false)]
    [InlineData("*.csproj", false)]
    [InlineData("*.json", false)]
    public void A_section_knows_whether_it_matches_csharp_files(string glob, bool covers) =>
        Assert.Equal(covers, new EditorConfigSection(1, glob, 1).CoversCSharp);

    [Fact]
    public void Old_style_severities_are_split_from_the_value()
    {
        Assert.Equal(("true", "warning"), EditorConfigValue.Split("true:warning"));
        Assert.Equal(("when_multiline", "silent"), EditorConfigValue.Split("when_multiline : Silent"));
        Assert.Equal(("public,private,async", "suggestion"), EditorConfigValue.Split("public,private,async:suggestion"));
        Assert.Equal(("Copyright: Bookstore", null), EditorConfigValue.Split("Copyright: Bookstore"));
        Assert.Equal(("4", null), EditorConfigValue.Split("4"));
        Assert.Equal("true:error", EditorConfigValue.Join("true", "error"));
        Assert.Equal("true", EditorConfigValue.Join("true", null));
    }

    [Fact]
    public void The_rule_catalog_is_consistent()
    {
        var keys = EditorConfigRules.All.Select(r => r.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var rule in EditorConfigRules.All)
        {
            Assert.NotEmpty(rule.Values);
            Assert.False(string.IsNullOrWhiteSpace(rule.Description), rule.Key);
            if (rule.Default is { } d && !rule.FreeText)
            {
                Assert.Contains(d, rule.Values);
            }

            foreach (var value in rule.Examples.Keys)
            {
                Assert.True(value == "*" || rule.Values.Contains(value), $"{rule.Key}: example for {value}");
            }
        }

        Assert.Equal("IDE0011", EditorConfigRules.Find("CSHARP_PREFER_BRACES")?.DiagnosticId);
        Assert.Equal("CA1822", EditorConfigRules.DiagnosticIdOf("dotnet_diagnostic.ca1822.severity"));
        Assert.Null(EditorConfigRules.DiagnosticIdOf("dotnet_style_readonly_field"));
        Assert.Contains("var book = new Book();", EditorConfigRules.Find("csharp_style_var_when_type_is_apparent")!.ExampleFor("true"), StringComparison.Ordinal);
        Assert.All(EditorConfigNaming.Presets, p => Assert.Contains(p.Capitalization, EditorConfigNaming.Capitalizations));
    }

    // ---------------------------------------------------------------- .editorconfig editor

    private async Task<(EditorConfigViewModel Vm, string Shop, string Tools)> OpenEditorAsync(FakeDotnet? dotnet = null)
    {
        var shop = Path.Combine(_dir, "Shop");
        var tools = Path.Combine(_dir, "Tools");
        Directory.CreateDirectory(Path.Combine(shop, ".git"));
        Directory.CreateDirectory(Path.Combine(tools, ".git"));
        File.WriteAllText(Path.Combine(shop, ".editorconfig"), Sample);
        var vm = new EditorConfigViewModel(TestHost.Memory(), dotnet ?? new FakeDotnet()) { Folder = _dir };
        await vm.ScanCommand.ExecuteAsync(null);
        return (vm, shop, tools);
    }

    [Fact]
    public async Task The_editor_finds_the_files_and_changes_rules_without_touching_the_rest()
    {
        var (vm, shop, _) = await OpenEditorAsync();
        Assert.Equal(3, vm.Folders.Count);
        Assert.EndsWith("(workspace)", vm.Folders[0].Name, StringComparison.Ordinal);
        Assert.Equal("No .editorconfig", vm.Folders[0].StateText);
        Assert.Equal("5 settings", vm.Folders.First(f => f.Name == "Shop").StateText);
        Assert.Equal("Shop", vm.Selected?.Name); // the one with a file
        Assert.Equal(Sample, vm.Text);
        Assert.False(vm.IsDirty);
        Assert.Equal("*.cs", vm.SelectedSection?.Section.Glob); // the C# section
        Assert.True(vm.IsRoot);

        vm.SelectedCategory = vm.Categories.First(c => c.Category == EditorConfigCategory.CSharpStyle);
        var braces = vm.Rows.First(r => r.Key == "csharp_prefer_braces");
        Assert.Equal("true", braces.Value);
        Assert.Equal("silent", braces.Severity);
        Assert.Contains(braces.Options, o => o == "when_multiline");
        Assert.Contains(braces.Examples, e => e.IsCurrent && e.Value == "true");

        // A value keeps the line's :severity; the severity stays written the same way.
        braces.Value = "when_multiline";
        braces.Severity = "warning";
        Assert.Contains("csharp_prefer_braces=when_multiline:warning\r\n", vm.Text, StringComparison.Ordinal);
        Assert.True(vm.IsDirty);
        Assert.Equal(Sample, File.ReadAllText(Path.Combine(shop, ".editorconfig"))); // nothing written before Save

        // A key without a suffix gets its severity as dotnet_diagnostic.
        var ns = vm.Rows.First(r => r.Key == "csharp_style_namespace_declarations");
        ns.Value = "file_scoped";
        ns.Severity = "warning";
        Assert.Contains("csharp_style_namespace_declarations = file_scoped\r\ndotnet_diagnostic.IDE0161.severity = warning\r\n", vm.Text, StringComparison.Ordinal);
        Assert.Equal("dotnet_diagnostic.IDE0161.severity", ns.SeveritySource);
        ns.Severity = EditorConfigRowViewModel.NotSet;
        Assert.DoesNotContain("IDE0161", vm.Text, StringComparison.Ordinal);

        // Analyzer severities, also for rules the list doesn't have.
        vm.SelectedCategory = vm.Categories.First(c => c.Category == EditorConfigCategory.Analyzers);
        vm.NewDiagnosticId = "ca2100";
        vm.AddDiagnosticCommand.Execute(null);
        Assert.Contains("dotnet_diagnostic.CA2100.severity = warning", vm.Text, StringComparison.Ordinal);
        Assert.Equal("dotnet_diagnostic.CA2100.severity", vm.SelectedRow?.Key, StringComparer.OrdinalIgnoreCase);
        vm.SelectedRow!.Value = "none";
        Assert.Contains("dotnet_diagnostic.CA2100.severity = none", vm.Text, StringComparison.Ordinal);

        // Every key set in the section, the unknown ones too; and the other sections are untouched.
        vm.SelectedSection = vm.Sections.First(s => s.Section.Glob == "*");
        vm.SelectedCategory = vm.Categories.First(c => c.IsSet);
        Assert.Equal(["indent_style", "my_tool_option"], vm.Rows.Select(r => r.Key));
        Assert.Null(vm.Rows[1].Rule);
        Assert.True(vm.Rows[1].IsFreeText);

        vm.SaveCommand.Execute(null);
        Assert.False(vm.IsDirty);
        var saved = File.ReadAllText(Path.Combine(shop, ".editorconfig"));
        Assert.StartsWith("# Bookstore conventions\r\nroot = true\r\n\r\n[*]\r\nindent_style = space\r\nmy_tool_option = keep me\r\n", saved, StringComparison.Ordinal);
        Assert.Contains("; old-style comment\r\n", saved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_editor_warns_about_csharp_keys_outside_a_csharp_section_and_shows_other_sections()
    {
        var (vm, _, _) = await OpenEditorAsync();
        vm.Text = "[*]\nindent_size = 4\n\n[*.json]\nindent_size = 2\n";
        vm.SelectedSection = vm.Sections.First(s => s.Section.Glob == "*.json");
        vm.SelectedCategory = vm.Categories.First(c => c.Category == EditorConfigCategory.CSharpStyle);
        vm.SelectedRow = vm.Rows.First();
        Assert.True(vm.HasSectionHint);

        vm.SelectedCategory = vm.Categories.First(c => c.Category == EditorConfigCategory.General);
        var indent = vm.Rows.First(r => r.Key == "indent_size");
        vm.SelectedRow = indent;
        Assert.False(vm.HasSectionHint);
        Assert.Equal("2", indent.Value);
        Assert.Equal("[*] line 1: 4", indent.Elsewhere);
    }

    [Fact]
    public async Task Naming_rules_are_added_edited_and_removed_as_a_whole()
    {
        var (vm, _, _) = await OpenEditorAsync();
        vm.SelectedCategory = vm.Categories.First(c => c.IsNaming);
        Assert.False(vm.HasNamingRules);

        vm.AddNamingPresetCommand.Execute(EditorConfigNaming.Presets.First(p => p.Name == "private_fields_start_with_underscore"));
        var rule = Assert.Single(vm.NamingRules);
        Assert.Equal("_bookCount", rule.Sample);
        Assert.Contains("dotnet_naming_rule.private_fields_start_with_underscore.symbols = private_fields_start_with_underscore", vm.Text, StringComparison.Ordinal);
        Assert.Contains("dotnet_naming_style.private_fields_start_with_underscore.required_prefix = _", vm.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("required_suffix", vm.Text, StringComparison.Ordinal); // empty parts aren't written

        rule.Prefix = "m_";
        rule.Severity = "warning";
        Assert.Same(rule, Assert.Single(vm.NamingRules)); // edited in place, not rebuilt
        Assert.Equal("m_bookCount", rule.Sample);
        Assert.Contains("dotnet_naming_style.private_fields_start_with_underscore.required_prefix = m_", vm.Text, StringComparison.Ordinal);
        Assert.Contains("dotnet_naming_rule.private_fields_start_with_underscore.severity = warning", vm.Text, StringComparison.Ordinal);

        // A second copy of a preset gets a name of its own.
        vm.AddNamingPresetCommand.Execute(EditorConfigNaming.Presets.First(p => p.Name == "private_fields_start_with_underscore"));
        Assert.Equal(["private_fields_start_with_underscore", "private_fields_start_with_underscore_2"], vm.NamingRules.Select(r => r.Name));

        vm.RemoveNamingRuleCommand.Execute(vm.NamingRules[1]);
        vm.RemoveNamingRuleCommand.Execute(vm.NamingRules[0]);
        Assert.Empty(vm.NamingRules);
        Assert.DoesNotContain("dotnet_naming", vm.Text, StringComparison.Ordinal);
        Assert.Contains("csharp_prefer_braces=true:silent", vm.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_without_a_file_starts_from_a_profile_or_dotnet_new()
    {
        var dotnet = new FakeDotnet();
        var (vm, _, tools) = await OpenEditorAsync(dotnet);
        Assert.True(vm.CanUseTemplate);
        Assert.Contains(vm.Profiles, p => p.Id == "sdk");
        vm.Selected = vm.Folders.First(f => f.Name == "Tools");
        await WaitUntil(() => vm.Text.Length == 0);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.IsDirty);

        vm.ShowProfilesCommand.Execute(null);
        vm.SelectedProfile = vm.Profiles.First(p => p.Id == "essentials");
        await vm.ApplyProfileCommand.ExecuteAsync(null);
        Assert.True(vm.IsDirty);
        Assert.StartsWith("# Editor settings shared", vm.Text, StringComparison.Ordinal); // written whole, comments too
        Assert.Contains("root = true", vm.Text, StringComparison.Ordinal);

        vm.Text = string.Empty;
        vm.SelectedProfile = vm.Profiles.First(p => p.Id == "sdk");
        await WaitUntil(() => vm.SelectedProfile.Text is not null);
        await vm.ApplyProfileCommand.ExecuteAsync(null);
        Assert.Contains("new editorconfig --force --output", dotnet.Calls.Last(), StringComparison.Ordinal);
        Assert.Equal(dotnet.EditorConfigTemplate, vm.Text);
        Assert.False(File.Exists(Path.Combine(tools, ".editorconfig")));

        vm.SaveCommand.Execute(null);
        Assert.Equal(dotnet.EditorConfigTemplate, File.ReadAllText(Path.Combine(tools, ".editorconfig")));
        Assert.Equal("3 settings", vm.Folders.First(f => f.Name == "Tools").StateText);
    }

    // ---------------------------------------------------------------- colours

    [Theory]
    [InlineData("#3b82f6")]
    [InlineData("#3B82F6")]
    [InlineData("3b82f6")]
    [InlineData("rgb(59, 130, 246)")]
    [InlineData("rgb(59 130 246)")]
    [InlineData("rgba(59,130,246,1)")]
    [InlineData("59, 130, 246")]
    [InlineData("0xFF3B82F6")]
    [InlineData("Color.FromArgb(59, 130, 246)")]
    [InlineData("Color.FromArgb(255, 59, 130, 246)")]
    [InlineData("hsl(217.2, 91.2%, 59.8%)")]
    [InlineData("hsv(217.2, 76%, 96.5%)")]
    public void Colours_are_read_in_every_form(string text) =>
        Assert.Equal(new Rgba(59, 130, 246), ColorCodec.Parse(text).Color);

    [Fact]
    public void Colours_are_written_in_every_form()
    {
        var views = ColorCodec.Format(new Rgba(59, 130, 246));
        Assert.Equal("#3b82f6", views.Hex);
        Assert.Equal("rgb(59, 130, 246)", views.Rgb);
        Assert.Equal("hsl(217, 91%, 60%)", views.Hsl);
        Assert.Equal("hsv(217, 76%, 96%)", views.Hsv);
        Assert.Equal("#FF3B82F6", views.Xaml);
        Assert.Equal("Color.FromArgb(59, 130, 246)", views.CSharp);
        Assert.Null(views.Name);

        var clear = ColorCodec.Parse("#ff000080").Color!.Value;
        Assert.Equal(new Rgba(255, 0, 0, 128 / 255.0), clear);
        var c = ColorCodec.Format(clear);
        Assert.Equal("#ff000080", c.Hex);
        Assert.Equal("rgba(255, 0, 0, 0.502)", c.Rgb);
        Assert.Equal("#80FF0000", c.Xaml);
        Assert.Equal("Color.FromArgb(128, 255, 0, 0)", c.CSharp);
        Assert.Equal(new Rgba(255, 0, 0, 0.5), ColorCodec.Parse("rgb(255 0 0 / 50%)").Color);
        Assert.Equal(new Rgba(0xff, 0x88, 0x00), ColorCodec.Parse("#f80").Color);

        Assert.Equal("teal", ColorCodec.Format(ColorCodec.Parse("Teal").Color!.Value).Name);
        Assert.Equal("aqua", ColorCodec.NameOf(new Rgba(0, 255, 255))); // aqua and cyan: the first in order
        Assert.Equal(new Rgba(0, 0, 0, 0), ColorCodec.Parse("transparent").Color);
    }

    [Fact]
    public void Bad_colours_say_what_is_wrong()
    {
        Assert.Null(ColorCodec.Parse(string.Empty).Error);
        Assert.Null(ColorCodec.Parse("  ").Color);
        Assert.NotNull(ColorCodec.Parse("#12345").Error);
        Assert.NotNull(ColorCodec.Parse("#zzz").Error);
        Assert.NotNull(ColorCodec.Parse("rgb(1, 2)").Error);
        Assert.NotNull(ColorCodec.Parse("rgb(a, b, c)").Error);
        Assert.NotNull(ColorCodec.Parse("lab(50% 40 59)").Error);
        Assert.NotNull(ColorCodec.Parse("not a colour").Error);
    }

    [Fact]
    public void Hsl_and_hsv_go_round_and_contrast_follows_wcag()
    {
        for (var i = 0; i < 4096; i += 7)
        {
            var c = new Rgba((byte)(i * 37 % 256), (byte)(i * 11 % 256), (byte)(i % 256));
            Assert.Equal(c, ColorCodec.FromHsl(ColorCodec.ToHsl(c)));
            Assert.Equal(c, ColorCodec.FromHsv(ColorCodec.ToHsv(c)));
        }

        Assert.Equal(21, ColorCodec.Contrast(new Rgba(0, 0, 0), new Rgba(255, 255, 255)), 3);
        Assert.Equal(1, ColorCodec.Contrast(new Rgba(9, 9, 9), new Rgba(9, 9, 9)), 3);
        Assert.Equal(4.54, ColorCodec.Contrast(new Rgba(0x76, 0x76, 0x76), new Rgba(255, 255, 255)), 2);
        Assert.Equal("AA", ColorCodec.ContrastGrade(4.54));
        Assert.Equal("Fails", ColorCodec.ContrastGrade(2));

        var shades = ColorCodec.Shades(new Rgba(59, 130, 246));
        Assert.Equal(9, shades.Count);
        Assert.True(ColorCodec.Luminance(shades[0]) > ColorCodec.Luminance(shades[^1]));
    }

    [Fact]
    public void The_colour_tool_follows_the_text_and_the_sliders()
    {
        var vm = new ColorViewModel(TestHost.Memory());
        Assert.Equal("#3b82f6", vm.Input);

        vm.Input = "rgb(255, 0, 0)";
        Assert.Equal("#ff0000", vm.Views.Hex);
        Assert.Equal("red", vm.Views.Name);
        Assert.Equal(0, vm.Hue);
        Assert.Equal(100, vm.Saturation);
        Assert.Equal(50, vm.Lightness);
        Assert.Equal("rgb(255, 0, 0)", vm.Input); // typing isn't rewritten

        vm.Hue = 120;
        Assert.Equal("#00ff00", vm.Input);
        Assert.Equal(120, vm.Hue);
        vm.Alpha = 50;
        Assert.Equal("#00ff0080", vm.Input);

        vm.Input = "nonsense";
        Assert.True(vm.HasError);
        Assert.Equal("#00ff0080", vm.Views.Hex); // the last good colour stays

        vm.PickCommand.Execute(vm.Shades[0]);
        Assert.False(vm.HasError);
        Assert.Equal(9, vm.Shades.Count);

        vm.LoadExample();
        Assert.Equal("hsl(160, 84%, 39%)", vm.Input);
        Assert.False(vm.HasError);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }
}
