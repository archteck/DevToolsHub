using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public sealed record SqlFormatOptions(bool UppercaseKeywords = true, int IndentSize = 4, bool InlineParameters = true);

public sealed record SqlFormatResult(string Text, IReadOnlyList<string> Notes);

/// <summary>
/// Formats T-SQL for reading: one clause per line, the select list and AND/OR conditions on their own lines,
/// subqueries indented. Also takes what EF Core logs ("Executed DbCommand ... [Parameters=[...]]") and what
/// SQL Server Profiler shows (exec sp_executesql N'...'), and puts the parameter values into the query.
/// </summary>
public static partial class SqlFormatter
{
    private static readonly HashSet<string> s_keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADD", "ALL", "ALTER", "AND", "ANY", "AS", "ASC", "BEGIN", "BETWEEN", "BY", "CASE", "CAST", "CHECK", "COLUMN", "COMMIT",
        "CONSTRAINT", "CONVERT", "CREATE", "CROSS", "CURRENT", "DATABASE", "DECLARE", "DEFAULT", "DELETE", "DESC", "DISTINCT",
        "DROP", "ELSE", "END", "EXCEPT", "EXEC", "EXECUTE", "EXISTS", "FETCH", "FIRST", "FOR", "FOREIGN", "FROM", "FULL", "GO",
        "GROUP", "HAVING", "IF", "IN", "INDEX", "INNER", "INSERT", "INTERSECT", "INTO", "IS", "JOIN", "KEY", "LEFT", "LIKE",
        "MERGE", "NEXT", "NOT", "NULL", "OFFSET", "ON", "ONLY", "OR", "ORDER", "OUTER", "OUTPUT", "OVER", "PARTITION", "PRIMARY",
        "PROCEDURE", "REFERENCES", "RETURN", "RIGHT", "ROLLBACK", "ROW", "ROWS", "SELECT", "SET", "TABLE", "THEN", "TOP",
        "TRANSACTION", "TRUNCATE", "UNION", "UNIQUE", "UPDATE", "USING", "VALUES", "VIEW", "WHEN", "WHERE", "WHILE", "WITH",
        "APPLY", "MATCHED", "TARGET", "SOURCE", "NOCOUNT", "OPTION", "PIVOT", "UNPIVOT", "COALESCE", "ISNULL", "COUNT", "SUM",
        "MIN", "MAX", "AVG", "ROW_NUMBER", "RANK", "DENSE_RANK", "IIF", "TRY_CAST", "TRY_CONVERT",
    };

    /// <summary>Words that start a new line at the current level.</summary>
    private static readonly string[][] s_clauses =
    [
        ["SELECT"], ["FROM"], ["WHERE"], ["GROUP", "BY"], ["ORDER", "BY"], ["HAVING"], ["UNION", "ALL"], ["UNION"], ["EXCEPT"],
        ["INTERSECT"], ["INNER", "JOIN"], ["LEFT", "OUTER", "JOIN"], ["LEFT", "JOIN"], ["RIGHT", "OUTER", "JOIN"], ["RIGHT", "JOIN"],
        ["FULL", "OUTER", "JOIN"], ["FULL", "JOIN"], ["CROSS", "JOIN"], ["CROSS", "APPLY"], ["OUTER", "APPLY"], ["JOIN"],
        ["INSERT", "INTO"], ["INSERT"], ["VALUES"], ["UPDATE"], ["SET"], ["DELETE"], ["OUTPUT"], ["OFFSET"], ["FETCH"], ["WITH"],
        ["MERGE"], ["USING"], ["WHEN"], ["OPTION"], ["DECLARE"],
    ];

    public static SqlFormatResult Format(string text, SqlFormatOptions? options = null)
    {
        options ??= new SqlFormatOptions();
        var notes = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return new SqlFormatResult(string.Empty, notes);
        }

        var (sql, parameters) = Extract(text.Trim(), notes);
        if (parameters.Count > 0)
        {
            if (options.InlineParameters)
            {
                sql = Inline(sql, parameters);
                notes.Add($"{parameters.Count} parameter value{(parameters.Count == 1 ? string.Empty : "s")} put into the query.");
            }
            else
            {
                sql = string.Join('\n', parameters.Select(p => $"DECLARE {p.Name} {p.SqlType} = {p.Literal};")) + "\n\n" + sql;
            }
        }

        var formatted = Layout(Tokenize(sql), options);
        return new SqlFormatResult(formatted, notes);
    }

    internal sealed record SqlParameter(string Name, string Literal, string SqlType);

    /// <summary>Finds the SQL and its parameters in an EF Core log entry or an sp_executesql call; else the text as it is.</summary>
    private static (string Sql, List<SqlParameter> Parameters) Extract(string text, List<string> notes)
    {
        var exec = ExecuteSqlRegex().Match(text);
        if (exec.Success)
        {
            notes.Add("Read as an sp_executesql call (SQL Server Profiler, Extended Events).");
            var sql = exec.Groups["sql"].Value.Replace("''", "'", StringComparison.Ordinal);
            var types = ParamDefRegex().Matches(exec.Groups["defs"].Value.Replace("''", "'", StringComparison.Ordinal))
                .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["type"].Value.Trim(), StringComparer.OrdinalIgnoreCase);
            var parameters = new List<SqlParameter>();
            foreach (Match m in ExecValueRegex().Matches(exec.Groups["values"].Value))
            {
                var name = m.Groups["name"].Value;
                parameters.Add(new SqlParameter(name, m.Groups["value"].Value.Trim(), types.GetValueOrDefault(name, "sql_variant")));
            }

            return (sql, parameters);
        }

        var ef = EfParametersRegex().Match(text);
        if (ef.Success)
        {
            notes.Add("Read as an EF Core log entry.");
            var sql = text[(ef.Index + ef.Length)..].Trim();
            var parameters = new List<SqlParameter>();
            foreach (Match m in EfParameterRegex().Matches(ef.Groups["list"].Value))
            {
                var name = m.Groups["name"].Value;
                var details = m.Groups["details"].Value;
                var dbType = DbTypeRegex().Match(details) is { Success: true } d ? d.Groups[1].Value : null;
                var size = SizeRegex().Match(details) is { Success: true } s ? s.Groups[1].Value : null;
                if (m.Groups["null"].Success)
                {
                    parameters.Add(new SqlParameter(name, "NULL", SqlTypeFor(dbType, size, null)));
                    continue;
                }

                var raw = m.Groups["value"].Value.Replace("''", "'", StringComparison.Ordinal);
                if (raw == "?")
                {
                    notes.Add("The log hides the values ('?'). Turn on EnableSensitiveDataLogging() in development to see them.");
                    return (sql, []);
                }

                parameters.Add(new SqlParameter(name, Literal(raw, dbType), SqlTypeFor(dbType, size, raw)));
            }

            return (sql, parameters);
        }

        return (text, []);
    }

    private static string Literal(string value, string? dbType)
    {
        switch (dbType)
        {
            case "Boolean":
                return value.Equals("True", StringComparison.OrdinalIgnoreCase) ? "1" : "0";
            case "Int16" or "Int32" or "Int64" or "Byte" or "Decimal" or "Double" or "Single" or "Currency":
                return value;
        }

        if (dbType is null && NumberRegex().IsMatch(value))
        {
            return value;
        }

        if (dbType is null && (value.Equals("True", StringComparison.Ordinal) || value.Equals("False", StringComparison.Ordinal)))
        {
            return value == "True" ? "1" : "0";
        }

        var prefix = dbType is "AnsiString" or "AnsiStringFixedLength" or "DateTime" or "DateTime2" or "DateTimeOffset" or "Date" or "Time" or "Guid" ? string.Empty : "N";
        return prefix + "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private static string SqlTypeFor(string? dbType, string? size, string? value) => dbType switch
    {
        "Int32" => "int",
        "Int64" => "bigint",
        "Int16" => "smallint",
        "Byte" => "tinyint",
        "Boolean" => "bit",
        "Decimal" or "Currency" => "decimal(18, 2)",
        "Double" => "float",
        "Single" => "real",
        "Guid" => "uniqueidentifier",
        "DateTime" => "datetime",
        "DateTime2" => "datetime2",
        "DateTimeOffset" => "datetimeoffset",
        "Date" => "date",
        "Time" => "time",
        "AnsiString" => $"varchar({size ?? "max"})",
        "Binary" => $"varbinary({size ?? "max"})",
        _ when value is not null && NumberRegex().IsMatch(value) => value.Contains('.', StringComparison.Ordinal) ? "decimal(18, 4)" : "int",
        _ => $"nvarchar({(size is null or "-1" ? "max" : size)})",
    };

    private static string Inline(string sql, List<SqlParameter> parameters)
    {
        var map = parameters.ToDictionary(p => p.Name, p => p.Literal, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        foreach (var token in Tokenize(sql))
        {
            sb.Append(token.Kind == TokenKind.Word && token.Text.StartsWith('@') && map.TryGetValue(token.Text, out var literal) ? literal : token.Text);
        }

        return sb.ToString();
    }

    internal enum TokenKind
    {
        Space,
        Word,
        String,
        Comment,
        Number,
        Symbol,
    }

    internal readonly record struct Token(TokenKind Kind, string Text);

    internal static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var start = i;
            if (char.IsWhiteSpace(c))
            {
                while (i < sql.Length && char.IsWhiteSpace(sql[i]))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Space, sql[start..i]));
            }
            else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Comment, sql[start..i].TrimEnd()));
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
                tokens.Add(new Token(TokenKind.Comment, sql[start..i]));
            }
            else if (c == '\'' || ((c == 'N' || c == 'n') && i + 1 < sql.Length && sql[i + 1] == '\''))
            {
                i += c == '\'' ? 1 : 2;
                while (i < sql.Length)
                {
                    if (sql[i] == '\'' && i + 1 < sql.Length && sql[i + 1] == '\'')
                    {
                        i += 2;
                    }
                    else if (sql[i] == '\'')
                    {
                        i++;
                        break;
                    }
                    else
                    {
                        i++;
                    }
                }

                tokens.Add(new Token(TokenKind.String, sql[start..i]));
            }
            else if (c == '[' || c == '"')
            {
                var close = c == '[' ? ']' : '"';
                i++;
                while (i < sql.Length && sql[i] != close)
                {
                    i++;
                }

                i = Math.Min(sql.Length, i + 1);
                tokens.Add(new Token(TokenKind.Word, sql[start..i]));
            }
            else if (char.IsLetter(c) || c is '_' or '@' or '#')
            {
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '@' or '#' or '$'))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Word, sql[start..i]));
            }
            else if (char.IsDigit(c))
            {
                while (i < sql.Length && (char.IsDigit(sql[i]) || sql[i] == '.'))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Number, sql[start..i]));
            }
            else
            {
                i++;
                if (i < sql.Length && ((c is '<' or '>' or '!' && sql[i] == '=') || (c == '<' && sql[i] == '>')))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Symbol, sql[start..i]));
            }
        }

        return tokens;
    }

    private static string Layout(List<Token> all, SqlFormatOptions options)
    {
        var tokens = all.Where(t => t.Kind != TokenKind.Space).ToList();
        var sb = new StringBuilder();
        var indent = 0;
        var pad = new string(' ', options.IndentSize);
        var clause = string.Empty;
        var stack = new Stack<(int Indent, string Clause, bool Block)>();
        var caseDepth = 0;
        var lineStart = true;

        void NewLine(int extra = 0)
        {
            while (sb.Length > 0 && sb[^1] == ' ')
            {
                sb.Length--;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            for (var k = 0; k < indent + extra; k++)
            {
                sb.Append(pad);
            }

            lineStart = true;
        }

        void Write(string text, bool spaceBefore = true)
        {
            if (!lineStart && spaceBefore && sb.Length > 0 && sb[^1] is not ('(' or ' ' or '.'))
            {
                sb.Append(' ');
            }

            sb.Append(text);
            lineStart = false;
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var upper = t.Text.ToUpperInvariant();
            var text = t.Kind == TokenKind.Word && s_keywords.Contains(t.Text) && options.UppercaseKeywords ? upper : t.Text;

            if (t.Kind == TokenKind.Comment)
            {
                if (t.Text.StartsWith("--", StringComparison.Ordinal))
                {
                    Write(t.Text);
                    NewLine(1);
                }
                else
                {
                    Write(t.Text);
                }

                continue;
            }

            if (t.Kind == TokenKind.Word && caseDepth == 0 && MatchClause(tokens, i) is { } words)
            {
                var name = string.Join(' ', words.Select(w => w.ToUpperInvariant()));
                if (name == "WITH" && i + 1 < tokens.Count && tokens[i + 1].Text == "(")
                {
                    // A table hint: FROM Books WITH (NOLOCK).
                    Write(text);
                    continue;
                }

                if (name is "WHEN" && clause != "MERGE" && clause != "WHEN")
                {
                    Write(text);
                    continue;
                }

                NewLine();
                for (var w = 0; w < words.Count; w++)
                {
                    var word = tokens[i + w].Text;
                    Write(options.UppercaseKeywords ? word.ToUpperInvariant() : word);
                }

                i += words.Count - 1;
                clause = name;
                if (name == "SELECT")
                {
                    i = WriteSelectModifiers(tokens, i, options, Write);
                }

                if (name is "SELECT" or "SET" or "GROUP BY" or "ORDER BY" or "VALUES" or "DECLARE")
                {
                    // the list goes on the next lines when it has commas, else stays on the line
                    if (ListHasComma(tokens, i + 1))
                    {
                        NewLine(1);
                    }
                }

                continue;
            }

            switch (upper)
            {
                case "CASE":
                    caseDepth++;
                    Write(text);
                    continue;
                case "END" when caseDepth > 0:
                    caseDepth--;
                    Write(text);
                    continue;
                case "AND" or "OR" when caseDepth == 0 && clause is "WHERE" or "HAVING" or "ON" or "JOIN" or "INNER JOIN" or "LEFT JOIN"
                    or "LEFT OUTER JOIN" or "RIGHT JOIN" or "RIGHT OUTER JOIN" or "FULL JOIN" or "FULL OUTER JOIN" && !BetweenAnd(tokens, i):
                    NewLine(1);
                    Write(text);
                    continue;
                case "ON" when caseDepth == 0 && clause.EndsWith("JOIN", StringComparison.Ordinal):
                    NewLine(1);
                    Write(text);
                    clause = "ON";
                    continue;
            }

            if (t.Text == "(")
            {
                var subquery = i + 1 < tokens.Count && tokens[i + 1].Text.Equals("SELECT", StringComparison.OrdinalIgnoreCase);
                Write("(", spaceBefore: i > 0 && tokens[i - 1].Kind != TokenKind.Word || (i > 0 && s_keywords.Contains(tokens[i - 1].Text) && !IsFunction(tokens[i - 1].Text)));
                stack.Push((indent, clause, subquery));
                if (subquery)
                {
                    indent++;
                }

                continue;
            }

            if (t.Text == ")")
            {
                var (savedIndent, savedClause, block) = stack.Count > 0 ? stack.Pop() : (indent, clause, false);
                indent = savedIndent;
                clause = savedClause;
                if (block)
                {
                    NewLine();
                }

                Write(")", spaceBefore: false);
                continue;
            }

            if (t.Text == ",")
            {
                Write(",", spaceBefore: false);
                if (stack.Count == 0 || stack.Peek().Block)
                {
                    if (clause is "SELECT" or "SET" or "GROUP BY" or "ORDER BY" or "DECLARE" && caseDepth == 0)
                    {
                        NewLine(1);
                    }
                }

                continue;
            }

            if (t.Text == ";")
            {
                Write(";", spaceBefore: false);
                sb.Append('\n');
                lineStart = true;
                clause = string.Empty;
                continue;
            }

            if (t.Text == ".")
            {
                Write(".", spaceBefore: false);
                continue;
            }

            var noSpace = sb.Length > 0 && sb[^1] == '.';
            Write(text, spaceBefore: !noSpace);
        }

        return string.Join('\n', sb.ToString().Split('\n').Select(l => l.TrimEnd())).Trim() + "\n";
    }

    /// <summary>Keeps DISTINCT and TOP (n) on the SELECT line; returns the index of the last token written.</summary>
    private static int WriteSelectModifiers(List<Token> tokens, int i, SqlFormatOptions options, Action<string, bool> write)
    {
        string Word(string w) => options.UppercaseKeywords ? w.ToUpperInvariant() : w;
        while (i + 1 < tokens.Count)
        {
            var next = tokens[i + 1].Text;
            if (next.Equals("DISTINCT", StringComparison.OrdinalIgnoreCase) || next.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                write(Word(next), true);
                i++;
            }
            else if (next.Equals("TOP", StringComparison.OrdinalIgnoreCase))
            {
                write(Word(next), true);
                i++;
                if (i + 1 < tokens.Count && tokens[i + 1].Text == "(")
                {
                    var depth = 0;
                    do
                    {
                        i++;
                        var text = tokens[i].Text;
                        depth += text == "(" ? 1 : text == ")" ? -1 : 0;
                        write(text, false);
                    }
                    while (depth > 0 && i + 1 < tokens.Count);
                }
                else if (i + 1 < tokens.Count)
                {
                    write(tokens[++i].Text, true);
                }

                while (i + 1 < tokens.Count && (tokens[i + 1].Text.Equals("PERCENT", StringComparison.OrdinalIgnoreCase)
                       || tokens[i + 1].Text.Equals("WITH", StringComparison.OrdinalIgnoreCase) && i + 2 < tokens.Count
                       && tokens[i + 2].Text.Equals("TIES", StringComparison.OrdinalIgnoreCase)))
                {
                    var count = tokens[i + 1].Text.Equals("WITH", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                    for (var k = 0; k < count; k++)
                    {
                        write(Word(tokens[++i].Text), true);
                    }
                }
            }
            else
            {
                break;
            }
        }

        return i;
    }

    private static bool IsFunction(string word) =>
        word.ToUpperInvariant() is "COUNT" or "SUM" or "MIN" or "MAX" or "AVG" or "CAST" or "CONVERT" or "COALESCE" or "ISNULL" or "ROW_NUMBER"
            or "RANK" or "DENSE_RANK" or "IIF" or "TRY_CAST" or "TRY_CONVERT" or "OVER" or "TOP";

    private static List<string>? MatchClause(List<Token> tokens, int i)
    {
        foreach (var clause in s_clauses)
        {
            if (i + clause.Length > tokens.Count)
            {
                continue;
            }

            var ok = true;
            for (var w = 0; w < clause.Length && ok; w++)
            {
                ok = tokens[i + w].Kind == TokenKind.Word && tokens[i + w].Text.Equals(clause[w], StringComparison.OrdinalIgnoreCase);
            }

            if (ok)
            {
                return [.. clause];
            }
        }

        return null;
    }

    /// <summary>True when the list after a clause has a comma before the next clause, at the same depth.</summary>
    private static bool ListHasComma(List<Token> tokens, int from)
    {
        var depth = 0;
        for (var i = from; i < tokens.Count; i++)
        {
            var text = tokens[i].Text;
            if (text == "(")
            {
                depth++;
            }
            else if (text == ")")
            {
                if (--depth < 0)
                {
                    return false;
                }
            }
            else if (depth == 0 && text == ",")
            {
                return true;
            }
            else if (depth == 0 && (text == ";" || (tokens[i].Kind == TokenKind.Word && MatchClause(tokens, i) is not null)))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>The AND of "BETWEEN a AND b" stays on the line.</summary>
    private static bool BetweenAnd(List<Token> tokens, int i)
    {
        for (var k = i - 1; k >= Math.Max(0, i - 4); k--)
        {
            if (tokens[k].Text.Equals("BETWEEN", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (tokens[k].Text.Equals("AND", StringComparison.OrdinalIgnoreCase) || tokens[k].Text.Equals("OR", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^\s*exec(?:ute)?\s+sp_executesql\s+N'(?<sql>(?:[^']|'')*)'\s*(?:,\s*N'(?<defs>(?:[^']|'')*)'\s*(?:,(?<values>.*))?)?;?\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ExecuteSqlRegex();

    [GeneratedRegex(@"(?<name>@\w+)\s+(?<type>[\w]+(?:\s*\([^)]*\))?)")]
    private static partial Regex ParamDefRegex();

    [GeneratedRegex(@"(?<name>@\w+)\s*=\s*(?<value>N?'(?:[^']|'')*'|[^,]+)")]
    private static partial Regex ExecValueRegex();

    [GeneratedRegex(@"\[Parameters=\[(?<list>.*?)\]\s*,\s*CommandType=[^\]]*\]", RegexOptions.Singleline)]
    private static partial Regex EfParametersRegex();

    [GeneratedRegex(@"(?<name>@\w+)=(?:(?<null>NULL)|'(?<value>(?:[^']|'')*)')(?<details>(?:\s*\([^)]*\))*)")]
    private static partial Regex EfParameterRegex();

    [GeneratedRegex(@"DbType\s*=\s*(\w+)")]
    private static partial Regex DbTypeRegex();

    [GeneratedRegex(@"Size\s*=\s*(-?\d+)")]
    private static partial Regex SizeRegex();

    [GeneratedRegex(@"^-?\d+(\.\d+)?$")]
    private static partial Regex NumberRegex();
}
