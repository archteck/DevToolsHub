using DevToolsHub.Repos.Core;
using DevToolsHub.Repos.UI.ViewModels;

namespace DevToolsHub.Tests;

public sealed class HubV112Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtoolshub-v112").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private const string Mine =
        "# Ours\r\nroot = true\r\n\r\n[*]\r\nindent_style = tab\r\nmy_tool_option = keep me\r\n\r\n# C#\r\n[*.cs]\r\ncsharp_prefer_braces = when_multiline:warning\r\ncsharp_style_namespace_declarations = file_scoped\r\n";

    [Fact]
    public void Every_profile_is_a_valid_file_with_known_keys()
    {
        Assert.Equal(["essentials", "dotnet-defaults", "modern", "hardened", "strict"], EditorConfigProfiles.All.Select(p => p.Id));
        foreach (var profile in EditorConfigProfiles.All)
        {
            var doc = EditorConfigDocument.Parse(profile.Text);
            Assert.True(doc.IsRoot, profile.Id);
            foreach (var section in doc.Sections)
            {
                var keys = doc.Properties(section.Index).Select(p => p.Key).ToList();
                Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count()); // no key twice in a section
                foreach (var key in keys.Where(k => k != "root" && !k.StartsWith("dotnet_naming_", StringComparison.Ordinal)))
                {
                    Assert.True(EditorConfigRules.Find(key) is not null || EditorConfigRules.DiagnosticIdOf(key) is not null, $"{profile.Id}: {key}");
                }
            }
        }

        var strict = EditorConfigDocument.Parse(EditorConfigProfiles.All.First(p => p.Id == "strict").Text);
        var cs = strict.Sections.Last(s => s.Glob == "*.{cs,vb}").Index;
        Assert.Equal("warning", strict.Get(cs, "dotnet_diagnostic.IDE0055.severity")); // the strict layer wins over modern's suggestion
        Assert.Equal("error", strict.Get(cs, "dotnet_analyzer_diagnostic.category-Security.severity"));
        Assert.Equal("_", strict.Get(cs, "dotnet_naming_style.underscore_camel_case.required_prefix"));
        Assert.Contains(strict.Sections, s => s.Glob == "tests/**.cs");

        var defaults = EditorConfigDocument.Parse(EditorConfigProfiles.All.First(p => p.Id == "dotnet-defaults").Text);
        var csharp = defaults.Sections.First(s => s.Glob == "*.cs").Index;
        Assert.Equal("block_scoped", defaults.Get(csharp, "csharp_style_namespace_declarations"));
        Assert.True(defaults.Properties(csharp).Count > 80);
        var dotnet = defaults.Sections.Last(s => s.Glob == "*.{cs,vb}").Index;
        Assert.True(defaults.Properties(dotnet).Count(p => p.Key.StartsWith("dotnet_diagnostic.ca", StringComparison.Ordinal)) > 300);
        Assert.Equal("silent", defaults.Get(dotnet, "dotnet_diagnostic.CA1000.severity"));
        Assert.Contains("# CA1000 Do not declare static members on generic types\ndotnet_diagnostic.CA1000.severity = silent", EditorConfigProfiles.All.First(p => p.Id == "dotnet-defaults").Text, StringComparison.Ordinal);

        // Hardened: the SDK's Recommended warnings one by one, with their titles kept when merged into Modern's sections.
        var hardenedText = EditorConfigProfiles.All.First(p => p.Id == "hardened").Text;
        var hardened = EditorConfigDocument.Parse(hardenedText);
        var hcs = hardened.Sections.Last(s => s.Glob == "*.{cs,vb}").Index;
        Assert.Equal("warning", hardened.Get(hcs, "dotnet_diagnostic.CA2016.severity"));
        Assert.Null(hardened.Get(hcs, "dotnet_diagnostic.CA2100.severity"));
        Assert.Equal("warning", hardened.Get(hcs, "dotnet_diagnostic.IDE0055.severity"));
        Assert.True(hardened.Properties(hcs).Count(p => p.Key.StartsWith("dotnet_diagnostic.", StringComparison.Ordinal)) > 150);
        Assert.Contains("# CA2016 Forward the 'CancellationToken' parameter to methods\ndotnet_diagnostic.CA2016.severity = warning", hardenedText, StringComparison.Ordinal);
        Assert.Equal("error", strict.Get(cs, "dotnet_diagnostic.CA2100.severity"));
        Assert.Equal("none", strict.Get(cs, "dotnet_diagnostic.CA2007.severity"));
    }

    [Fact]
    public void Every_rule_and_option_of_common_dotnet_files_is_in_the_catalog()
    {
        // Rule IDs and keys used by well-known public .editorconfig files for .NET.
        string[] ids =
        [
            "CA1000", "CA1014", "CA1016", "CA1017", "CA1053", "CA1200", "CA1509", "CA1714", "CA1717", "CA1801", "CA1873", "CA1878", "CA2023", "CA2028",
            "CA2109", "CA2119", "CA2153", "CA2229", "CA2266", "CA2267", "CA5405", "IDE0050", "IDE0161", "IDE0370", "IDE0380", "IDE0390", "IDE0391",
            "IDE0410", "IDE1005", "IDE2006", "IDE3000", "IL3005", "RS0005", "RS0016", "SA1000", "SA1101", "SA1309", "SA1636", "XUNIT2013",
        ];
        foreach (var id in ids)
        {
            var rule = EditorConfigRules.Find(EditorConfigRules.DiagnosticKey(id));
            Assert.True(rule is { Group: not null, Description.Length: > 10 }, id);
            Assert.StartsWith(id, rule!.Title, StringComparison.Ordinal);
        }

        Assert.True(EditorConfigRules.All.Count(r => r.DiagnosticId?.StartsWith("CA", StringComparison.Ordinal) == true) > 330);
        Assert.True(EditorConfigRules.All.Count(r => r.DiagnosticId?.StartsWith("IDE", StringComparison.Ordinal) == true && r.Category == EditorConfigCategory.Analyzers) > 120);

        string[] keys =
        [
            "dotnet_code_quality.exclude_async_void_methods", "dotnet_code_quality.skip_async_void_methods", "dotnet_code_quality.use_naming_heuristic",
            "dotnet_code_quality.unsafe_DllImportSearchPath_bits", "dotnet_code_quality.try_determine_additional_string_formatting_methods_automatically",
            "dotnet_code_quality.required_modifiers", "dotnet_code_quality.CA1802.required_modifiers", "dotnet_code_quality.interprocedural_analysis_kind",
            "dotnet_prefer_system_hash_code", "csharp_style_prefer_unbound_generic_type_in_nameof", "csharp_style_prefer_simple_property_accessors",
            "dotnet_style_prefer_non_hidden_explicit_cast_in_source", "csharp_style_prefer_implicitly_typed_lambda_expression",
            "dotnet_analyzer_diagnostic.category-StyleCop.CSharp.SpacingRules.severity",
        ];
        Assert.All(keys, k => Assert.NotNull(EditorConfigRules.Find(k)));

        var ca2000 = EditorConfigRules.Find("dotnet_diagnostic.CA2000.severity")!;
        Assert.Equal(("Reliability", "none"), (ca2000.Group, ca2000.Default));
        Assert.Contains("csharp_prefer_braces", EditorConfigRules.Find("dotnet_diagnostic.IDE0011.severity")!.Related);
        Assert.Contains("CA2000", EditorConfigRules.Find("dotnet_code_quality.dispose_analysis_kind")!.Related);
    }

    [Fact]
    public void A_profile_merges_into_a_file_without_touching_the_rest()
    {
        var modern = EditorConfigProfiles.All.First(p => p.Id == "modern").Text;
        var doc = EditorConfigDocument.Parse(Mine);

        // Add only what is missing: the file's own values stay.
        var preview = EditorConfigProfiles.Preview(doc, modern, overwrite: false);
        Assert.Equal(Mine, doc.ToString()); // a preview changes nothing
        Assert.Contains(preview, c => c is { Key: "indent_style", Kind: EditorConfigChangeKind.Kept, Old: "tab", New: "space" });
        Assert.Contains(preview, c => c is { Key: "csharp_prefer_braces", Kind: EditorConfigChangeKind.Kept });
        Assert.DoesNotContain(preview, c => c.Key == "csharp_style_namespace_declarations"); // same value
        Assert.Contains(preview, c => c is { Section: "*", Key: "charset", Kind: EditorConfigChangeKind.Added });

        var changes = EditorConfigProfiles.Merge(doc, modern, overwrite: false);
        Assert.Equal(preview, changes);
        var text = doc.ToString();
        Assert.StartsWith("# Ours\r\nroot = true\r\n\r\n[*]\r\nindent_style = tab\r\nmy_tool_option = keep me\r\nindent_size = 4\r\ncharset = utf-8\r\n", text, StringComparison.Ordinal);
        Assert.Contains("csharp_prefer_braces = when_multiline:warning\r\n", text, StringComparison.Ordinal);
        Assert.Contains("\r\n# JSON and YAML\r\n[*.{json,json5,jsonc,yml,yaml}]\r\nindent_size = 2\r\n", text, StringComparison.Ordinal); // a new section comes whole
        Assert.DoesNotContain("\n", text.Replace("\r\n", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal); // the file's line endings

        // Applying again changes nothing.
        Assert.DoesNotContain(EditorConfigProfiles.Merge(doc, modern, overwrite: false), c => c.Kind != EditorConfigChangeKind.Kept);

        // The profile's values: they win, a :severity the line had is kept.
        var other = EditorConfigDocument.Parse(Mine);
        var overwritten = EditorConfigProfiles.Merge(other, modern, overwrite: true);
        Assert.Contains(overwritten, c => c is { Key: "csharp_prefer_braces", Kind: EditorConfigChangeKind.Changed, Old: "when_multiline:warning", New: "true:warning" });
        Assert.Contains("indent_style = space\r\n", other.ToString(), StringComparison.Ordinal);
        Assert.Contains("my_tool_option = keep me", other.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Sections_are_copied_with_their_comments_only()
    {
        var doc = EditorConfigDocument.Parse("root = true\n\n# All\n[*]\nindent_size = 4\n\n# Second\n# two lines\n[*.cs]\ncsharp_prefer_braces = true\n\n\n");
        Assert.Equal(["# All", "[*]", "indent_size = 4"], doc.Block(1));
        Assert.Equal(["# Second", "# two lines", "[*.cs]", "csharp_prefer_braces = true"], doc.Block(2));

        var empty = EditorConfigDocument.Parse("[*.cs]\n\n# Next\n[*.md]\n");
        empty.Set(1, "indent_size", "4");
        Assert.Equal("[*.cs]\nindent_size = 4\n\n# Next\n[*.md]\n", empty.ToString());
    }

    [Fact]
    public void Analyzer_options_of_one_rule_and_docs_links_are_known()
    {
        var option = EditorConfigRules.Find("dotnet_code_quality.ca1062.api_surface");
        Assert.NotNull(option);
        Assert.Equal("dotnet_code_quality.CA1062.api_surface", option.Key);
        Assert.StartsWith("CA1062: ", option.Title, StringComparison.Ordinal);
        Assert.Contains("all", option.Values);
        Assert.Null(EditorConfigRules.Find("dotnet_code_quality.CA1062.no_such_option"));

        Assert.Equal("https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/ca1822", EditorConfigRules.DocsUrl("CA1822"));
        Assert.Equal("https://learn.microsoft.com/dotnet/fundamentals/code-analysis/style-rules/ide0011", EditorConfigRules.DocsUrl("IDE0011"));
        Assert.Null(EditorConfigRules.DocsUrl("SEC001"));
        Assert.Null(EditorConfigRules.DocsUrl(null));
        Assert.NotNull(EditorConfigRules.Find("visual_basic_style_prefer_isnot_expression"));
        Assert.NotNull(EditorConfigRules.Find("dotnet_diagnostic.IL3000.severity"));
        Assert.NotNull(EditorConfigRules.Find("generated_code"));
    }

    [Fact]
    public async Task The_editor_previews_and_applies_a_profile_then_saves_only_on_save()
    {
        var repo = Path.Combine(_dir, "Shop");
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        File.WriteAllText(Path.Combine(repo, ".editorconfig"), Mine);
        var vm = new EditorConfigViewModel(TestHost.Memory(), new FakeDotnet { HasSdk = false }) { Folder = _dir };
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.DoesNotContain(vm.Profiles, p => p.Id == "sdk");
        Assert.True(vm.IsProfiles); // the first category
        Assert.Equal("modern", vm.SelectedProfile?.Id);
        await WaitUntil(() => vm.ProfileChanges.Count > 0);
        Assert.Contains("to add", vm.ProfileSummary, StringComparison.Ordinal);
        Assert.Contains("of your values kept", vm.ProfileSummary, StringComparison.Ordinal);

        vm.UseProfileValues = true;
        await WaitUntil(() => vm.ProfileChanges.Any(c => c.Kind == EditorConfigChangeKind.Changed));
        Assert.False(vm.KeepMine);

        vm.SelectedProfile = vm.Profiles.First(p => p.Id == "strict");
        await vm.ApplyProfileCommand.ExecuteAsync(null);
        Assert.True(vm.IsDirty);
        Assert.Contains("dotnet_diagnostic.CS8602.severity = error", vm.Text, StringComparison.Ordinal);
        Assert.Contains("indent_style = space", vm.Text, StringComparison.Ordinal);
        Assert.Equal(Mine, File.ReadAllText(Path.Combine(repo, ".editorconfig")));
        Assert.Equal("The file already has everything this profile sets.", vm.ProfileSummary);

        // Per-rule analyzer options show in their category with a docs link.
        vm.Text += "[*.cs]\r\ndotnet_code_quality.CA1062.api_surface = all\r\n";
        vm.SelectedSection = vm.Sections.Last();
        vm.SelectedCategory = vm.Categories.First(c => c.Category == EditorConfigCategory.AnalyzerOptions);
        var row = vm.Rows.First();
        Assert.Equal("dotnet_code_quality.CA1062.api_surface", row.Key);
        Assert.Equal("all", row.Value);
        Assert.False(row.HasSeverity);
        Assert.EndsWith("/ca1062", row.DocsUrl, StringComparison.Ordinal);

        // An option opens the rules that read it, and a rule its options.
        Assert.Contains(row.Related, r => r.Key == "dotnet_diagnostic.CA1000.severity");
        vm.GoToKeyCommand.Execute("dotnet_diagnostic.CA2000.severity");
        Assert.True(vm.IsAnalyzers);
        Assert.Equal("dotnet_diagnostic.CA2000.severity", vm.SelectedRow?.Key);
        Assert.Contains("Reliability", vm.SelectedRow!.MetaText, StringComparison.Ordinal);
        Assert.Contains(vm.SelectedRow.Related, r => r.Key == "dotnet_code_quality.dispose_analysis_kind");
        vm.GoToKeyCommand.Execute("dotnet_code_quality.dispose_analysis_kind");
        Assert.Equal(EditorConfigCategory.AnalyzerOptions, vm.SelectedCategory?.Category);
        Assert.Equal("dotnet_code_quality.dispose_analysis_kind", vm.SelectedRow?.Key);

        // The analyzer list narrows by category and to what the section sets.
        vm.SelectedCategory = vm.Categories.First(c => c.Category == EditorConfigCategory.Analyzers);
        var all = vm.Rows.Count;
        Assert.True(all > 600);
        vm.SelectedGroup = "Security";
        Assert.InRange(vm.Rows.Count, 50, all - 1);
        Assert.All(vm.Rows, r => Assert.Equal("Security", r.Rule?.Group));
        Assert.StartsWith($"{vm.Rows.Count} of {all}", vm.RowCountText, StringComparison.Ordinal);
        vm.SelectedGroup = EditorConfigViewModel.AllGroups;
        vm.OnlySet = true;
        vm.SelectedSection = vm.Sections.Last(x => x.Section.Glob == "*.{cs,vb}");
        Assert.All(vm.Rows, r => Assert.True(r.IsSet));
        Assert.Contains(vm.Rows, r => r.Key == "dotnet_diagnostic.CS8602.severity");

        vm.SaveCommand.Execute(null);
        Assert.Contains("dotnet_diagnostic.CS8602.severity = error", File.ReadAllText(Path.Combine(repo, ".editorconfig")), StringComparison.Ordinal);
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
