namespace DevToolsHub.Repos.Core;

public enum EditorConfigCategory
{
    General,
    DotnetFormatting,
    CSharpFormatting,
    DotnetStyle,
    CSharpStyle,
    Analyzers,
    AnalyzerOptions,
}

/// <summary>
/// One .editorconfig key this app knows: what it does, the values it takes (the first ones in a list are the usual
/// ones), its default, the IDE diagnostic behind it and a small piece of code for each value.
/// </summary>
public sealed record EditorConfigRule(
    string Key,
    EditorConfigCategory Category,
    string Title,
    string Description,
    IReadOnlyList<string> Values,
    string? Default,
    string? DiagnosticId,
    IReadOnlyDictionary<string, string> Examples)
{
    /// <summary>True when the value can be anything (a number, a list, a template), not only one of <see cref="Values"/>.</summary>
    public bool FreeText { get; init; }

    /// <summary>The analyzer category of a rule (Design, Performance, Style, StyleCop...), or null for other keys.</summary>
    public string? Group { get; init; }

    /// <summary>The AnalysisMode (Minimum, Recommended, All) in which the .NET SDK makes the rule a build warning, or null.</summary>
    public string? Mode { get; init; }

    /// <summary>The options that go with the rule (code-style keys of an IDE rule, the CA rules of an option).</summary>
    public IReadOnlyList<string> Related { get; init; } = [];

    /// <summary>True for the keys Roslyn only reads in C# files.</summary>
    public bool CSharpOnly => Key.StartsWith("csharp_", StringComparison.Ordinal);

    /// <summary>The code that shows a value (or the default's, or any), or null.</summary>
    public string? ExampleFor(string? value)
    {
        if (value is not null && Examples.TryGetValue(value, out var code))
        {
            return code;
        }

        if (Default is not null && Examples.TryGetValue(Default, out var byDefault))
        {
            return byDefault;
        }

        return Examples.Values.FirstOrDefault();
    }
}

/// <summary>The .editorconfig keys of the editors and of the .NET compilers (formatting, code style, analyzers).</summary>
public static class EditorConfigRules
{
    private static readonly string[] Bool = ["true", "false"];

    /// <summary>The severities a <c>dotnet_diagnostic.ID.severity</c> key takes (declared before <see cref="All"/>, which uses it).</summary>
    public static IReadOnlyList<string> DiagnosticSeverities { get; } = ["none", "silent", "suggestion", "warning", "error", "default"];

    /// <summary>A sample value for the options that take free text (declared before <see cref="All"/>, which uses it).</summary>
    private static readonly Dictionary<string, string> OptionExamples = new(StringComparer.OrdinalIgnoreCase)
    {
        ["additional_string_formatting_methods"] = "M:Bookstore.Text.Format",
        ["disallowed_symbol_names"] = "Sell|M:Bookstore.Shop.Close",
        ["output_kind"] = "ConsoleApplication, DynamicallyLinkedLibrary",
        ["required_modifiers"] = "static",
        ["additional_required_suffixes"] = "T:Bookstore.IShelf->Shelf",
        ["additional_required_generic_interfaces"] = "T:Bookstore.IShelf->T:System.Collections.Generic.IEnumerable`1",
        ["analyzed_symbol_kinds"] = "Namespace, NamedType, Method",
        ["additional_use_results_methods"] = "M:Bookstore.Shop.TryOpen",
        ["allowed_suffixes"] = "Info|Ex",
        ["additional_enum_none_names"] = "Unknown|Unset",
        ["enumeration_methods"] = "M:Bookstore.Books.Enumerate",
        ["linq_chain_methods"] = "M:Bookstore.Books.Sorted",
        ["max_interprocedural_method_call_chain"] = "3",
        ["max_interprocedural_lambda_or_local_function_call_chain"] = "3",
        ["sufficient_IterationCount_for_weak_KDF_algorithm"] = "100000",
        ["additional_inheritance_excluded_symbol_names"] = "N:Bookstore.Generated.*",
    };

    public static string CategoryTitle(EditorConfigCategory category) => category switch
    {
        EditorConfigCategory.General => "Every editor",
        EditorConfigCategory.DotnetFormatting => ".NET formatting",
        EditorConfigCategory.CSharpFormatting => "C# formatting",
        EditorConfigCategory.DotnetStyle => ".NET code style",
        EditorConfigCategory.CSharpStyle => "C# code style",
        EditorConfigCategory.Analyzers => "Analyzer severities",
        EditorConfigCategory.AnalyzerOptions => "Analyzer options",
        _ => category.ToString(),
    };

    public static IReadOnlyList<EditorConfigRule> All { get; } = Build();

    private static readonly Dictionary<string, EditorConfigRule> ByKey = All.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);

    public static EditorConfigRule? Find(string key)
    {
        key = key.Trim();
        if (ByKey.TryGetValue(key, out var rule))
        {
            return rule;
        }

        // dotnet_code_quality.CA1062.api_surface: the option of one rule, described by dotnet_code_quality.api_surface.
        var parts = key.Split('.');
        if (parts.Length == 3 && parts[0].Equals("dotnet_code_quality", StringComparison.OrdinalIgnoreCase)
            && ByKey.TryGetValue($"dotnet_code_quality.{parts[2]}", out var general))
        {
            var id = parts[1].ToUpperInvariant();
            return general with { Key = $"dotnet_code_quality.{id}.{parts[2]}", Title = $"{id}: {general.Title}" };
        }

        return null;
    }

    /// <summary>The Microsoft page of a CA, IDE, CS or IL rule, or null.</summary>
    public static string? DocsUrl(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length < 3 || !id.All(char.IsLetterOrDigit))
        {
            return null;
        }

        var lower = id.ToLowerInvariant();
        return lower switch
        {
            _ when lower.StartsWith("ca", StringComparison.Ordinal) => $"https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/{lower}",
            _ when lower.StartsWith("ide", StringComparison.Ordinal) => $"https://learn.microsoft.com/dotnet/fundamentals/code-analysis/style-rules/{lower}",
            _ when lower.StartsWith("il", StringComparison.Ordinal) => $"https://learn.microsoft.com/dotnet/core/deploying/single-file/warnings/{lower}",
            _ when lower.StartsWith("cs", StringComparison.Ordinal) => $"https://learn.microsoft.com/dotnet/csharp/misc/{lower}",
            _ => null,
        };
    }

    public static string DiagnosticKey(string id) => $"dotnet_diagnostic.{id.Trim()}.severity";

    /// <summary>The ID of a <c>dotnet_diagnostic.ID.severity</c> key, or null.</summary>
    public static string? DiagnosticIdOf(string key)
    {
        const string prefix = "dotnet_diagnostic.";
        const string suffix = ".severity";
        return key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && key.Length > prefix.Length + suffix.Length
            ? key[prefix.Length..^suffix.Length].ToUpperInvariant()
            : null;
    }

    public static string SeverityHelp =>
        "none: off · silent: only the quick fix, nothing shown · suggestion: dots under the code, a message in the Error List · " +
        "warning: a build warning · error: the build fails. The code-style (IDE) rules only show in the build with " +
        "<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild> in the project.";

    private static Dictionary<string, string> Ex(params (string Value, string Code)[] examples) =>
        examples.ToDictionary(e => e.Value, e => e.Code.Trim('\n', '\r'), StringComparer.Ordinal);

    private static EditorConfigRule Flag(string key, EditorConfigCategory category, string title, string description, bool @default, string? id,
        string whenTrue, string whenFalse) =>
        new(key, category, title, description, Bool, @default ? "true" : "false", id, Ex(("true", whenTrue), ("false", whenFalse)));

    private static EditorConfigRule Choice(string key, EditorConfigCategory category, string title, string description, string[] values, string? @default,
        string? id, params (string Value, string Code)[] examples) =>
        new(key, category, title, description, values, @default, id, Ex(examples));

    private static EditorConfigRule Analyzer(string id, string title, string description, string? example = null) =>
        new(DiagnosticKey(id), EditorConfigCategory.Analyzers, $"{id} {title}", description, DiagnosticSeverities, null, id,
            example is null ? Ex() : Ex(("*", example)));

    private static List<EditorConfigRule> Build()
    {
        const EditorConfigCategory G = EditorConfigCategory.General;
        const EditorConfigCategory DF = EditorConfigCategory.DotnetFormatting;
        const EditorConfigCategory CF = EditorConfigCategory.CSharpFormatting;
        const EditorConfigCategory DS = EditorConfigCategory.DotnetStyle;
        const EditorConfigCategory CS = EditorConfigCategory.CSharpStyle;

        var rules = new List<EditorConfigRule>
        {
            // ---------------------------------------------------------------- every editor
            Choice("indent_style", G, "Indent with", "Spaces or tab characters for indentation.", ["space", "tab"], null, null,
                ("space", "class Book\n{\n····public string Title { get; set; }\n}"),
                ("tab", "class Book\n{\n→   public string Title { get; set; }\n}")),
            new("indent_size", G, "Indent size", "Columns per indentation level, or tab to use tab_width.", ["4", "2", "8", "tab"], null, null,
                Ex(("4", "if (inStock)\n{\n    Sell(book);\n}"), ("2", "if (inStock)\n{\n  Sell(book);\n}"))) { FreeText = true },
            new("tab_width", G, "Tab width", "Columns a tab character takes. Defaults to indent_size.", ["4", "2", "8"], null, null, Ex()) { FreeText = true },
            Choice("end_of_line", G, "Line endings", "The line ending new lines get: lf (Linux, macOS, git's usual), crlf (Windows) or cr.", ["lf", "crlf", "cr"], null, null),
            Choice("charset", G, "Character set", "The encoding files are saved in. utf-8-bom adds the byte order mark Visual Studio used to write.",
                ["utf-8", "utf-8-bom", "latin1", "utf-16be", "utf-16le"], null, null),
            Flag("trim_trailing_whitespace", G, "Trim trailing spaces", "Removes spaces and tabs at the end of lines when saving.", false, null,
                "var title = \"Dune\";", "var title = \"Dune\";····"),
            Flag("insert_final_newline", G, "New line at the end", "Ends the file with a line break when saving.", false, null,
                "}\n⏎", "}"),

            Flag("generated_code", G, "Generated code", "Marks the files as generated: the analyzers and code style rules leave them alone. Usually in a section such as [*.{g,generated,designer}.cs].", false, null,
                "// Bookstore.g.cs: no warnings", "// Bookstore.cs: checked as usual"),

            // ---------------------------------------------------------------- .NET formatting
            Flag("dotnet_sort_system_directives_first", DF, "System usings first", "Sorts the System.* usings before the others when usings are sorted.", true, "IDE0055",
                "using System;\nusing System.Linq;\nusing Bookstore.Data;", "using Bookstore.Data;\nusing System;\nusing System.Linq;"),
            Flag("dotnet_separate_import_directive_groups", DF, "Blank line between using groups", "Puts a blank line between groups of usings with different roots.", false, "IDE0055",
                "using System;\nusing System.Linq;\n\nusing Bookstore.Data;", "using System;\nusing System.Linq;\nusing Bookstore.Data;"),
            new("file_header_template", DF, "File header", "The comment every file starts with (IDE0073 adds it). {fileName} is replaced by the file's name; \\n starts a new line; unset turns it off.",
                ["unset", "Copyright (c) Bookstore. All rights reserved."], null, "IDE0073",
                Ex(("*", "// Copyright (c) Bookstore. All rights reserved.\n\nnamespace Bookstore;"))) { FreeText = true },
            Choice("dotnet_style_operator_placement_when_wrapping", DF, "Operator when wrapping", "Whether a wrapped binary operator starts the next line or ends the line before.",
                ["beginning_of_line", "end_of_line"], "beginning_of_line", null,
                ("beginning_of_line", "var total = price\n    + shipping\n    + tax;"), ("end_of_line", "var total = price +\n    shipping +\n    tax;")),

            // ---------------------------------------------------------------- C# formatting: new lines
            new("csharp_new_line_before_open_brace", CF, "Brace on its own line", "Which blocks put the { on a new line: all, none, or a list such as types,methods,properties,accessors,control_blocks,lambdas,object_collection_array_initializers.",
                ["all", "none", "types,methods,properties,accessors,control_blocks"], "all", "IDE0055",
                Ex(("all", "void Sell(Book book)\n{\n    if (book.InStock)\n    {\n        Ship(book);\n    }\n}"),
                   ("none", "void Sell(Book book) {\n    if (book.InStock) {\n        Ship(book);\n    }\n}"))) { FreeText = true },
            Flag("csharp_new_line_before_else", CF, "else on a new line", "Puts else on its own line.", true, "IDE0055",
                "if (inStock)\n{\n    Sell();\n}\nelse\n{\n    Order();\n}", "if (inStock)\n{\n    Sell();\n} else\n{\n    Order();\n}"),
            Flag("csharp_new_line_before_catch", CF, "catch on a new line", "Puts catch on its own line.", true, "IDE0055",
                "try\n{\n    Load();\n}\ncatch (IOException)\n{\n}", "try\n{\n    Load();\n} catch (IOException)\n{\n}"),
            Flag("csharp_new_line_before_finally", CF, "finally on a new line", "Puts finally on its own line.", true, "IDE0055",
                "try\n{\n    Load();\n}\nfinally\n{\n    Close();\n}", "try\n{\n    Load();\n} finally\n{\n    Close();\n}"),
            Flag("csharp_new_line_before_members_in_object_initializers", CF, "Object initializer members on new lines", "One member per line in object initializers.", true, "IDE0055",
                "var book = new Book\n{\n    Title = \"Dune\",\n    Pages = 412,\n};", "var book = new Book\n{\n    Title = \"Dune\", Pages = 412,\n};"),
            Flag("csharp_new_line_before_members_in_anonymous_types", CF, "Anonymous type members on new lines", "One member per line in anonymous types.", true, "IDE0055",
                "var row = new\n{\n    Title = \"Dune\",\n    Pages = 412,\n};", "var row = new\n{\n    Title = \"Dune\", Pages = 412,\n};"),
            Flag("csharp_new_line_between_query_expression_clauses", CF, "Query clauses on new lines", "One LINQ query clause per line.", true, "IDE0055",
                "var cheap = from b in books\n            where b.Price < 10\n            select b;", "var cheap = from b in books where b.Price < 10 select b;"),

            // ---------------------------------------------------------------- C# formatting: indentation
            Flag("csharp_indent_case_contents", CF, "Indent case contents", "Indents the statements under a case label.", true, "IDE0055",
                "case Genre.Poetry:\n    Shelve(book);\n    break;", "case Genre.Poetry:\nShelve(book);\nbreak;"),
            Flag("csharp_indent_switch_labels", CF, "Indent switch labels", "Indents the case labels inside switch.", true, "IDE0055",
                "switch (genre)\n{\n    case Genre.Poetry:\n        break;\n}", "switch (genre)\n{\ncase Genre.Poetry:\n    break;\n}"),
            Choice("csharp_indent_labels", CF, "Indent goto labels", "Where goto labels go.", ["one_less_than_current", "flush_left", "no_change"], "one_less_than_current", "IDE0055",
                ("one_less_than_current", "    {\n    retry:\n        Load();\n    }"), ("flush_left", "    {\nretry:\n        Load();\n    }")),
            Flag("csharp_indent_block_contents", CF, "Indent block contents", "Indents the statements inside braces.", true, "IDE0055",
                "{\n    Sell(book);\n}", "{\nSell(book);\n}"),
            Flag("csharp_indent_braces", CF, "Indent braces", "Indents the braces themselves (Whitesmiths style).", false, "IDE0055",
                "if (inStock)\n    {\n    Sell(book);\n    }", "if (inStock)\n{\n    Sell(book);\n}"),
            Flag("csharp_indent_case_contents_when_block", CF, "Indent a case block", "Indents a { } block that follows a case label.", true, "IDE0055",
                "case Genre.Poetry:\n    {\n        Shelve(book);\n        break;\n    }", "case Genre.Poetry:\n{\n    Shelve(book);\n    break;\n}"),

            // ---------------------------------------------------------------- C# formatting: spacing
            Flag("csharp_space_after_cast", CF, "Space after a cast", "A space between a cast and the value.", false, "IDE0055", "var pages = (int) total;", "var pages = (int)total;"),
            Flag("csharp_space_after_keywords_in_control_flow_statements", CF, "Space after if, for, while", "A space after the keyword of if, for, foreach, while, switch...", true, "IDE0055",
                "if (inStock)\nforeach (var book in books)", "if(inStock)\nforeach(var book in books)"),
            new("csharp_space_between_parentheses", CF, "Spaces inside parentheses", "Spaces inside the parentheses of control_flow_statements, expressions or type_casts (a list), or false.",
                ["false", "control_flow_statements", "expressions", "type_casts"], "false", "IDE0055",
                Ex(("false", "if (inStock)\nvar x = (price + tax) * 2;"), ("control_flow_statements", "if ( inStock )"), ("expressions", "var x = ( price + tax ) * 2;"), ("type_casts", "var pages = ( int )total;"))) { FreeText = true },
            Flag("csharp_space_before_colon_in_inheritance_clause", CF, "Space before : in base types", "A space before the colon of a base type or interface list.", true, "IDE0055",
                "class Novel : Book", "class Novel: Book"),
            Flag("csharp_space_after_colon_in_inheritance_clause", CF, "Space after : in base types", "A space after the colon of a base type or interface list.", true, "IDE0055",
                "class Novel : Book", "class Novel :Book"),
            Choice("csharp_space_around_binary_operators", CF, "Spaces around operators", "Spaces around binary operators: before_and_after, none, or ignore what is there.",
                ["before_and_after", "none", "ignore"], "before_and_after", "IDE0055",
                ("before_and_after", "var total = price + tax;"), ("none", "var total = price+tax;"), ("ignore", "var total = price+ tax;")),
            Flag("csharp_space_between_method_declaration_parameter_list_parentheses", CF, "Spaces inside a method's ( )", "Spaces inside the parentheses of a method declaration's parameters.", false, "IDE0055",
                "void Sell( Book book, int copies )", "void Sell(Book book, int copies)"),
            Flag("csharp_space_between_method_call_parameter_list_parentheses", CF, "Spaces inside a call's ( )", "Spaces inside the parentheses of a call's arguments.", false, "IDE0055",
                "Sell( book, 2 );", "Sell(book, 2);"),
            Flag("csharp_space_between_method_call_name_and_opening_parenthesis", CF, "Space before a call's (", "A space between a method's name and the ( of a call.", false, "IDE0055",
                "Sell (book);", "Sell(book);"),
            Flag("csharp_space_between_method_declaration_name_and_open_parenthesis", CF, "Space before a declaration's (", "A space between a method's name and the ( of its declaration.", false, "IDE0055",
                "void Sell (Book book)", "void Sell(Book book)"),
            Flag("csharp_space_after_comma", CF, "Space after a comma", "A space after each comma.", true, "IDE0055", "Sell(book, 2);", "Sell(book,2);"),
            Flag("csharp_space_before_comma", CF, "Space before a comma", "A space before each comma.", false, "IDE0055", "Sell(book , 2);", "Sell(book, 2);"),
            Flag("csharp_space_after_dot", CF, "Space after a dot", "A space after the dot of a member access.", false, "IDE0055", "book. Title", "book.Title"),
            Flag("csharp_space_after_semicolon_in_for_statement", CF, "Space after ; in for", "A space after each semicolon of a for statement.", true, "IDE0055",
                "for (var i = 0; i < 10; i++)", "for (var i = 0;i < 10;i++)"),
            Flag("csharp_space_before_open_square_brackets", CF, "Space before [", "A space before the [ of an array or indexer.", false, "IDE0055", "var first = books [0];", "var first = books[0];"),
            Flag("csharp_space_between_square_brackets", CF, "Spaces inside [ ]", "Spaces inside non-empty square brackets.", false, "IDE0055", "var first = books[ 0 ];", "var first = books[0];"),
            Flag("csharp_space_around_declaration_statements", CF, "Keep extra spaces in declarations", "false removes extra spaces in declarations; true leaves them.", false, "IDE0055",
                "int    pages   = 412;", "int pages = 412;"),

            Flag("csharp_space_before_dot", CF, "Space before a dot", "A space before the dot of a member access.", false, "IDE0055", "book .Title", "book.Title"),
            Flag("csharp_space_before_semicolon_in_for_statement", CF, "Space before ; in for", "A space before each semicolon of a for statement.", false, "IDE0055",
                "for (var i = 0 ; i < 10 ; i++)", "for (var i = 0; i < 10; i++)"),
            Flag("csharp_space_between_empty_square_brackets", CF, "Space inside empty [ ]", "A space inside empty square brackets.", false, "IDE0055", "var shelves = new int[ ] { 1, 2 };", "var shelves = new int[] { 1, 2 };"),
            Flag("csharp_space_between_method_call_empty_parameter_list_parentheses", CF, "Space inside an empty call ( )", "A space inside the parentheses of a call without arguments.", false, "IDE0055",
                "Restock( );", "Restock();"),
            Flag("csharp_space_between_method_declaration_empty_parameter_list_parentheses", CF, "Space inside an empty declaration ( )", "A space inside the parentheses of a method without parameters.", false, "IDE0055",
                "void Restock( )", "void Restock()"),

            // ---------------------------------------------------------------- C# formatting: wrapping and usings
            Flag("csharp_preserve_single_line_statements", CF, "Keep statements on one line", "Leaves several statements on one line as they are.", true, "IDE0055",
                "var a = 1; var b = 2;", "var a = 1;\nvar b = 2;"),
            Flag("csharp_preserve_single_line_blocks", CF, "Keep one-line blocks", "Leaves a block written on one line as it is.", true, "IDE0055",
                "public string Title { get; set; }", "public string Title\n{\n    get; set;\n}"),
            Choice("csharp_using_directive_placement", CS, "Where usings go", "Usings outside or inside the namespace.", ["outside_namespace", "inside_namespace"], "outside_namespace", "IDE0065",
                ("outside_namespace", "using System;\n\nnamespace Bookstore\n{\n}"), ("inside_namespace", "namespace Bookstore\n{\n    using System;\n}")),

            // ---------------------------------------------------------------- .NET code style
            Flag("dotnet_style_qualification_for_field", DS, "this. for fields", "Whether fields are written with this.", false, "IDE0003",
                "this.title = title;", "title = value;"),
            Flag("dotnet_style_qualification_for_property", DS, "this. for properties", "Whether properties are written with this.", false, "IDE0003",
                "this.Title = \"Dune\";", "Title = \"Dune\";"),
            Flag("dotnet_style_qualification_for_method", DS, "this. for methods", "Whether methods are called with this.", false, "IDE0003",
                "this.Sell(book);", "Sell(book);"),
            Flag("dotnet_style_qualification_for_event", DS, "this. for events", "Whether events are written with this.", false, "IDE0003",
                "this.Sold += OnSold;", "Sold += OnSold;"),
            Flag("dotnet_style_predefined_type_for_locals_parameters_members", DS, "int, string instead of Int32, String", "Keywords for the built-in types in declarations.", true, "IDE0049",
                "private int _pages;\nstring Title(string name)", "private Int32 _pages;\nString Title(String name)"),
            Flag("dotnet_style_predefined_type_for_member_access", DS, "int.Parse instead of Int32.Parse", "Keywords for the built-in types when calling their members.", true, "IDE0049",
                "var pages = int.Parse(text);", "var pages = Int32.Parse(text);"),
            Choice("dotnet_style_require_accessibility_modifiers", DS, "Accessibility modifiers", "When private, public... must be written.",
                ["for_non_interface_members", "always", "never", "omit_if_default"], "for_non_interface_members", "IDE0040",
                ("for_non_interface_members", "class Book\n{\n    private int _pages;\n}"), ("always", "internal class Book\n{\n    private int _pages;\n}"),
                ("omit_if_default", "class Book\n{\n    int _pages;\n}"), ("never", "class Book\n{\n    int _pages;\n}")),
            Flag("dotnet_style_readonly_field", DS, "readonly fields", "Fields only set in the constructor are made readonly.", true, "IDE0044",
                "private readonly List<Book> _books = [];", "private List<Book> _books = [];"),
            Choice("dotnet_style_parentheses_in_arithmetic_binary_operators", DS, "Parentheses in arithmetic", "Parentheses that make the order of * + - / clear.",
                ["always_for_clarity", "never_if_unnecessary"], "always_for_clarity", "IDE0047",
                ("always_for_clarity", "var total = price + (tax * rate);"), ("never_if_unnecessary", "var total = price + tax * rate;")),
            Choice("dotnet_style_parentheses_in_relational_binary_operators", DS, "Parentheses in comparisons", "Parentheses around < > <= >= is as ==.",
                ["always_for_clarity", "never_if_unnecessary"], "always_for_clarity", "IDE0047",
                ("always_for_clarity", "var cheap = (price < 10) == onSale;"), ("never_if_unnecessary", "var cheap = price < 10 == onSale;")),
            Choice("dotnet_style_parentheses_in_other_binary_operators", DS, "Parentheses in && || ??", "Parentheses around && || ?? when mixed.",
                ["always_for_clarity", "never_if_unnecessary"], "always_for_clarity", "IDE0047",
                ("always_for_clarity", "var sell = inStock || (onOrder && paid);"), ("never_if_unnecessary", "var sell = inStock || onOrder && paid;")),
            Choice("dotnet_style_parentheses_in_other_operators", DS, "Other parentheses", "Parentheses around other expressions.",
                ["never_if_unnecessary", "always_for_clarity"], "never_if_unnecessary", "IDE0047",
                ("never_if_unnecessary", "var title = book.Title;"), ("always_for_clarity", "var title = (book.Title);")),
            Flag("dotnet_style_object_initializer", DS, "Object initializers", "new Book { Title = ... } instead of setting the properties one by one.", true, "IDE0017",
                "var book = new Book { Title = \"Dune\" };", "var book = new Book();\nbook.Title = \"Dune\";"),
            Flag("dotnet_style_collection_initializer", DS, "Collection initializers", "new List<string> { ... } instead of Add calls.", true, "IDE0028",
                "var tags = new List<string> { \"sci-fi\", \"classic\" };", "var tags = new List<string>();\ntags.Add(\"sci-fi\");\ntags.Add(\"classic\");"),
            Choice("dotnet_style_prefer_collection_expression", DS, "Collection expressions [ ]", "[\"a\", \"b\"] instead of new[] { ... } or new List<T> { ... } (C# 12).",
                ["when_types_loosely_match", "when_types_exactly_match", "never"], "when_types_loosely_match", "IDE0300",
                ("when_types_loosely_match", "List<string> tags = [\"sci-fi\", \"classic\"];\nIEnumerable<int> ids = [1, 2];"),
                ("when_types_exactly_match", "List<string> tags = [\"sci-fi\", \"classic\"];\nIEnumerable<int> ids = new[] { 1, 2 };"),
                ("never", "var tags = new List<string> { \"sci-fi\", \"classic\" };")),
            Flag("dotnet_style_explicit_tuple_names", DS, "Tuple names", "item.Title instead of item.Item1 when the tuple has names.", true, "IDE0033",
                "(string Title, int Pages) book = (\"Dune\", 412);\nvar title = book.Title;", "(string Title, int Pages) book = (\"Dune\", 412);\nvar title = book.Item1;"),
            Flag("dotnet_style_prefer_inferred_tuple_names", DS, "Inferred tuple names", "(title, pages) instead of (title: title, pages: pages).", true, "IDE0037",
                "var book = (title, pages);", "var book = (title: title, pages: pages);"),
            Flag("dotnet_style_prefer_inferred_anonymous_type_member_names", DS, "Inferred anonymous names", "new { book.Title } instead of new { Title = book.Title }.", true, "IDE0037",
                "var row = new { book.Title };", "var row = new { Title = book.Title };"),
            Flag("dotnet_style_prefer_auto_properties", DS, "Auto-properties", "{ get; } instead of a property over a private field.", true, "IDE0032",
                "public string Title { get; }", "private readonly string _title;\npublic string Title => _title;"),
            Flag("dotnet_style_prefer_conditional_expression_over_assignment", DS, "?: for assignments", "x = c ? a : b instead of an if/else that assigns.", true, "IDE0045",
                "var label = inStock ? \"Buy\" : \"Order\";", "string label;\nif (inStock)\n    label = \"Buy\";\nelse\n    label = \"Order\";"),
            Flag("dotnet_style_prefer_conditional_expression_over_return", DS, "?: for returns", "return c ? a : b instead of an if/else that returns.", true, "IDE0046",
                "return inStock ? \"Buy\" : \"Order\";", "if (inStock)\n    return \"Buy\";\nelse\n    return \"Order\";"),
            Flag("dotnet_style_prefer_compound_assignment", DS, "Compound assignments", "total += price instead of total = total + price.", true, "IDE0054",
                "total += price;", "total = total + price;"),
            Flag("dotnet_style_prefer_simplified_interpolation", DS, "Simple interpolation", "$\"{price:C}\" instead of $\"{price.ToString(\"C\")}\".", true, "IDE0071",
                "var text = $\"{price:C}\";", "var text = $\"{price.ToString(\"C\")}\";"),
            Flag("dotnet_style_prefer_simplified_boolean_expressions", DS, "Simple conditions", "inStock instead of inStock ? true : false.", true, "IDE0075",
                "var sell = inStock && paid;", "var sell = inStock ? paid : false;"),
            Flag("dotnet_style_coalesce_expression", DS, "?? instead of null checks", "a ?? b instead of a != null ? a : b.", true, "IDE0029",
                "var title = book.Title ?? \"Untitled\";", "var title = book.Title != null ? book.Title : \"Untitled\";"),
            Flag("dotnet_style_null_propagation", DS, "?. instead of null checks", "book?.Title instead of book != null ? book.Title : null.", true, "IDE0031",
                "var title = book?.Title;", "var title = book != null ? book.Title : null;"),
            Flag("dotnet_style_prefer_is_null_check_over_reference_equality_method", DS, "is null instead of ReferenceEquals", "book is null instead of ReferenceEquals(book, null).", true, "IDE0041",
                "if (book is null)", "if (ReferenceEquals(book, null))"),
            Choice("dotnet_style_prefer_foreach_explicit_cast_in_source", DS, "Explicit cast in foreach", "Whether a foreach that casts each item writes the cast.",
                ["when_strongly_typed", "always"], "when_strongly_typed", "IDE0220",
                ("when_strongly_typed", "foreach (Novel novel in books.Cast<Novel>())"), ("always", "foreach (Novel novel in books)")),
            Flag("dotnet_prefer_system_hash_code", DS, "System.HashCode in GetHashCode", "Generated GetHashCode uses HashCode.Combine(...) instead of hand-written arithmetic.", true, "IDE0070",
                "public override int GetHashCode() => HashCode.Combine(Title, Isbn);",
                "public override int GetHashCode() => Title.GetHashCode() * -1521134295 + Isbn.GetHashCode();"),
            Flag("dotnet_style_prefer_non_hidden_explicit_cast_in_source", DS, "Visible casts in foreach", "Shows the explicit cast a foreach does on each item, instead of leaving it hidden.", true, "IDE0220",
                "foreach (var item in list)\n{\n    var book = (Book)item;\n}", "foreach (Book book in list) // hidden cast"),
            Flag("dotnet_style_namespace_match_folder", DS, "Namespace matches the folder", "The namespace follows the folder the file is in.", true, "IDE0130",
                "// Bookstore/Data/BookRepository.cs\nnamespace Bookstore.Data;", "// Bookstore/Data/BookRepository.cs\nnamespace Bookstore;"),
            Choice("dotnet_code_quality_unused_parameters", DS, "Unused parameters", "Which methods are checked for parameters they don't use.", ["all", "non_public"], "all", "IDE0060",
                ("all", "public void Sell(Book book, int copies) // copies isn't used\n{\n    Ship(book);\n}")),
            Flag("dotnet_style_allow_multiple_blank_lines_experimental", DS, "Several blank lines", "false flags two or more blank lines in a row.", true, "IDE2000",
                "var a = 1;\n\n\nvar b = 2;", "var a = 1;\n\nvar b = 2;"),
            Flag("dotnet_style_allow_statement_immediately_after_block_experimental", DS, "Statement right after a block", "false asks for a blank line after a } before the next statement.", true, "IDE2003",
                "if (inStock)\n{\n    Sell();\n}\nShip();", "if (inStock)\n{\n    Sell();\n}\n\nShip();"),
            new("dotnet_remove_unnecessary_suppression_exclusions", DS, "Suppressions to keep", "IDs (comma list), categories (category: Style) or all, that IDE0079 never reports as unneeded; none checks every suppression.",
                ["none", "all"], "none", "IDE0079", Ex()) { FreeText = true },

            // ---------------------------------------------------------------- C# code style
            Flag("csharp_style_var_for_built_in_types", CS, "var for built-in types", "var instead of int, string, bool...", false, "IDE0007",
                "var pages = 412;", "int pages = 412;"),
            Flag("csharp_style_var_when_type_is_apparent", CS, "var when the type is obvious", "var when the type shows on the right: new Book(), (Book)x.", false, "IDE0007",
                "var book = new Book();", "Book book = new Book();"),
            Flag("csharp_style_var_elsewhere", CS, "var everywhere else", "var for the other declarations.", false, "IDE0007",
                "var books = repository.FindAll();", "List<Book> books = repository.FindAll();"),
            Choice("csharp_style_expression_bodied_methods", CS, "=> for methods", "Methods written as => expression.", ["false", "true", "when_on_single_line"], "false", "IDE0022",
                ("true", "public int Total() => Price + Tax;"), ("false", "public int Total()\n{\n    return Price + Tax;\n}")),
            Choice("csharp_style_expression_bodied_constructors", CS, "=> for constructors", "Constructors written as => expression.", ["false", "true", "when_on_single_line"], "false", "IDE0021",
                ("true", "public Book(string title) => Title = title;"), ("false", "public Book(string title)\n{\n    Title = title;\n}")),
            Choice("csharp_style_expression_bodied_operators", CS, "=> for operators", "Operators written as => expression.", ["false", "true", "when_on_single_line"], "false", "IDE0023",
                ("true", "public static Money operator +(Money a, Money b) => new(a.Value + b.Value);"),
                ("false", "public static Money operator +(Money a, Money b)\n{\n    return new(a.Value + b.Value);\n}")),
            Choice("csharp_style_expression_bodied_properties", CS, "=> for properties", "Read-only properties written as => expression.", ["true", "false", "when_on_single_line"], "true", "IDE0025",
                ("true", "public int Total => Price + Tax;"), ("false", "public int Total\n{\n    get { return Price + Tax; }\n}")),
            Choice("csharp_style_expression_bodied_indexers", CS, "=> for indexers", "Indexers written as => expression.", ["true", "false", "when_on_single_line"], "true", "IDE0026",
                ("true", "public Book this[int i] => _books[i];"), ("false", "public Book this[int i]\n{\n    get { return _books[i]; }\n}")),
            Choice("csharp_style_expression_bodied_accessors", CS, "=> for get and set", "Accessors written as => expression.", ["true", "false", "when_on_single_line"], "true", "IDE0027",
                ("true", "public string Title\n{\n    get => _title;\n    set => _title = value;\n}"), ("false", "public string Title\n{\n    get { return _title; }\n    set { _title = value; }\n}")),
            Choice("csharp_style_expression_bodied_lambdas", CS, "=> for lambdas", "Lambdas written as an expression instead of a block.", ["true", "false", "when_on_single_line"], "true", "IDE0053",
                ("true", "Func<Book, int> pages = b => b.Pages;"), ("false", "Func<Book, int> pages = b => { return b.Pages; };")),
            Choice("csharp_style_expression_bodied_local_functions", CS, "=> for local functions", "Local functions written as => expression.", ["false", "true", "when_on_single_line"], "false", "IDE0061",
                ("true", "int Twice(int x) => x * 2;"), ("false", "int Twice(int x)\n{\n    return x * 2;\n}")),
            Flag("csharp_style_pattern_matching_over_as_with_null_check", CS, "is Book b instead of as", "Pattern matching instead of as followed by a null check.", true, "IDE0019",
                "if (item is Book book)\n{\n    Sell(book);\n}", "var book = item as Book;\nif (book != null)\n{\n    Sell(book);\n}"),
            Flag("csharp_style_pattern_matching_over_is_with_cast_check", CS, "is Book b instead of is + cast", "Pattern matching instead of is followed by a cast.", true, "IDE0020",
                "if (item is Book book)\n{\n    Sell(book);\n}", "if (item is Book)\n{\n    Sell((Book)item);\n}"),
            Flag("csharp_style_prefer_switch_expression", CS, "switch expressions", "x switch { ... } instead of a switch statement that assigns or returns.", true, "IDE0066",
                "var shelf = genre switch\n{\n    Genre.Poetry => \"P\",\n    _ => \"G\",\n};", "string shelf;\nswitch (genre)\n{\n    case Genre.Poetry: shelf = \"P\"; break;\n    default: shelf = \"G\"; break;\n}"),
            Flag("csharp_style_prefer_pattern_matching", CS, "Patterns in conditions", "x is > 0 and < 10 instead of x > 0 && x < 10.", true, "IDE0078",
                "if (pages is > 100 and < 500)", "if (pages > 100 && pages < 500)"),
            Flag("csharp_style_prefer_not_pattern", CS, "is not", "x is not null instead of !(x is null).", true, "IDE0083",
                "if (book is not null)", "if (!(book is null))"),
            Flag("csharp_style_prefer_extended_property_pattern", CS, "Nested property patterns", "{ Author.Name: \"Herbert\" } instead of { Author: { Name: \"Herbert\" } }.", true, "IDE0170",
                "if (book is { Author.Name: \"Herbert\" })", "if (book is { Author: { Name: \"Herbert\" } })"),
            Flag("csharp_style_inlined_variable_declaration", CS, "out var", "Declares out variables in the call.", true, "IDE0018",
                "if (int.TryParse(text, out var pages))", "int pages;\nif (int.TryParse(text, out pages))"),
            Flag("csharp_prefer_simple_default_expression", CS, "default instead of default(T)", "default when the type is known.", true, "IDE0034",
                "CancellationToken token = default;", "CancellationToken token = default(CancellationToken);"),
            Flag("csharp_style_deconstructed_variable_declaration", CS, "Deconstruction", "var (title, pages) = book; instead of using .Item1/.Item2.", true, "IDE0042",
                "var (title, pages) = GetBook();", "var book = GetBook();\nvar title = book.Item1;"),
            Flag("csharp_style_prefer_index_operator", CS, "^1 for the last item", "books[^1] instead of books[books.Length - 1].", true, "IDE0056",
                "var last = books[^1];", "var last = books[books.Length - 1];"),
            Flag("csharp_style_prefer_range_operator", CS, ".. for slices", "text[1..] instead of text.Substring(1).", true, "IDE0057",
                "var rest = title[1..];", "var rest = title.Substring(1);"),
            Flag("csharp_style_implicit_object_creation_when_type_is_apparent", CS, "new() when the type is known", "Book book = new(); (target-typed new).", true, "IDE0090",
                "private readonly List<Book> _books = new();", "private readonly List<Book> _books = new List<Book>();"),
            Flag("csharp_style_prefer_null_check_over_type_check", CS, "is not null instead of is object", "A null check instead of a type check against object.", true, "IDE0150",
                "if (book is not null)", "if (book is object)"),
            Flag("csharp_style_prefer_tuple_swap", CS, "Swap with a tuple", "(a, b) = (b, a) instead of a temporary variable.", true, "IDE0180",
                "(first, second) = (second, first);", "var temp = first;\nfirst = second;\nsecond = temp;"),
            Flag("csharp_style_prefer_utf8_string_literals", CS, "\"...\"u8 literals", "\"text\"u8 instead of a byte array of the UTF-8 bytes.", true, "IDE0230",
                "ReadOnlySpan<byte> ok = \"OK\"u8;", "ReadOnlySpan<byte> ok = new byte[] { 0x4F, 0x4B };"),
            Flag("csharp_style_throw_expression", CS, "throw expressions", "?? throw instead of an if that throws.", true, "IDE0016",
                "_title = title ?? throw new ArgumentNullException(nameof(title));", "if (title == null)\n    throw new ArgumentNullException(nameof(title));\n_title = title;"),
            Flag("csharp_style_conditional_delegate_call", CS, "?.Invoke for delegates", "Sold?.Invoke(...) instead of a null check before the call.", true, "IDE1005",
                "Sold?.Invoke(this, EventArgs.Empty);", "if (Sold != null)\n{\n    Sold(this, EventArgs.Empty);\n}"),
            Flag("csharp_style_prefer_local_over_anonymous_function", CS, "Local functions over lambdas", "A local function instead of a lambda stored in a variable.", true, "IDE0039",
                "int Twice(int x) => x * 2;", "Func<int, int> twice = x => x * 2;"),
            Choice("csharp_prefer_braces", CS, "Braces for if, for, while", "Whether one-statement blocks need { }.", ["true", "false", "when_multiline"], "true", "IDE0011",
                ("true", "if (inStock)\n{\n    Sell(book);\n}"), ("false", "if (inStock)\n    Sell(book);"), ("when_multiline", "if (inStock) Sell(book);\n\nif (inStock)\n{\n    Sell(book,\n        copies);\n}")),
            Flag("csharp_prefer_simple_using_statement", CS, "using declarations", "using var x = ...; instead of a using block.", true, "IDE0063",
                "using var stream = File.OpenRead(path);\nLoad(stream);", "using (var stream = File.OpenRead(path))\n{\n    Load(stream);\n}"),
            Choice("csharp_style_namespace_declarations", CS, "File-scoped namespaces", "namespace X; (one level less of indent) or namespace X { }.", ["block_scoped", "file_scoped"], "block_scoped", "IDE0161",
                ("file_scoped", "namespace Bookstore;\n\npublic class Book\n{\n}"), ("block_scoped", "namespace Bookstore\n{\n    public class Book\n    {\n    }\n}")),
            Flag("csharp_style_prefer_method_group_conversion", CS, "Method groups", "books.Select(Format) instead of books.Select(b => Format(b)).", true, "IDE0200",
                "var lines = books.Select(Format);", "var lines = books.Select(b => Format(b));"),
            Flag("csharp_style_prefer_top_level_statements", CS, "Top-level statements", "Program.cs without class Program and Main.", true, "IDE0210",
                "var app = WebApplication.Create(args);\napp.Run();", "internal class Program\n{\n    private static void Main(string[] args)\n    {\n        var app = WebApplication.Create(args);\n        app.Run();\n    }\n}"),
            Flag("csharp_style_prefer_implicitly_typed_lambda_expression", CS, "Implicitly typed lambdas", "(x, y) => ... instead of (int x, int y) => ... where the types are known.", true, "IDE0350",
                "Func<int, int, int> add = (x, y) => x + y;", "Func<int, int, int> add = (int x, int y) => x + y;"),
            Flag("csharp_style_prefer_labeled_jump_statements", CS, "Labeled break and continue", "break outer; and continue outer; to leave nested loops instead of a goto or a flag (C# 15).", true, "IDE0410",
                "outer: foreach (var shelf in shelves)\n    foreach (var book in shelf)\n        if (book.IsSold) continue outer;",
                "foreach (var shelf in shelves)\n    foreach (var book in shelf)\n        if (book.IsSold) goto next;"),
            Flag("csharp_style_prefer_simple_property_accessors", CS, "Simple property accessors", "get => field; or get; instead of an accessor body that only returns or sets the backing field.", true, "IDE0360",
                "public string Title { get; set => field = value.Trim(); }", "public string Title { get { return field; } set => field = value.Trim(); }"),
            Flag("csharp_style_prefer_unbound_generic_type_in_nameof", CS, "Unbound generic types in nameof", "nameof(List<>) instead of nameof(List<int>) (C# 14).", true, "IDE0340",
                "var name = nameof(List<>);", "var name = nameof(List<int>);"),
            Flag("csharp_style_prefer_primary_constructors", CS, "Primary constructors", "class BookService(IBookRepository repository) instead of a constructor that only stores its parameters (C# 12).", true, "IDE0290",
                "public class BookService(IBookRepository repository)\n{\n    public Book? Find(int id) => repository.Find(id);\n}",
                "public class BookService\n{\n    private readonly IBookRepository _repository;\n\n    public BookService(IBookRepository repository) => _repository = repository;\n}"),
            Flag("csharp_prefer_system_threading_lock", CS, "System.Threading.Lock", "A Lock object instead of locking on an object field (C# 13).", true, "IDE0330",
                "private readonly Lock _gate = new();", "private readonly object _gate = new();"),
            Flag("csharp_prefer_static_local_function", CS, "static local functions", "Local functions that use nothing around them are made static.", true, "IDE0062",
                "static int Twice(int x) => x * 2;", "int Twice(int x) => x * 2;"),
            Flag("csharp_prefer_static_anonymous_function", CS, "static lambdas", "Lambdas that use nothing around them are made static.", true, "IDE0320",
                "books.Select(static b => b.Title);", "books.Select(b => b.Title);"),
            Flag("csharp_style_prefer_readonly_struct", CS, "readonly structs", "Structs whose fields are all readonly are made readonly.", true, "IDE0250",
                "readonly struct Money\n{\n    public readonly decimal Value;\n}", "struct Money\n{\n    public readonly decimal Value;\n}"),
            Flag("csharp_style_prefer_readonly_struct_member", CS, "readonly struct members", "Struct members that change nothing are made readonly.", true, "IDE0251",
                "public readonly decimal Total() => Value * 2;", "public decimal Total() => Value * 2;"),
            new("csharp_preferred_modifier_order", CS, "Modifier order", "The order modifiers are written in (a comma list).",
                ["public,private,protected,internal,file,static,extern,new,virtual,abstract,sealed,override,readonly,unsafe,required,volatile,async"], null, "IDE0036",
                Ex(("*", "public static readonly int MaxPages = 2000;\n// not: static public readonly"))) { FreeText = true },
            Choice("csharp_style_unused_value_assignment_preference", CS, "Values never read", "A value assigned and never read goes to a discard (_) or a named unused variable.", ["discard_variable", "unused_local_variable"], "discard_variable", "IDE0059",
                ("discard_variable", "_ = int.TryParse(text, out var pages);"), ("unused_local_variable", "var unused = int.TryParse(text, out var pages);")),
            Choice("csharp_style_unused_value_expression_statement_preference", CS, "Results never used", "A call whose result is ignored is written with a discard (_) or a named unused variable.", ["discard_variable", "unused_local_variable"], "discard_variable", "IDE0058",
                ("discard_variable", "_ = books.Remove(book);"), ("unused_local_variable", "var unused = books.Remove(book);")),
            Flag("csharp_style_allow_embedded_statements_on_same_line_experimental", CS, "Statement on the if's line", "false flags if (x) return; on one line.", true, "IDE2001",
                "if (book is null) return;", "if (book is null)\n    return;"),
            Flag("csharp_style_allow_blank_lines_between_consecutive_braces_experimental", CS, "Blank lines between }", "false flags blank lines between two closing braces.", true, "IDE2002",
                "    }\n\n}", "    }\n}"),
            Flag("csharp_style_allow_blank_line_after_colon_in_constructor_initializer_experimental", CS, "Line break after : base()", "false flags a constructor initializer whose colon ends the line.", true, "IDE2004",
                "public Novel(string title) :\n    base(title)", "public Novel(string title)\n    : base(title)"),

            Flag("csharp_style_allow_blank_line_after_token_in_conditional_expression_experimental", CS, "Line break after ? and :", "false flags a conditional expression whose ? or : ends the line.", true, "IDE2005",
                "var label = inStock ?\n    \"Buy\" :\n    \"Order\";", "var label = inStock\n    ? \"Buy\"\n    : \"Order\";"),
            Flag("csharp_style_allow_blank_line_after_token_in_arrow_expression_clause_experimental", CS, "Line break after =>", "false flags an expression body whose => ends the line.", true, "IDE2006",
                "public int Total() =>\n    Price + Tax;", "public int Total()\n    => Price + Tax;"),

            // ---------------------------------------------------------------- Visual Basic code style
            new("visual_basic_preferred_modifier_order", DS, "VB modifier order", "The order Visual Basic modifiers are written in (a comma list).",
                ["partial,default,private,protected,public,friend,notoverridable,overridable,mustoverride,overloads,overrides,mustinherit,notinheritable,static,shared,shadows,readonly,writeonly,dim,const,withevents,widening,narrowing,custom,async,iterator"], null, "IDE0036", Ex()) { FreeText = true },
            Flag("visual_basic_style_prefer_isnot_expression", DS, "VB: IsNot", "x IsNot Nothing instead of Not x Is Nothing.", true, "IDE0084",
                "If book IsNot Nothing Then", "If Not book Is Nothing Then"),
            Flag("visual_basic_style_prefer_simplified_object_creation", DS, "VB: As New", "Dim b As New Book() instead of Dim b As Book = New Book().", true, "IDE0140",
                "Dim book As New Book()", "Dim book As Book = New Book()"),
            Choice("visual_basic_style_unused_value_assignment_preference", DS, "VB: values never read", "A value assigned and never read goes to a discard or a named unused variable.",
                ["unused_local_variable", "discard_variable"], "unused_local_variable", "IDE0059"),
            Choice("visual_basic_style_unused_value_expression_statement_preference", DS, "VB: results never used", "A call whose result is ignored is written with a named unused variable.",
                ["unused_local_variable"], "unused_local_variable", "IDE0058"),

            // ---------------------------------------------------------------- IDE behaviour (Visual Studio)
            Choice("dotnet_member_insertion_location", DS, "Where generated members go", "Where Visual Studio's quick actions put new members: next to members of the same kind, or at the end.",
                ["with_other_members_of_the_same_kind", "at_the_end"], "with_other_members_of_the_same_kind", null),
            Choice("dotnet_property_generation_behavior", DS, "Generated properties", "Whether Visual Studio's 'generate property' writes an auto-property or one that throws.",
                ["prefer_throwing_properties", "prefer_auto_properties"], "prefer_throwing_properties", null,
                ("prefer_auto_properties", "public string Title { get; set; }"), ("prefer_throwing_properties", "public string Title { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }")),
            Flag("dotnet_search_reference_assemblies", DS, "Search reference assemblies", "Whether 'add using' and other fixes also look in reference assemblies.", true, null,
                "// Add using System.Text.Json; offered for JsonSerializer", "// only the project's own references"),
            Flag("dotnet_hide_advanced_members", DS, "Hide advanced members", "Whether IntelliSense hides members marked [EditorBrowsable(Advanced)].", false, null,
                "// IntelliSense hides advanced members", "// IntelliSense shows every member"),

            // ---------------------------------------------------------------- analyzer options
            Choice("dotnet_code_quality.api_surface", EditorConfigCategory.AnalyzerOptions, "Which API the rules check", "The visibility the API rules (CA1000, CA1062, CA1707...) look at. A rule of its own: dotnet_code_quality.CA1062.api_surface.",
                ["public", "internal", "private", "all", "public, internal"], "public", null),
            new("dotnet_code_quality.excluded_symbol_names", EditorConfigCategory.AnalyzerOptions, "Symbols left out", "Names the rules skip, separated by |: Validate|M:Bookstore.Shop.Sell(Bookstore.Book). Usually per rule: dotnet_code_quality.CA1062.excluded_symbol_names.",
                ["Validate|Check"], null, null, Ex()) { FreeText = true },
            new("dotnet_code_quality.excluded_type_names_with_derived_types", EditorConfigCategory.AnalyzerOptions, "Types left out, with derived types", "Types (and the types that derive from them) the rules skip, separated by |.",
                ["T:Bookstore.Legacy.BaseController"], null, null, Ex()) { FreeText = true },
            new("dotnet_code_quality.null_check_validation_methods", EditorConfigCategory.AnalyzerOptions, "Null-check helpers", "Methods that validate arguments, so CA1062 counts them as a null check: Guard.NotNull|Ensure.NotNull.",
                ["Guard.NotNull"], null, null, Ex()) { FreeText = true },
            Flag("dotnet_code_quality.exclude_extension_method_this_parameter", EditorConfigCategory.AnalyzerOptions, "Skip the this of extension methods", "CA1062 doesn't check the this parameter of extension methods.", false, null,
                "public static int Pages(this Book book) => book.Pages; // not flagged", "public static int Pages(this Book book) => book.Pages; // CA1062"),
            Choice("dotnet_code_quality.output_kind", EditorConfigCategory.AnalyzerOptions, "Kinds of output", "The kinds of project a rule runs in, for example CA2007 only in libraries: DynamicallyLinkedLibrary.",
                ["DynamicallyLinkedLibrary", "ConsoleApplication", "WindowsApplication", "DynamicallyLinkedLibrary, ConsoleApplication"], null, null),
            Choice("dotnet_code_quality.dispose_analysis_kind", EditorConfigCategory.AnalyzerOptions, "Dispose analysis", "Which paths CA2000 and CA2213 follow when looking for objects not disposed.",
                ["NonExceptionPaths", "NonExceptionPathsOnlyNotDisposed", "AllPaths", "AllPathsOnlyNotDisposed"], "NonExceptionPaths", null),
            Flag("dotnet_code_quality.dispose_ownership_transfer_at_constructor", EditorConfigCategory.AnalyzerOptions, "Constructors take ownership", "Passing a disposable to a constructor hands over disposing it (CA2000).", false, null,
                "var reader = new StreamReader(File.OpenRead(path)); // the stream isn't flagged", "var reader = new StreamReader(File.OpenRead(path)); // CA2000 on the stream"),
            Flag("dotnet_code_quality.dispose_ownership_transfer_at_method_call", EditorConfigCategory.AnalyzerOptions, "Calls take ownership", "Passing a disposable to a method hands over disposing it (CA2000).", false, null,
                "Register(new Timer(...)); // not flagged", "Register(new Timer(...)); // CA2000"),
            Flag("dotnet_code_quality.enable_platform_analyzer_on_pre_net5_target", EditorConfigCategory.AnalyzerOptions, "Platform checks before .NET 5", "Runs CA1416 (platform compatibility) on projects for older frameworks too.", false, null,
                "// CA1416 runs on net48 and netstandard2.0", "// CA1416 runs on net5.0 and later only"),
            Flag("dotnet_public_api_analyzer.require_api_files", EditorConfigCategory.AnalyzerOptions, "Require PublicAPI files", "The public API analyzer (RS0016...) only runs where PublicAPI.Shipped.txt and .Unshipped.txt exist.", false, null,
                "// projects without PublicAPI.*.txt are reported", "// projects without PublicAPI.*.txt are skipped"),

            Flag("dotnet_code_quality.skip_async_void_methods", EditorConfigCategory.AnalyzerOptions, "Skip async void methods (old name)",
                "The older name of exclude_async_void_methods: CA2007 doesn't ask for ConfigureAwait in async methods that return nothing.", false, null,
                "// async void handlers are skipped", "// async void handlers are checked too"),

            // ---------------------------------------------------------------- analyzers: whole categories
            new("dotnet_analyzer_diagnostic.severity", EditorConfigCategory.Analyzers, "All analyzer rules", "One severity for every analyzer rule that is on; a rule's own dotnet_diagnostic line wins over it.",
                DiagnosticSeverities, null, null, Ex()),
        };

        foreach (var category in new[] { "Design", "Documentation", "Globalization", "Interoperability", "Maintainability", "Naming", "Performance", "Reliability", "Security", "Style", "Usage" })
        {
            rules.Add(new($"dotnet_analyzer_diagnostic.category-{category}.severity", EditorConfigCategory.Analyzers, $"All {category} rules",
                $"One severity for every rule of the {category} category (CA and IDE); a rule's own dotnet_diagnostic line wins over it.", DiagnosticSeverities, null, null, Ex())
            {
                Group = category,
            });
        }

        foreach (var category in new[] { "Documentation", "Layout", "Maintainability", "Naming", "Ordering", "Readability", "Spacing", "Special" })
        {
            rules.Add(new($"dotnet_analyzer_diagnostic.category-StyleCop.CSharp.{category}Rules.severity", EditorConfigCategory.Analyzers, $"All StyleCop {category.ToLowerInvariant()} rules",
                $"One severity for every StyleCop.CSharp.{category}Rules rule (only with the StyleCop.Analyzers package); a rule's own dotnet_diagnostic line wins over it.",
                DiagnosticSeverities, null, null, Ex())
            {
                Group = "StyleCop",
            });
        }

        rules.AddRange(
        [
            Analyzer("IDE0005", "Unused usings", "usings nothing in the file needs. In the build it also needs <GenerateDocumentationFile>true</GenerateDocumentationFile>.", "using System.Text; // nothing uses it"),
            Analyzer("IDE0055", "Formatting", "Code that doesn't follow the formatting keys (new lines, indentation, spacing). As a warning, dotnet format and the build report it."),
            Analyzer("IDE0130", "Namespace doesn't match the folder", "A namespace that doesn't follow the folder structure."),
            Analyzer("IDE0160", "Block-scoped namespace", "Asks for namespace X { } (see csharp_style_namespace_declarations)."),
            Analyzer("IDE0290", "Use a primary constructor", "A constructor that only stores its parameters."),
            Analyzer("CA1000", "No static members on generic types", "Calling Repository<Book>.Create() needs the type argument every time."),
            Analyzer("CA1002", "Don't expose List<T>", "Public members should return Collection<T>, IList<T> or IReadOnlyList<T>.", "public List<Book> Books { get; } // use IReadOnlyList<Book>"),
            Analyzer("CA1031", "Don't catch general exceptions", "catch (Exception) hides bugs; catch what can really happen.", "catch (Exception) { }"),
            Analyzer("CA1062", "Validate public arguments", "A public method uses a reference argument without checking it for null.", "public void Sell(Book book) => Ship(book.Id); // book can be null"),
            Analyzer("CA1303", "Don't pass literals as localized text", "Strings shown to users should come from resources. Often turned off in apps that aren't translated."),
            Analyzer("CA1304", "Specify CultureInfo", "ToUpper(), ToLower()... without a culture depend on the machine.", "var key = title.ToUpper(); // ToUpperInvariant()"),
            Analyzer("CA1305", "Specify IFormatProvider", "ToString(), Parse(), string.Format without a culture depend on the machine.", "var text = price.ToString(); // ToString(CultureInfo.InvariantCulture)"),
            Analyzer("CA1307", "Specify StringComparison for clarity", "string.Equals, StartsWith, IndexOf... without a StringComparison.", "if (title.StartsWith(\"The\")) // StringComparison.Ordinal"),
            Analyzer("CA1309", "Use ordinal StringComparison", "Non-linguistic comparisons should be Ordinal or OrdinalIgnoreCase."),
            Analyzer("CA1310", "Specify StringComparison for correctness", "Comparisons that depend on the culture by default."),
            Analyzer("CA1416", "Platform compatibility", "An API that only exists on some operating systems, called without a check.", "Registry.GetValue(...); // Windows only"),
            Analyzer("CA1515", "Make public types internal", "Types of an application (not a library) don't need to be public."),
            Analyzer("CA1707", "No underscores in names", "Public names with _ (test names often have them: turn it off for test projects)."),
            Analyzer("CA1711", "Don't end names with reserved suffixes", "Names like BookCollection that aren't collections, or ...Ex, ...Impl."),
            Analyzer("CA1716", "Don't use keywords as names", "Members or namespaces named like a keyword of another .NET language (Get, Set, Error...)."),
            Analyzer("CA1805", "Don't initialize to the default", "private int _count = 0; sets what is already there.", "private int _count = 0;"),
            Analyzer("CA1812", "Class never instantiated", "An internal class nothing creates (often a false positive with dependency injection)."),
            Analyzer("CA1822", "Make it static", "Members that don't use the instance can be static.", "public int Twice(int x) => x * 2; // static"),
            Analyzer("CA1826", "Use the indexer instead of First()", "list[0] instead of list.First() on lists."),
            Analyzer("CA1848", "Use LoggerMessage", "logger.LogInformation(...) calls that box and format every time; LoggerMessage delegates are faster."),
            Analyzer("CA1852", "Seal internal types", "An internal class nothing derives from can be sealed."),
            Analyzer("CA1860", "Use Count instead of Any()", "Count > 0 instead of Any() on collections that know their count.", "if (books.Any()) // books.Count > 0"),
            Analyzer("CA2000", "Dispose objects", "An IDisposable created and never disposed.", "var stream = File.OpenRead(path); // using var"),
            Analyzer("CA2007", "ConfigureAwait", "await without ConfigureAwait(false) in libraries. Usually off in apps.", "await LoadAsync(); // .ConfigureAwait(false)"),
            Analyzer("CA2016", "Pass the CancellationToken", "A method has a CancellationToken but doesn't pass it to the calls that take one."),
            Analyzer("CA2201", "Don't throw reserved exceptions", "throw new Exception() or new NullReferenceException(); throw a specific type.", "throw new Exception(\"Not found\");"),
            Analyzer("CA2227", "Read-only collection properties", "Collection properties with a public setter."),
            Analyzer("CA2254", "Constant log templates", "Log message templates built with $\"...\" lose structured logging.", "logger.LogInformation($\"Sold {title}\");"),
            Analyzer("CA5394", "Insecure randomness", "Random for something that must be secure; use RandomNumberGenerator."),
            Analyzer("CS1591", "Missing XML comment", "A public member without /// comments, when the documentation file is generated."),
            Analyzer("CS8618", "Non-nullable property not set", "A non-nullable property or field left null when the constructor ends.", "public string Title { get; set; } // = string.Empty, required or string?"),
            Analyzer("CS8602", "Possible null dereference", "A member of something that may be null is used without a check."),
            Analyzer("CS8600", "Null to a non-nullable", "A null or maybe-null value is assigned to a non-nullable variable."),
            Analyzer("CS8603", "Possible null return", "A method that returns a non-nullable type may return null."),
            Analyzer("CS8604", "Possible null argument", "A maybe-null value is passed where null isn't allowed."),
            Analyzer("IDE0001", "Simplify names", "System.String where String would do, after a using."),
            Analyzer("IDE0002", "Simplify member access", "A member reached through more qualification than it needs."),
            Analyzer("IDE0004", "Unneeded cast", "A cast to the type the value already has.", "var pages = (int)book.Pages;"),
            Analyzer("IDE0010", "Missing switch cases", "A switch on an enum that doesn't list every value."),
            Analyzer("IDE0035", "Unreachable code", "Code after a return or throw that never runs."),
            Analyzer("IDE0051", "Unused private member", "A private member nothing uses."),
            Analyzer("IDE0052", "Private member never read", "A private field written but never read."),
            Analyzer("IDE0072", "Missing switch expression arms", "A switch expression on an enum that doesn't list every value."),
            Analyzer("IDE0080", "Unneeded ! operator", "A null-forgiving ! where the value can't be null."),
            Analyzer("IDE0100", "Unneeded == true", "if (inStock == true) instead of if (inStock).", "if (inStock == true)"),
            Analyzer("IDE0110", "Unneeded discard", "A discard pattern that does nothing."),
            Analyzer("IDE0240", "Unneeded #nullable", "A #nullable directive that changes nothing."),
            Analyzer("IDE0241", "Unneeded #nullable enable", "#nullable enable in a project where nullable is already on."),
            Analyzer("IDE0280", "nameof for parameters", "[NotNullIfNotNull(\"book\")] instead of nameof(book)."),
            Analyzer("IDE1006", "Naming rules", "A name that breaks the naming rules of the file. As a warning, the build reports it."),
            Analyzer("CA1001", "Own disposable fields: be IDisposable", "A type with disposable fields that isn't IDisposable itself."),
            Analyzer("CA1008", "Enums need a zero value", "An enum without a None = 0 value."),
            Analyzer("CA1024", "Use properties", "A GetX() method that could be a property."),
            Analyzer("CA1040", "No empty interfaces", "Interfaces with no members (use an attribute)."),
            Analyzer("CA1051", "No visible instance fields", "Public fields instead of properties.", "public string Title; // a property"),
            Analyzer("CA1054", "URI parameters should not be strings", "string url parameters that could be System.Uri."),
            Analyzer("CA1056", "URI properties should not be strings", "string Url properties that could be System.Uri."),
            Analyzer("CA1063", "Implement IDisposable correctly", "Dispose without the Dispose(bool) pattern."),
            Analyzer("CA1401", "P/Invokes not visible", "DllImport methods should not be public."),
            Analyzer("CA1501", "Too much inheritance", "A class deep in an inheritance chain."),
            Analyzer("CA1502", "Too complex", "A method with very high cyclomatic complexity."),
            Analyzer("CA1505", "Hard to maintain", "Code with a low maintainability index."),
            Analyzer("CA1506", "Too much class coupling", "A type or method that uses too many other types."),
            Analyzer("CA1508", "Dead conditional code", "A condition that is always true or always false."),
            Analyzer("CA1725", "Parameter names match the base", "An override with other parameter names than the base method."),
            Analyzer("CA1806", "Use method results", "A call whose result is ignored, like int.TryParse or string.Trim().", "title.Trim(); // title = title.Trim()"),
            Analyzer("CA1816", "Call GC.SuppressFinalize", "Dispose that doesn't call GC.SuppressFinalize(this)."),
            Analyzer("CA1819", "Properties shouldn't return arrays", "Callers can change the array inside the object."),
            Analyzer("CA1825", "Use Array.Empty", "new T[0] allocates; Array.Empty<T>() or [] doesn't."),
            Analyzer("CA1827", "Use Any() instead of Count()", "Count() > 0 walks the whole sequence."),
            Analyzer("CA1829", "Use Length or Count", "Count() on something that has Length or Count."),
            Analyzer("CA1845", "Use span-based string.Concat", "Substring in a concatenation allocates."),
            Analyzer("CA1849", "Await the async method", "A blocking call (.Result, Wait(), Thread.Sleep) in an async method that has an async version."),
            Analyzer("CA1850", "Use static HashData", "SHA256.Create().ComputeHash(...) instead of SHA256.HashData(...)."),
            Analyzer("CA1854", "Use TryGetValue", "ContainsKey followed by the indexer looks the key up twice.", "if (prices.ContainsKey(id)) return prices[id];"),
            Analyzer("CA1859", "Use concrete types", "Private members typed as an interface when the concrete type is faster."),
            Analyzer("CA1861", "No constant arrays as arguments", "A new array of constants on every call; use a static readonly field."),
            Analyzer("CA1862", "Case-insensitive comparisons", "ToLower() == x instead of string.Equals(..., OrdinalIgnoreCase)."),
            Analyzer("CA1869", "Reuse JsonSerializerOptions", "new JsonSerializerOptions() on every call is slow."),
            Analyzer("CA2008", "Pass a TaskScheduler", "Task.ContinueWith or StartNew without a TaskScheduler."),
            Analyzer("CA2012", "Use ValueTask correctly", "A ValueTask awaited twice or not awaited."),
            Analyzer("CA2100", "SQL injection", "SQL built from strings and passed to a command.", "command.CommandText = \"SELECT * FROM Books WHERE Title = '\" + title + \"'\";"),
            Analyzer("CA2208", "Correct argument exceptions", "ArgumentException with a wrong parameter name or message."),
            Analyzer("CA2211", "No public static fields", "Non-constant public static fields can be changed by anyone."),
            Analyzer("CA2213", "Dispose disposable fields", "A disposable field that Dispose doesn't dispose."),
            Analyzer("CA2214", "No virtual calls in constructors", "A constructor that calls a virtual member."),
            Analyzer("CA2215", "Call base.Dispose", "Dispose that doesn't call the base class's Dispose."),
            Analyzer("CA2219", "No exceptions in finally", "An exception thrown from a finally block."),
            Analyzer("CA2241", "Correct format arguments", "string.Format with the wrong number of arguments.", "string.Format(\"{0} {1}\", title);"),
            Analyzer("CA2245", "No self-assignment", "A property assigned to itself.", "Title = Title;"),
            Analyzer("CA2263", "Use the generic overload", "Enum.Parse(typeof(Genre), x) instead of Enum.Parse<Genre>(x)."),
            Analyzer("CA2300", "Insecure BinaryFormatter", "BinaryFormatter can run code from the data it reads."),
            Analyzer("CA3075", "Insecure XML processing", "XmlDocument or XmlReader that resolves external entities."),
            Analyzer("CA5350", "Weak cryptography", "TripleDES, SHA1 or RIPEMD160."),
            Analyzer("CA5351", "Broken cryptography", "DES, MD5, RC2."),
            Analyzer("CA5359", "Certificate validation off", "A ServerCertificateValidationCallback that always returns true."),
            Analyzer("CA5379", "Weak key derivation", "Rfc2898DeriveBytes with SHA1."),
            Analyzer("IL3000", "Assembly.Location in a single file", "Assembly.Location is empty in a single-file app; use AppContext.BaseDirectory."),
            Analyzer("IL3001", "Assembly.CodeBase in a single file", "CodeBase and EscapedCodeBase throw in a single-file app."),
            Analyzer("IL3002", "RequiresAssemblyFiles", "A member that needs the assembly files on disk, called from a single-file app."),
            Analyzer("IL3005", "RequiresAssemblyFiles on the entry point", "[RequiresAssemblyFiles] can't be put on Main: nothing calls it but the runtime."),
            Analyzer("IDE0050", "Convert anonymous type to tuple", "new { Title, Price } that could be (Title, Price). Only offered as a refactoring in current Visual Studio."),
            Analyzer("RS0016", "Add public API to the declared API", "Microsoft.CodeAnalysis.PublicApiAnalyzers: a public member missing from PublicAPI.Unshipped.txt."),
            Analyzer("RS0005", "Don't use the generic CodeAction.Create", "Microsoft.CodeAnalysis.Analyzers, for people writing analyzers: give a code action an equivalence key."),
            Analyzer("XUNIT2013", "Don't check collection size with Assert.Equal", "xunit.analyzers: Assert.Equal(0, list.Count) instead of Assert.Empty(list)."),
            Analyzer("IL3003", "RequiresAssemblyFiles mismatch", "An override or implementation whose RequiresAssemblyFiles differs from the base."),
        ]);

        AddCatalog(rules);
        return rules;
    }

    /// <summary>The groups of the analyzer rules, in the order the app shows them.</summary>
    public static IReadOnlyList<string> AnalyzerGroups { get; } =
        ["Design", "Documentation", "Globalization", "Interoperability", "Maintainability", "Naming", "Performance", "Reliability", "Security", "Usage", "Style", "Compiler", "Single-file", "StyleCop", "Other packages"];

    private static string GroupOf(string id) => id switch
    {
        _ when id.StartsWith("CS", StringComparison.Ordinal) => "Compiler",
        _ when id.StartsWith("IL", StringComparison.Ordinal) => "Single-file",
        _ when id.StartsWith("IDE", StringComparison.Ordinal) => "Style",
        _ when id.StartsWith("CA", StringComparison.Ordinal) => "Other packages",
        _ => "Other packages",
    };

    /// <summary>
    /// Every CA, IDE and StyleCop rule and every CA option of the generated catalog: the official title, category,
    /// default and AnalysisMode; a hand-written description and example above win over the official text.
    /// </summary>
    private static void AddCatalog(List<EditorConfigRule> rules)
    {
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rules.Count; i++)
        {
            index.TryAdd(rules[i].Key, i);
        }

        foreach (var e in EditorConfigAnalyzerCatalog.Entries)
        {
            var key = DiagnosticKey(e.Id);
            var description = e.Description.Length > 0 ? e.Description
                : e.Options.Length > 0 ? $"The code-style rule behind {string.Join(", ", e.Options)}."
                : "A code-style rule.";
            if (index.TryGetValue(key, out var at))
            {
                var hand = rules[at];
                rules[at] = hand with { Title = $"{e.Id} {e.Title}", Default = e.Default ?? hand.Default, Group = e.Group, Mode = e.Mode, Related = e.Options };
                continue;
            }

            index[key] = rules.Count;
            rules.Add(new EditorConfigRule(key, EditorConfigCategory.Analyzers, $"{e.Id} {e.Title}", description, DiagnosticSeverities, e.Default, e.Id, Ex())
            {
                Group = e.Group,
                Mode = e.Mode,
                Related = e.Options,
            });
        }

        for (var i = 0; i < rules.Count; i++)
        {
            if (rules[i] is { Category: EditorConfigCategory.Analyzers, Group: null, DiagnosticId: { } id })
            {
                rules[i] = rules[i] with { Group = GroupOf(id) };
            }
        }

        foreach (var o in EditorConfigAnalyzerCatalog.Options)
        {
            var key = $"dotnet_code_quality.{o.Name}";
            if (index.TryGetValue(key, out var at))
            {
                rules[at] = rules[at] with { Related = o.Rules };
                continue;
            }

            var title = char.ToUpperInvariant(o.Name[0]) + o.Name[1..].Replace('_', ' ');
            IReadOnlyList<string> values = o.Values.Length > 0 ? o.Values
                : OptionExamples.TryGetValue(o.Name, out var sample) ? [sample]
                : o.Example is { } example ? [example]
                : [o.Default ?? "..."];
            index[key] = rules.Count;
            rules.Add(new EditorConfigRule(key, EditorConfigCategory.AnalyzerOptions, title, o.Description.TrimEnd('.') + ".", values, o.Default, null, Ex())
            {
                FreeText = o.Values.Length == 0,
                Related = o.Rules,
            });
        }

        AddExamples(rules);
    }

    /// <summary>
    /// An example for every rule and option still without one: its own in <see cref="EditorConfigExamples"/>, or, for
    /// the rule behind a code-style key, the code that key shows for each value.
    /// </summary>
    private static void AddExamples(List<EditorConfigRule> rules)
    {
        var byKey = rules.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (rule.Examples.Count == 0 && (OwnExample(rule) ?? CategoryExample(rule) ?? OptionExample(rule)) is { } code)
            {
                rules[i] = rule with { Examples = Ex(("*", code)) };
            }
        }

        static string? OwnExample(EditorConfigRule rule)
        {
            const string option = "dotnet_code_quality.";
            return EditorConfigExamples.For(DiagnosticIdOf(rule.Key)
                ?? (rule.Key.StartsWith(option, StringComparison.Ordinal) ? rule.Key[option.Length..] : rule.Key));
        }

        static string? CategoryExample(EditorConfigRule rule) =>
            rule.Key.StartsWith("dotnet_analyzer_diagnostic.category-", StringComparison.Ordinal)
                ? $"[*.cs]\n# every rule of the category\n{rule.Key} = warning\n# a rule with its own line keeps it\ndotnet_diagnostic.{(rule.Group == "StyleCop" ? "SA1101" : "CA1822")}.severity = none"
                : null;

        string? OptionExample(EditorConfigRule rule) =>
            rule.Related.Select(key => byKey.GetValueOrDefault(key)).FirstOrDefault(r => r is { Category: not EditorConfigCategory.AnalyzerOptions, Examples.Count: > 0 }) is { } option
                ? string.Join("\n\n", option.Examples.Select(e => e.Key == "*" ? e.Value : $"// {option.Key} = {e.Key}\n{e.Value}"))
                : null;
    }
}

/// <summary>The values of the naming rule keys (dotnet_naming_rule, dotnet_naming_symbols, dotnet_naming_style).</summary>
public static class EditorConfigNaming
{
    public static IReadOnlyList<string> Capitalizations { get; } = ["pascal_case", "camel_case", "first_word_upper", "all_upper", "all_lower"];

    public static IReadOnlyList<string> Kinds { get; } =
        ["*", "namespace", "class", "struct", "interface", "enum", "property", "method", "field", "event", "delegate", "parameter", "type_parameter", "local", "local_function"];

    public static IReadOnlyList<string> Accessibilities { get; } =
        ["*", "public", "internal", "private", "protected", "protected_internal", "private_protected", "local"];

    public static IReadOnlyList<string> Modifiers { get; } = ["abstract", "async", "const", "readonly", "static"];

    /// <summary>A naming rule ready to add: its three parts and a line of what it asks for.</summary>
    public sealed record Preset(string Name, string Title, string Kinds, string Accessibilities, string Modifiers, string Capitalization, string Prefix, string Suffix, string Example);

    public static IReadOnlyList<Preset> Presets { get; } =
    [
        new("interfaces_start_with_i", "Interfaces start with I", "interface", "*", string.Empty, "pascal_case", "I", string.Empty, "public interface IBookRepository"),
        new("types_are_pascal_case", "Types are PascalCase", "class, struct, interface, enum, delegate", "*", string.Empty, "pascal_case", string.Empty, string.Empty, "public class BookStore"),
        new("members_are_pascal_case", "Methods, properties and events are PascalCase", "method, property, event", "*", string.Empty, "pascal_case", string.Empty, string.Empty, "public decimal TotalPrice { get; }"),
        new("private_fields_start_with_underscore", "Private fields are _camelCase", "field", "private", string.Empty, "camel_case", "_", string.Empty, "private readonly IBookRepository _repository;"),
        new("constants_are_pascal_case", "Constants are PascalCase", "field, local", "*", "const", "pascal_case", string.Empty, string.Empty, "private const int MaxPages = 2000;"),
        new("async_methods_end_with_async", "Async methods end with Async", "method", "*", "async", "pascal_case", string.Empty, "Async", "public async Task<Book> FindAsync(int id)"),
        new("parameters_are_camel_case", "Parameters and locals are camelCase", "parameter, local", "*", string.Empty, "camel_case", string.Empty, string.Empty, "void Sell(Book book, int copies)"),
        new("type_parameters_start_with_t", "Type parameters start with T", "type_parameter", "*", string.Empty, "pascal_case", "T", string.Empty, "class Repository<TEntity>"),
    ];
}
