using System.Text.RegularExpressions;

namespace DevToolsHub.Controls.Syntax;

/// <summary>Colours YAML line by line: comments, keys, quoted strings, numbers, true/false/null, anchors and tags.</summary>
public static partial class YamlSyntax
{
    [GeneratedRegex("""^(?<lead>\s*(?:- +)*)(?<key>"(?:[^"\\]|\\.)*"|'[^']*'|[^\s#"'\[\]{},&*!|>%@`-][^#:]*?|-[^\s:#][^:#]*?)\s*:(?=\s|$)""")]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"^(?:true|false|null|yes|no|on|off|~)$", RegexOptions.IgnoreCase)]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"^[-+]?(?:\d[\d_]*(?:\.\d+)?(?:[eE][-+]?\d+)?|0x[0-9A-Fa-f]+)$")]
    private static partial Regex NumberRegex();

    public static void Tokenize(string text, List<SyntaxSpan> spans)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(spans);
        var offset = 0;
        var blockIndent = -1;
        while (offset < text.Length)
        {
            var end = Lexer.LineEnd(text, offset);
            var line = text[offset..end];
            var indent = line.Length - line.TrimStart().Length;
            if (blockIndent >= 0 && (line.Trim().Length == 0 || indent > blockIndent))
            {
                // The lines of a | or > text are plain text, whatever they look like.
                spans.Add(new SyntaxSpan(offset, line.Length, SyntaxKind.StringLiteral));
            }
            else
            {
                blockIndent = Line(line, offset, spans);
            }

            var newline = text.IndexOf('\n', end);
            offset = newline < 0 ? text.Length : newline + 1;
        }
    }

    /// <summary>Where the key starts when the line opens a block text (| or >), whose lines go further in; otherwise -1.</summary>
    private static int Line(string line, int offset, List<SyntaxSpan> spans)
    {
        var i = 0;
        var column = line.Length - line.TrimStart().Length;
        if (KeyRegex().Match(line) is { Success: true } match)
        {
            var key = match.Groups["key"];
            spans.Add(new SyntaxSpan(offset + key.Index, key.Length, SyntaxKind.PropertyName));
            i = match.Length;
            column = key.Index;
        }
        else if (line.StartsWith("---", StringComparison.Ordinal) || line.StartsWith("...", StringComparison.Ordinal))
        {
            spans.Add(new SyntaxSpan(offset, 3, SyntaxKind.Separator));
            i = 3;
        }

        while (i < line.Length)
        {
            var c = line[i];
            if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                spans.Add(new SyntaxSpan(offset + i, line.Length - i, SyntaxKind.Comment));
                return -1;
            }

            if (c is '"' or '\'')
            {
                var end = c == '"' ? Lexer.Escaped(line, i, c) : Lexer.Doubled(line, i, c);
                spans.Add(new SyntaxSpan(offset + i, end - i, SyntaxKind.StringLiteral));
                i = end;
                continue;
            }

            if (char.IsWhiteSpace(c) || c is ',' or '[' or ']' or '{' or '}')
            {
                i++;
                continue;
            }

            var start = i;
            while (i < line.Length && !char.IsWhiteSpace(line[i]) && line[i] is not (',' or '[' or ']' or '{' or '}'))
            {
                i++;
            }

            var word = line[start..i];
            if (word[0] is '|' or '>' && word.Length <= 3)
            {
                spans.Add(new SyntaxSpan(offset + start, word.Length, SyntaxKind.Directive));
                return column;
            }

            SyntaxKind? kind = word[0] is '&' or '*' or '!' && word.Length > 1 ? SyntaxKind.Directive
                : WordRegex().IsMatch(word) ? SyntaxKind.Keyword
                : NumberRegex().IsMatch(word) ? SyntaxKind.Number
                : null;
            if (kind is { } found)
            {
                spans.Add(new SyntaxSpan(offset + start, word.Length, found));
            }
        }

        return -1;
    }
}
