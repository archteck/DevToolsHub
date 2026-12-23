namespace DevToolsHub.Controls.Syntax;

/// <summary>What a piece of text is, for colouring. The UI maps each kind to a brush.</summary>
public enum SyntaxKind
{
    Comment,
    Separator,
    Directive,
    VariableName,
    Variable,
    Method,
    Url,
    Version,
    HeaderName,
    HeaderValue,
    PropertyName,
    StringLiteral,
    Number,
    Keyword,
    Punctuation,
    Tag,
    AttributeName,
}

/// <summary>A run of text of one kind, by offset in the whole text.</summary>
public readonly record struct SyntaxSpan(int Start, int Length, SyntaxKind Kind)
{
    public int End => Start + Length;
}

/// <summary>The body languages that get colours.</summary>
public enum SyntaxLanguage
{
    None,
    Http,
    Json,
    Xml,
    Sql,
    CSharp,
    Yaml,

    /// <summary>A setting per line: .editorconfig, .env, .ini.</summary>
    Ini,

    /// <summary>.gitignore and the like.</summary>
    Ignore,

    /// <summary>JSON, XML or YAML, by how the text starts.</summary>
    Auto,
}

public static class SyntaxHighlighter
{
    /// <summary>Above this size the text is shown without colours: tokenizing is cheap, drawing millions of runs is not.</summary>
    public const int MaxLength = 2 * 1024 * 1024;

    public static IReadOnlyList<SyntaxSpan> Highlight(string? text, SyntaxLanguage language)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return [];
        }

        var spans = new List<SyntaxSpan>();
        switch (language == SyntaxLanguage.Auto ? Guess(text) : language)
        {
            case SyntaxLanguage.Sql:
                SqlSyntax.Tokenize(text, spans);
                break;
            case SyntaxLanguage.CSharp:
                CSharpSyntax.Tokenize(text, spans);
                break;
            case SyntaxLanguage.Yaml:
                YamlSyntax.Tokenize(text, spans);
                break;
            case SyntaxLanguage.Ini:
                IniSyntax.Tokenize(text, spans);
                break;
            case SyntaxLanguage.Ignore:
                IgnoreSyntax.Tokenize(text, spans);
                break;
            case SyntaxLanguage.Http:
                HttpSyntax.Tokenize(text, spans);
                break;
            case SyntaxLanguage.Json:
                JsonSyntax.Tokenize(text, 0, text.Length, spans);
                break;
            case SyntaxLanguage.Xml:
                XmlSyntax.Tokenize(text, 0, text.Length, spans);
                break;
        }

        // By start; a span inside another comes after it, so it is drawn on top.
        spans.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Length.CompareTo(a.Length));
        return spans;
    }

    private static SyntaxLanguage Guess(string text) => text.AsSpan().TrimStart() switch
    {
        ['{' or '[', ..] => SyntaxLanguage.Json,
        ['<', ..] => SyntaxLanguage.Xml,
        _ => SyntaxLanguage.Yaml,
    };
}
