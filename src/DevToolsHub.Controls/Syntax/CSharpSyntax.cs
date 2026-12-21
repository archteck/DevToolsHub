namespace DevToolsHub.Controls.Syntax;

/// <summary>Colours C#: comments, every kind of string, numbers, keywords, attributes and names that look like types.</summary>
public static class CSharpSyntax
{
    private static readonly HashSet<string> s_keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float",
        "for", "foreach", "get", "global", "goto", "if", "implicit", "in", "init", "int", "interface", "internal", "is", "lock", "long",
        "nameof", "namespace", "new", "null", "object", "operator", "out", "override", "params", "partial", "private", "protected", "public",
        "readonly", "record", "ref", "required", "return", "sbyte", "sealed", "set", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "var",
        "virtual", "void", "volatile", "when", "where", "while", "with", "yield",
    };

    public static void Tokenize(string text, List<SyntaxSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(spans);
        var i = 0;
        while (i < text.Length)
        {
            var start = i;
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                i = Lexer.LineEnd(text, i);
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Comment));
            }
            else if (c == '/' && next == '*')
            {
                i = Lexer.After(text, i + 2, "*/");
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Comment));
            }
            else if (StringEnd(text, i) is { } end)
            {
                i = end;
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.StringLiteral));
            }
            else if (c == '#' && IsFirstOnLine(text, i))
            {
                i = Lexer.LineEnd(text, i);
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Directive));
            }
            else if (char.IsAsciiDigit(c))
            {
                i = Lexer.Number(text, i);
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Number));
            }
            else if (Lexer.IsWordStart(c) || (c == '@' && Lexer.IsWordStart(next)))
            {
                i++;
                while (i < text.Length && Lexer.IsWord(text[i]))
                {
                    i++;
                }

                if (s_keywords.Contains(text[start..i]))
                {
                    spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Keyword));
                }
                else if (start > 0 && text[start - 1] == '[' && IsFirstOnLine(text, start - 1))
                {
                    spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.HeaderName));
                }
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>The end of the string or char literal that starts at the offset ("...", @"...", $"...", """...""", 'c'), or null.</summary>
    private static int? StringEnd(string text, int start)
    {
        if (text[start] == '\'')
        {
            return Lexer.Escaped(text, start, '\'');
        }

        var i = start;
        var verbatim = false;
        while (i < text.Length && text[i] is '$' or '@')
        {
            verbatim |= text[i] == '@';
            i++;
        }

        if (i >= text.Length || text[i] != '"')
        {
            return null;
        }

        var quotes = i;
        while (quotes < text.Length && text[quotes] == '"')
        {
            quotes++;
        }

        return quotes - i >= 3 && !verbatim ? Lexer.After(text, quotes, text[i..quotes])
            : verbatim ? Lexer.Doubled(text, i, '"')
            : Lexer.Escaped(text, i, '"');
    }

    private static bool IsFirstOnLine(string text, int offset)
    {
        var i = offset - 1;
        while (i >= 0 && text[i] is ' ' or '\t')
        {
            i--;
        }

        return i < 0 || text[i] == '\n';
    }
}
