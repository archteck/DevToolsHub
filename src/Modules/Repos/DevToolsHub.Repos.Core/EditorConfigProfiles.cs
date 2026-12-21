namespace DevToolsHub.Repos.Core;

public enum EditorConfigChangeKind
{
    Added,
    Changed,
    Kept,
    Removed,
}

/// <summary>What a profile does to one key: adds it, changes its value, or leaves the file's own value.</summary>
public sealed record EditorConfigChange(string Section, string Key, string? Old, string New, EditorConfigChangeKind Kind)
{
    public string Display => Kind switch
    {
        EditorConfigChangeKind.Added => $"[{Section}] {Key} = {New}",
        EditorConfigChangeKind.Changed => $"[{Section}] {Key}: {Old} → {New}",
        EditorConfigChangeKind.Removed => $"[{Section}] {Key} = {Old} (removed)",
        _ => $"[{Section}] {Key} = {Old} (the profile has {New})",
    };
}

/// <summary>A ready .editorconfig: written whole into an empty file, or merged key by key into an existing one.</summary>
public sealed record EditorConfigProfile(string Id, string Title, string Description, string Text)
{
    public int KeyCount
    {
        get
        {
            var doc = EditorConfigDocument.Parse(Text);
            return doc.Sections.Sum(s => doc.Properties(s.Index).Count);
        }
    }
}

/// <summary>
/// The profiles: a few lines for every editor, .NET's own defaults written out, a modern C# style, and a strict one
/// that turns the style and the analyzers into build warnings and errors. They are written for this app; their
/// choices follow the .NET documentation and the conventions of the .NET repositories.
/// </summary>
public static class EditorConfigProfiles
{
    public const string BuildNote =
        "For the build to report code style (IDE) rules, the projects need <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>; " +
        "for more CA rules, <AnalysisLevel>latest-recommended</AnalysisLevel> (or latest-all). Directory.Build.props sets them for every project.";

    private const string Essentials = """
        # Editor settings shared by Visual Studio, Rider, VS Code and dotnet format.
        # https://learn.microsoft.com/dotnet/fundamentals/code-analysis/code-style-rule-options
        root = true

        # All files
        [*]
        indent_style = space
        indent_size = 4
        charset = utf-8
        insert_final_newline = true
        trim_trailing_whitespace = true

        # Project, XML and config files
        [*.{csproj,vbproj,fsproj,proj,projitems,shproj,props,targets,slnx,xml,config,nuspec,resx,ruleset}]
        indent_size = 2

        # JSON and YAML
        [*.{json,json5,jsonc,yml,yaml}]
        indent_size = 2

        # Markdown: two spaces at the end of a line are a line break
        [*.{md,mdx}]
        trim_trailing_whitespace = false

        # Windows scripts
        [*.{cmd,bat}]
        end_of_line = crlf

        # Shell scripts
        [*.sh]
        end_of_line = lf

        # Generated code: the analyzers leave it alone
        [*.{g,generated,designer}.cs]
        generated_code = true
        """;

    private const string ModernStyle = """
        # .NET code style
        [*.{cs,vb}]
        # Usings
        dotnet_sort_system_directives_first = true
        dotnet_separate_import_directive_groups = false

        # this. and the names of built-in types
        dotnet_style_qualification_for_field = false
        dotnet_style_qualification_for_property = false
        dotnet_style_qualification_for_method = false
        dotnet_style_qualification_for_event = false
        dotnet_style_predefined_type_for_locals_parameters_members = true
        dotnet_style_predefined_type_for_member_access = true

        # Modifiers
        dotnet_style_require_accessibility_modifiers = for_non_interface_members
        dotnet_style_readonly_field = true

        # Parentheses
        dotnet_style_parentheses_in_arithmetic_binary_operators = always_for_clarity
        dotnet_style_parentheses_in_relational_binary_operators = always_for_clarity
        dotnet_style_parentheses_in_other_binary_operators = always_for_clarity
        dotnet_style_parentheses_in_other_operators = never_if_unnecessary

        # Expressions
        dotnet_style_object_initializer = true
        dotnet_style_collection_initializer = true
        dotnet_style_prefer_collection_expression = when_types_loosely_match
        dotnet_style_coalesce_expression = true
        dotnet_style_null_propagation = true
        dotnet_style_prefer_is_null_check_over_reference_equality_method = true
        dotnet_style_prefer_auto_properties = true
        dotnet_style_prefer_compound_assignment = true
        dotnet_style_prefer_conditional_expression_over_assignment = true
        dotnet_style_prefer_conditional_expression_over_return = false
        dotnet_style_prefer_simplified_boolean_expressions = true
        dotnet_style_prefer_simplified_interpolation = true
        dotnet_style_explicit_tuple_names = true
        dotnet_style_prefer_inferred_tuple_names = true
        dotnet_style_prefer_inferred_anonymous_type_member_names = true
        dotnet_style_namespace_match_folder = true
        dotnet_code_quality_unused_parameters = all
        dotnet_style_operator_placement_when_wrapping = beginning_of_line

        # Naming: types, members and public fields in PascalCase, interfaces with I, type parameters with T,
        # private fields as _camelCase (private constants stay PascalCase), parameters and locals in camelCase
        dotnet_naming_rule.interfaces_start_with_i.symbols = interfaces
        dotnet_naming_rule.interfaces_start_with_i.style = prefix_i
        dotnet_naming_rule.interfaces_start_with_i.severity = suggestion
        dotnet_naming_rule.type_parameters_start_with_t.symbols = type_parameters
        dotnet_naming_rule.type_parameters_start_with_t.style = prefix_t
        dotnet_naming_rule.type_parameters_start_with_t.severity = suggestion
        dotnet_naming_rule.types_and_members_are_pascal_case.symbols = types_and_members
        dotnet_naming_rule.types_and_members_are_pascal_case.style = pascal_case
        dotnet_naming_rule.types_and_members_are_pascal_case.severity = suggestion
        dotnet_naming_rule.non_private_fields_are_pascal_case.symbols = non_private_fields
        dotnet_naming_rule.non_private_fields_are_pascal_case.style = pascal_case
        dotnet_naming_rule.non_private_fields_are_pascal_case.severity = suggestion
        dotnet_naming_rule.private_constants_are_pascal_case.symbols = private_constants
        dotnet_naming_rule.private_constants_are_pascal_case.style = pascal_case
        dotnet_naming_rule.private_constants_are_pascal_case.severity = suggestion
        dotnet_naming_rule.private_fields_are_underscore_camel_case.symbols = private_fields
        dotnet_naming_rule.private_fields_are_underscore_camel_case.style = underscore_camel_case
        dotnet_naming_rule.private_fields_are_underscore_camel_case.severity = suggestion
        dotnet_naming_rule.parameters_and_locals_are_camel_case.symbols = parameters_and_locals
        dotnet_naming_rule.parameters_and_locals_are_camel_case.style = camel_case
        dotnet_naming_rule.parameters_and_locals_are_camel_case.severity = suggestion

        dotnet_naming_symbols.interfaces.applicable_kinds = interface
        dotnet_naming_symbols.interfaces.applicable_accessibilities = *
        dotnet_naming_symbols.type_parameters.applicable_kinds = type_parameter
        dotnet_naming_symbols.type_parameters.applicable_accessibilities = *
        dotnet_naming_symbols.types_and_members.applicable_kinds = namespace, class, struct, enum, delegate, method, property, event, local_function
        dotnet_naming_symbols.types_and_members.applicable_accessibilities = *
        dotnet_naming_symbols.non_private_fields.applicable_kinds = field
        dotnet_naming_symbols.non_private_fields.applicable_accessibilities = public, internal, protected, protected_internal, private_protected
        dotnet_naming_symbols.private_constants.applicable_kinds = field
        dotnet_naming_symbols.private_constants.applicable_accessibilities = private
        dotnet_naming_symbols.private_constants.required_modifiers = const
        dotnet_naming_symbols.private_fields.applicable_kinds = field
        dotnet_naming_symbols.private_fields.applicable_accessibilities = private
        dotnet_naming_symbols.parameters_and_locals.applicable_kinds = parameter, local
        dotnet_naming_symbols.parameters_and_locals.applicable_accessibilities = *

        dotnet_naming_style.pascal_case.capitalization = pascal_case
        dotnet_naming_style.camel_case.capitalization = camel_case
        dotnet_naming_style.prefix_i.capitalization = pascal_case
        dotnet_naming_style.prefix_i.required_prefix = I
        dotnet_naming_style.prefix_t.capitalization = pascal_case
        dotnet_naming_style.prefix_t.required_prefix = T
        dotnet_naming_style.underscore_camel_case.capitalization = camel_case
        dotnet_naming_style.underscore_camel_case.required_prefix = _

        # Severities: suggestions in the editor (dots under the code), nothing in the build
        dotnet_diagnostic.IDE0005.severity = suggestion
        dotnet_diagnostic.IDE0011.severity = suggestion
        dotnet_diagnostic.IDE0040.severity = suggestion
        dotnet_diagnostic.IDE0044.severity = suggestion
        dotnet_diagnostic.IDE0055.severity = suggestion
        dotnet_diagnostic.IDE0060.severity = suggestion
        dotnet_diagnostic.IDE0090.severity = suggestion
        dotnet_diagnostic.IDE0161.severity = suggestion
        dotnet_diagnostic.IDE1006.severity = suggestion

        # C# code style
        [*.cs]
        # var where the type is obvious
        csharp_style_var_for_built_in_types = false
        csharp_style_var_when_type_is_apparent = true
        csharp_style_var_elsewhere = false

        # Expression bodies
        csharp_style_expression_bodied_methods = when_on_single_line
        csharp_style_expression_bodied_constructors = false
        csharp_style_expression_bodied_operators = when_on_single_line
        csharp_style_expression_bodied_properties = true
        csharp_style_expression_bodied_indexers = true
        csharp_style_expression_bodied_accessors = true
        csharp_style_expression_bodied_lambdas = true
        csharp_style_expression_bodied_local_functions = when_on_single_line

        # Pattern matching
        csharp_style_pattern_matching_over_as_with_null_check = true
        csharp_style_pattern_matching_over_is_with_cast_check = true
        csharp_style_prefer_switch_expression = true
        csharp_style_prefer_pattern_matching = true
        csharp_style_prefer_not_pattern = true
        csharp_style_prefer_extended_property_pattern = true
        csharp_style_prefer_null_check_over_type_check = true

        # Namespaces, usings and blocks
        csharp_style_namespace_declarations = file_scoped
        csharp_using_directive_placement = outside_namespace
        csharp_prefer_braces = true
        csharp_prefer_simple_using_statement = true
        csharp_style_prefer_top_level_statements = true
        csharp_style_prefer_primary_constructors = true
        csharp_style_prefer_method_group_conversion = true

        # Expressions
        csharp_style_implicit_object_creation_when_type_is_apparent = true
        csharp_prefer_simple_default_expression = true
        csharp_style_inlined_variable_declaration = true
        csharp_style_deconstructed_variable_declaration = true
        csharp_style_prefer_index_operator = true
        csharp_style_prefer_range_operator = true
        csharp_style_prefer_tuple_swap = true
        csharp_style_prefer_utf8_string_literals = true
        csharp_style_throw_expression = true
        csharp_style_conditional_delegate_call = true
        csharp_style_prefer_local_over_anonymous_function = true
        csharp_style_unused_value_assignment_preference = discard_variable
        csharp_style_unused_value_expression_statement_preference = discard_variable

        # Modifiers
        csharp_prefer_static_local_function = true
        csharp_prefer_static_anonymous_function = true
        csharp_style_prefer_readonly_struct = true
        csharp_style_prefer_readonly_struct_member = true
        csharp_prefer_system_threading_lock = true
        csharp_preferred_modifier_order = public,private,protected,internal,file,static,extern,new,virtual,abstract,sealed,override,readonly,unsafe,required,volatile,async

        # Formatting: braces on their own line, the Visual Studio layout
        csharp_new_line_before_open_brace = all
        csharp_new_line_before_else = true
        csharp_new_line_before_catch = true
        csharp_new_line_before_finally = true
        csharp_new_line_before_members_in_object_initializers = true
        csharp_new_line_before_members_in_anonymous_types = true
        csharp_new_line_between_query_expression_clauses = true
        csharp_indent_case_contents = true
        csharp_indent_switch_labels = true
        csharp_indent_labels = one_less_than_current
        csharp_indent_block_contents = true
        csharp_indent_braces = false
        csharp_space_after_cast = false
        csharp_space_after_keywords_in_control_flow_statements = true
        csharp_space_around_binary_operators = before_and_after
        csharp_space_after_comma = true
        csharp_preserve_single_line_statements = false
        csharp_preserve_single_line_blocks = true
        """;

    private const string StrictLayer = """
        [*.{cs,vb}]
        # Code style as build warnings (with EnforceCodeStyleInBuild)
        dotnet_diagnostic.IDE0005.severity = warning
        dotnet_diagnostic.IDE0011.severity = warning
        dotnet_diagnostic.IDE0040.severity = warning
        dotnet_diagnostic.IDE0044.severity = warning
        dotnet_diagnostic.IDE0055.severity = warning
        dotnet_diagnostic.IDE0060.severity = warning
        dotnet_diagnostic.IDE0090.severity = warning
        dotnet_diagnostic.IDE0161.severity = warning
        dotnet_diagnostic.IDE1006.severity = warning
        dotnet_diagnostic.IDE0051.severity = warning
        dotnet_diagnostic.IDE0052.severity = warning
        dotnet_diagnostic.IDE0059.severity = warning
        dotnet_diagnostic.IDE0004.severity = warning
        dotnet_diagnostic.IDE0035.severity = warning

        # Analyzers: security breaks the build, reliability, performance and usage are warnings
        dotnet_analyzer_diagnostic.category-Security.severity = error
        dotnet_analyzer_diagnostic.category-Reliability.severity = warning
        dotnet_analyzer_diagnostic.category-Performance.severity = warning
        dotnet_analyzer_diagnostic.category-Usage.severity = warning
        dotnet_diagnostic.CA2000.severity = warning
        dotnet_diagnostic.CA2016.severity = warning
        dotnet_diagnostic.CA1849.severity = warning
        dotnet_diagnostic.CA2100.severity = error
        dotnet_diagnostic.CA1848.severity = suggestion
        # Apps don't need ConfigureAwait(false); libraries can turn it back on
        dotnet_diagnostic.CA2007.severity = none

        # Nullable warnings that point at real bugs
        dotnet_diagnostic.CS8600.severity = warning
        dotnet_diagnostic.CS8602.severity = error
        dotnet_diagnostic.CS8603.severity = warning
        dotnet_diagnostic.CS8604.severity = warning
        dotnet_diagnostic.CS8618.severity = warning

        # Test projects (change the folder to yours): test names have underscores, test classes are public
        [tests/**.cs]
        dotnet_diagnostic.CA1707.severity = none
        dotnet_diagnostic.CA1515.severity = none
        dotnet_diagnostic.CA2007.severity = none
        dotnet_diagnostic.CA1849.severity = suggestion
        """;

    public static IReadOnlyList<EditorConfigProfile> All { get; } = Build();

    private static List<EditorConfigProfile> Build()
    {
        var modern = Combine(Essentials, ModernStyle);
        var hardened = Combine(modern, Recommended());
        return
        [
            new("essentials", "Basics for every editor",
                "root = true, spaces, UTF-8, a final new line and no trailing spaces for every file; 2 spaces for project, XML, JSON and YAML files; " +
                "line endings for scripts; generated code marked as such. No .NET rules.", Essentials),
            new("dotnet-defaults", "Every rule, written out",
                "The basics, plus every .NET and C# option at the value .NET uses when nothing is set, and every CA analyzer rule at its default severity, " +
                "grouped by category with its title. Nothing changes in how code is checked, but every rule is in the file, ready to change.",
                Combine(Essentials, Defaults())),
            new("modern", "Modern C# (a good start)",
                "The basics, plus the style of current .NET code: file-scoped namespaces, var where the type is obvious, braces always, collection expressions, " +
                "primary constructors, pattern matching, naming rules (I for interfaces, _camelCase private fields...). Shown as suggestions in the editor; the build doesn't change.",
                modern),
            new("hardened", "Hardened (Microsoft's recommended rules)",
                "Modern C#, plus every CA and IDE rule that the .NET SDK's AnalysisMode Recommended turns into a warning, written out one by one with its title, " +
                "so each can be changed. The build reports them as warnings.",
                hardened),
            new("strict", "Strict (warnings and errors in the build)",
                "Hardened, plus security analyzers as errors, every reliability, performance and usage rule as a warning, more code-style warnings, " +
                "and the nullable warnings that point at real bugs. Relaxed for a tests/ folder.",
                Combine(hardened, StrictLayer)),
        ];
    }

    private static string RuleLine(EditorConfigRule rule, string severity) =>
        $"# {rule.Title}\n{rule.Key} = {severity}";

    private static IEnumerable<EditorConfigRule> CatalogRules(Func<EditorConfigRule, bool> where) =>
        EditorConfigRules.All.Where(r => r.Category == EditorConfigCategory.Analyzers && r.DiagnosticId is { } id
            && (id.StartsWith("CA", StringComparison.Ordinal) || id.StartsWith("IDE", StringComparison.Ordinal)) && where(r));

    /// <summary>The rules the SDK's AnalysisMode Recommended (and Minimum) makes warnings, one line each.</summary>
    private static string Recommended()
    {
        var rules = CatalogRules(r => r.Mode is "Minimum" or "Recommended").ToList();
        var lines = new List<string> { "[*.{cs,vb}]" };
        foreach (var group in rules.GroupBy(r => r.Group).OrderBy(g => EditorConfigRules.AnalyzerGroups.ToList().IndexOf(g.Key ?? string.Empty)))
        {
            lines.Add(string.Empty);
            lines.Add($"# ---- {group.Key}: warnings of AnalysisMode Recommended");
            lines.AddRange(group.Select(r => RuleLine(r, "warning")));
        }

        return string.Join("\n", lines);
    }

    /// <summary>Every .NET and C# key of the catalog at its default, in [*.{cs,vb}] and [*.cs] sections.</summary>
    private static string Defaults()
    {
        static IEnumerable<string> Lines(IEnumerable<EditorConfigRule> rules) => rules.Where(r => r.Default is not null).Select(r => $"{r.Key} = {r.Default}");
        var dotnet = EditorConfigRules.All.Where(r => r.Category is EditorConfigCategory.DotnetFormatting or EditorConfigCategory.DotnetStyle
            && r.Key.StartsWith("dotnet_", StringComparison.Ordinal));
        var csharp = EditorConfigRules.All.Where(r => r.Key.StartsWith("csharp_", StringComparison.Ordinal));
        var vb = EditorConfigRules.All.Where(r => r.Key.StartsWith("visual_basic_", StringComparison.Ordinal));
        return string.Join("\n",
        [
            "# .NET options, at their defaults",
            "[*.{cs,vb}]",
            .. Lines(dotnet),
            string.Empty,
            "# C# options, at their defaults",
            "[*.cs]",
            .. Lines(csharp),
            string.Empty,
            "# Visual Basic options, at their defaults",
            "[*.vb]",
            .. Lines(vb),
            string.Empty,
            "# Analyzer rules (CA) at their default severities, by category",
            "[*.{cs,vb}]",
            .. Analyzers(),
        ]);

        static IEnumerable<string> Analyzers()
        {
            var rules = CatalogRules(r => r.Default is not null && r.DiagnosticId!.StartsWith("CA", StringComparison.Ordinal));
            foreach (var group in rules.GroupBy(r => r.Group).OrderBy(g => EditorConfigRules.AnalyzerGroups.ToList().IndexOf(g.Key ?? string.Empty)))
            {
                yield return string.Empty;
                yield return $"# ---- {group.Key}";
                foreach (var rule in group)
                {
                    yield return RuleLine(rule, rule.Default!);
                }
            }
        }
    }

    private static string Combine(string baseText, string layer)
    {
        var doc = EditorConfigDocument.Parse(baseText.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        Merge(doc, layer, overwrite: true);
        return doc.ToString();
    }

    private static string NormalGlob(string glob) => glob.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    /// <summary>Every key the app's profiles write, by section ("*.cs" + key): the keys a switch may take out.</summary>
    private static readonly Lazy<HashSet<string>> s_profileKeys = new(() =>
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in All)
        {
            AddKeys(keys, EditorConfigDocument.Parse(profile.Text));
        }

        return keys;
    });

    private static void AddKeys(HashSet<string> keys, EditorConfigDocument doc)
    {
        foreach (var section in doc.Sections)
        {
            foreach (var property in doc.Properties(section.Index))
            {
                keys.Add(NormalGlob(section.Glob) + "\n" + property.Key);
            }
        }
    }

    /// <summary>What switching to <paramref name="profileText"/> would change, without changing <paramref name="doc"/>.</summary>
    public static IReadOnlyList<EditorConfigChange> PreviewSwitch(EditorConfigDocument doc, string profileText, bool keepOwnKeys)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return SwitchTo(EditorConfigDocument.Parse(doc.ToString()), profileText, keepOwnKeys);
    }

    /// <summary>
    /// Makes the file the profile: its keys get the profile's values, and the keys the profile doesn't have go
    /// (with the comments that described them, and the sections left empty). That is how a file goes down from
    /// Strict or Hardened to Modern or the basics. With <paramref name="keepOwnKeys"/>, keys none of the app's
    /// profiles write (the file's own) stay.
    /// </summary>
    public static IReadOnlyList<EditorConfigChange> SwitchTo(EditorConfigDocument doc, string profileText, bool keepOwnKeys)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var changes = MergeKeys(doc, profileText, overwrite: true);
        var profile = EditorConfigDocument.Parse(profileText);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddKeys(wanted, profile);
        var known = new HashSet<string>(s_profileKeys.Value, StringComparer.OrdinalIgnoreCase);
        known.UnionWith(wanted);
        var profileGlobs = profile.Sections.Where(s => !s.IsPreamble).Select(s => NormalGlob(s.Glob)).ToHashSet(StringComparer.Ordinal);

        var removed = new List<EditorConfigChange>();
        foreach (var section in doc.Sections.Where(s => !s.IsPreamble).Reverse())
        {
            var glob = NormalGlob(section.Glob);
            foreach (var property in doc.Properties(section.Index).Reverse())
            {
                var id = glob + "\n" + property.Key;
                if (wanted.Contains(id) || (keepOwnKeys && !known.Contains(id)))
                {
                    continue;
                }

                doc.RemoveLine(property.LineNumber);
                removed.Add(new EditorConfigChange(section.Glob, property.Written, property.Value, string.Empty, EditorConfigChangeKind.Removed));
            }

            if (doc.Properties(section.Index).Count == 0 && !profileGlobs.Contains(glob))
            {
                doc.RemoveSection(section.Index);
            }
        }

        doc.TidyBlankLines();
        removed.Reverse();
        changes.AddRange(removed);
        CompleteNamingSymbols(doc, changes);
        return changes;
    }

    /// <summary>
    /// What applying <paramref name="profileText"/> would change, without changing <paramref name="doc"/>.
    /// </summary>
    public static IReadOnlyList<EditorConfigChange> Preview(EditorConfigDocument doc, string profileText, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var copy = EditorConfigDocument.Parse(doc.ToString());
        return Merge(copy, profileText, overwrite);
    }

    /// <summary>
    /// Merges a profile into a file. A section the file doesn't have is copied whole (its comments too); in a section
    /// it has, missing keys are added after its last key and, with <paramref name="overwrite"/>, different values are
    /// replaced (a <c>:severity</c> suffix the line had is kept). Naming symbol groups without
    /// <c>applicable_accessibilities</c>, the file's own too, get it. Nothing else in the file changes.
    /// </summary>
    public static IReadOnlyList<EditorConfigChange> Merge(EditorConfigDocument doc, string profileText, bool overwrite)
    {
        var changes = MergeKeys(doc, profileText, overwrite);
        CompleteNamingSymbols(doc, changes);
        return changes;
    }

    /// <summary>
    /// Visual Studio's editor asks every symbol group for its accessibilities ("missing required properties"); the
    /// compiler reads a missing one as any, so <c>*</c> says the same.
    /// </summary>
    private static void CompleteNamingSymbols(EditorConfigDocument doc, List<EditorConfigChange> changes)
    {
        const string prefix = "dotnet_naming_symbols.";
        const string kinds = ".applicable_kinds";
        const string accessibilities = ".applicable_accessibilities";
        var sections = doc.Sections.Where(s => !s.IsPreamble).ToList();
        var complete = sections.SelectMany(s => doc.Properties(s.Index)).Select(p => p.Key)
            .Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(accessibilities, StringComparison.Ordinal))
            .Select(k => k[..^accessibilities.Length])
            .ToHashSet(StringComparer.Ordinal);
        foreach (var section in sections)
        {
            foreach (var property in doc.Properties(section.Index)
                .Where(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) && p.Key.EndsWith(kinds, StringComparison.Ordinal)).ToList())
            {
                if (complete.Add(property.Key[..^kinds.Length]))
                {
                    var key = property.Written[..^kinds.Length] + accessibilities;
                    doc.Set(section.Index, key, "*");
                    changes.Add(new EditorConfigChange(section.Glob, key, null, "*", EditorConfigChangeKind.Added));
                }
            }
        }
    }

    private static List<EditorConfigChange> MergeKeys(EditorConfigDocument doc, string profileText, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var profile = EditorConfigDocument.Parse(profileText);
        var changes = new List<EditorConfigChange>();
        if (profile.IsRoot && !doc.IsRoot)
        {
            doc.SetRoot(true);
            changes.Add(new EditorConfigChange("top", "root", null, "true", EditorConfigChangeKind.Added));
        }

        foreach (var section in profile.Sections.Where(s => !s.IsPreamble))
        {
            var target = doc.Sections.LastOrDefault(s => !s.IsPreamble && NormalGlob(s.Glob) == NormalGlob(section.Glob));
            var properties = profile.Properties(section.Index);
            if (target is null)
            {
                doc.AppendBlock(profile.Block(section.Index));
                changes.AddRange(properties.Select(p => new EditorConfigChange(section.Glob, p.Written, null, p.Value, EditorConfigChangeKind.Added)));
                continue;
            }

            foreach (var property in properties)
            {
                var old = doc.Get(target.Index, property.Key);
                if (old is null)
                {
                    doc.Set(target.Index, property.Written, property.Value, profile.CommentsAbove(property.LineNumber));
                    changes.Add(new EditorConfigChange(target.Glob, property.Written, null, property.Value, EditorConfigChangeKind.Added));
                    continue;
                }

                var (oldValue, oldSeverity) = EditorConfigValue.Split(old);
                var (newValue, newSeverity) = EditorConfigValue.Split(property.Value);
                var sameSeverity = newSeverity is null || string.Equals(oldSeverity, newSeverity, StringComparison.OrdinalIgnoreCase);
                if (string.Equals(oldValue, newValue, StringComparison.OrdinalIgnoreCase) && sameSeverity)
                {
                    continue;
                }

                if (overwrite)
                {
                    var value = EditorConfigValue.Join(newValue, newSeverity ?? oldSeverity);
                    doc.Set(target.Index, property.Written, value);
                    changes.Add(new EditorConfigChange(target.Glob, property.Written, old, value, EditorConfigChangeKind.Changed));
                }
                else
                {
                    changes.Add(new EditorConfigChange(target.Glob, property.Written, old, property.Value, EditorConfigChangeKind.Kept));
                }
            }
        }

        return changes;
    }
}
