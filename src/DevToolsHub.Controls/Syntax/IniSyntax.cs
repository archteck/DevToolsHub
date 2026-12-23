namespace DevToolsHub.Controls.Syntax;

/// <summary>Colours the files with a setting per line: .editorconfig (with the severity after the value), .env and .ini.</summary>
public static class IniSyntax
{
    public static void Tokenize(string text, List<SyntaxSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(spans);
        Lexer.EachLine(text, (start, end) => Line(text, start, end, spans));
    }

    private static void Line(string text, int start, int end, List<SyntaxSpan> spans)
    {
        if (text[start] is '#' or ';')
        {
            spans.Add(new SyntaxSpan(start, end - start, SyntaxKind.Comment));
            return;
        }

        if (text[start] == '[')
        {
            spans.Add(new SyntaxSpan(start, end - start, SyntaxKind.Separator));
            return;
        }

        var equals = text.IndexOf('=', start, end - start);
        if (equals < 0)
        {
            return;
        }

        var keyEnd = equals;
        while (keyEnd > start && char.IsWhiteSpace(text[keyEnd - 1]))
        {
            keyEnd--;
        }

        spans.Add(new SyntaxSpan(start, keyEnd - start, SyntaxKind.PropertyName));
        spans.Add(new SyntaxSpan(equals, 1, SyntaxKind.Punctuation));
        var value = equals + 1;
        while (value < end && char.IsWhiteSpace(text[value]))
        {
            value++;
        }

        if (value == end)
        {
            return;
        }

        var colon = text.LastIndexOf(':', end - 1, end - value);
        var severity = colon > value && text[(colon + 1)..end].Trim() is "none" or "silent" or "refactoring" or "suggestion" or "warning" or "error";
        var valueEnd = severity ? colon : end;
        spans.Add(new SyntaxSpan(value, valueEnd - value, Kind(text.AsSpan(value, valueEnd - value).Trim())));
        if (severity)
        {
            spans.Add(new SyntaxSpan(colon, end - colon, SyntaxKind.Directive));
        }
    }

    private static SyntaxKind Kind(ReadOnlySpan<char> value) =>
        value is "true" or "false" or "none" or "silent" or "suggestion" or "warning" or "error" or "unset" or "default" ? SyntaxKind.Keyword
        : long.TryParse(value, out _) ? SyntaxKind.Number
        : SyntaxKind.StringLiteral;
}

/// <summary>Colours .gitignore: comments, the ! that puts a file back, and the wildcards.</summary>
public static class IgnoreSyntax
{
    public static void Tokenize(string text, List<SyntaxSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(spans);
        Lexer.EachLine(text, (start, end) =>
        {
            if (text[start] == '#')
            {
                spans.Add(new SyntaxSpan(start, end - start, SyntaxKind.Comment));
                return;
            }

            for (var i = start; i < end; i++)
            {
                if (text[i] == '!' && i == start)
                {
                    spans.Add(new SyntaxSpan(i, 1, SyntaxKind.Directive));
                }
                else if (text[i] is '*' or '?')
                {
                    spans.Add(new SyntaxSpan(i, 1, SyntaxKind.Keyword));
                }
                else if (text[i] == '[' && text.IndexOf(']', i, end - i) is > 0 and var close)
                {
                    spans.Add(new SyntaxSpan(i, close + 1 - i, SyntaxKind.Number));
                    i = close;
                }
                else if (text[i] == '/')
                {
                    spans.Add(new SyntaxSpan(i, 1, SyntaxKind.Punctuation));
                }
            }
        });
    }
}
