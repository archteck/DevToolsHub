namespace DevToolsHub.Controls.Syntax;

/// <summary>The steps the tokenizers share. Each takes an offset and returns the one after what it read.</summary>
internal static class Lexer
{
    /// <summary>Each line that isn't empty, without the spaces around it.</summary>
    public static void EachLine(string text, Action<int, int> line)
    {
        var offset = 0;
        while (offset < text.Length)
        {
            var newline = text.IndexOf('\n', offset);
            var next = newline < 0 ? text.Length : newline + 1;
            int start = offset, end = newline < 0 ? text.Length : newline;
            while (start < end && char.IsWhiteSpace(text[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            if (end > start)
            {
                line(start, end);
            }

            offset = next;
        }
    }

    public static int LineEnd(string text, int start)
    {
        var end = text.IndexOf('\n', start);
        return end < 0 ? text.Length : end > start && text[end - 1] == '\r' ? end - 1 : end;
    }

    /// <summary>After the next <paramref name="close"/>, or the end of the text when it never comes.</summary>
    public static int After(string text, int start, string close)
    {
        var from = Math.Min(start, text.Length);
        var end = text.IndexOf(close, from, StringComparison.Ordinal);
        return end < 0 ? text.Length : end + close.Length;
    }

    /// <summary>After a literal that opens at <paramref name="start"/> and writes its closing mark twice to keep it ('it''s').</summary>
    public static int Doubled(string text, int start, char close)
    {
        var i = start + 1;
        while (i < text.Length)
        {
            if (text[i] != close)
            {
                i++;
            }
            else if (i + 1 < text.Length && text[i + 1] == close)
            {
                i += 2;
            }
            else
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    /// <summary>After a literal with \ escapes, or the end of its line when it isn't closed.</summary>
    public static int Escaped(string text, int start, char close)
    {
        var i = start + 1;
        while (i < text.Length && text[i] != '\n')
        {
            if (text[i] == '\\')
            {
                i += 2;
            }
            else if (text[i] == close)
            {
                return i + 1;
            }
            else
            {
                i++;
            }
        }

        return Math.Min(i, text.Length);
    }

    public static int Number(string text, int start)
    {
        var i = start;
        while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'
                                   || (text[i] == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))))
        {
            i++;
        }

        return i;
    }

    public static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    public static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
}
