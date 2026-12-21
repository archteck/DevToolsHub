namespace DevToolsHub.Controls.Syntax;

/// <summary>Colours T-SQL: comments, strings, numbers, keywords, @parameters and [bracketed] or "quoted" names.</summary>
public static class SqlSyntax
{
    private static readonly HashSet<string> s_keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADD", "ALL", "ALTER", "AND", "ANY", "APPLY", "AS", "ASC", "BEGIN", "BETWEEN", "BY", "CASE", "CAST", "CATCH", "CHECK", "CLUSTERED",
        "COALESCE", "COLLATE", "COLUMN", "COMMIT", "CONSTRAINT", "CONVERT", "CREATE", "CROSS", "CURSOR", "DATABASE", "DECLARE", "DEFAULT",
        "DELETE", "DESC", "DISTINCT", "DROP", "ELSE", "END", "ESCAPE", "EXCEPT", "EXEC", "EXECUTE", "EXISTS", "FETCH", "FOR", "FOREIGN",
        "FROM", "FULL", "FUNCTION", "GO", "GRANT", "GROUP", "HAVING", "IDENTITY", "IF", "IN", "INDEX", "INNER", "INSERT", "INTERSECT",
        "INTO", "IS", "JOIN", "KEY", "LEFT", "LIKE", "MERGE", "NEXT", "NOCOUNT", "NONCLUSTERED", "NOT", "NULL", "OFFSET", "ON", "ONLY", "OR",
        "ORDER", "OUTER", "OUTPUT", "OVER", "PARTITION", "PRIMARY", "PROCEDURE", "REFERENCES", "RETURN", "RETURNS", "RIGHT", "ROLLBACK",
        "ROWS", "SCHEMA", "SELECT", "SET", "TABLE", "THEN", "TOP", "TRAN", "TRANSACTION", "TRIGGER", "TRUNCATE", "TRY", "UNION", "UNIQUE",
        "UPDATE", "USE", "USING", "VALUES", "VIEW", "WHEN", "WHERE", "WHILE", "WITH",
        "BIGINT", "BINARY", "BIT", "CHAR", "DATE", "DATETIME", "DATETIME2", "DATETIMEOFFSET", "DECIMAL", "FLOAT", "INT", "MONEY", "NCHAR",
        "NUMERIC", "NVARCHAR", "REAL", "ROWVERSION", "SMALLINT", "TIME", "TINYINT", "UNIQUEIDENTIFIER", "VARBINARY", "VARCHAR", "XML",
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
            if (c == '-' && next == '-')
            {
                i = Lexer.LineEnd(text, i);
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Comment));
            }
            else if (c == '/' && next == '*')
            {
                i = Lexer.After(text, i + 2, "*/");
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Comment));
            }
            else if (c == '\'' || (c is 'N' or 'n' && next == '\''))
            {
                i = Lexer.Doubled(text, c == '\'' ? i : i + 1, '\'');
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.StringLiteral));
            }
            else if (c == '[')
            {
                i = Lexer.Doubled(text, i, ']');
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.PropertyName));
            }
            else if (c == '"')
            {
                i = Lexer.Doubled(text, i, '"');
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.PropertyName));
            }
            else if (char.IsAsciiDigit(c))
            {
                i = Lexer.Number(text, i);
                spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Number));
            }
            else if (c is '@' or '#' || Lexer.IsWordStart(c))
            {
                i++;
                while (i < text.Length && (Lexer.IsWord(text[i]) || text[i] is '@' or '#' or '$'))
                {
                    i++;
                }

                if (c == '@')
                {
                    spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Variable));
                }
                else if (s_keywords.Contains(text[start..i]))
                {
                    spans.Add(new SyntaxSpan(start, i - start, SyntaxKind.Keyword));
                }
            }
            else
            {
                i++;
            }
        }
    }
}
