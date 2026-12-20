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
        Assert.Equal(["essentials", "dotnet-defaults", "modern", "strict"], EditorConfigProfiles.All.Select(p => p.Id));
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
