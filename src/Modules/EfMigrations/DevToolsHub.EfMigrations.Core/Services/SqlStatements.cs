using System.Text;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>
/// Looks for the statements that delete, change or block in the T-SQL of <c>migrationBuilder.Sql</c>. It isn't a SQL
/// parser: it reads words, leaving out comments, strings and the bodies of procedures, triggers, functions and views.
/// </summary>
internal static class SqlStatements
{
    private const int MaxNesting = 4;

    private static readonly HashSet<string> SafeProcedures = new(StringComparer.OrdinalIgnoreCase)
    {
        "sp_rename", "sp_addextendedproperty", "sp_updateextendedproperty", "sp_dropextendedproperty", "sp_refreshview", "sp_refreshsqlmodule",
        "sp_recompile", "sp_addrolemember", "sp_droprolemember", "sp_fulltext_database",
    };

    private enum TokenKind
    {
        Word,
        Name,
        Text,
        Symbol,
    }

    /// <summary>What the script does, one entry per statement. <paramref name="fills"/>: it can put rows in tables.</summary>
    public static IReadOnlyList<(RiskKind Kind, string Subject, string Detail)> Read(string sql, bool sqlServer, out bool fills)
    {
        var found = new List<(RiskKind, string, string)>();
        fills = false;
        Read(sql, sqlServer, found, ref fills, 0);
        return found.Distinct().ToList();
    }

    private static void Read(string sql, bool sqlServer, List<(RiskKind, string, string)> found, ref bool fills, int nesting)
    {
        foreach (var batch in Batches(Tokens(sql)))
        {
            if (!DefinesModule(batch))
            {
                ReadBatch(batch, sqlServer, found, ref fills, nesting);
            }
        }
    }

    private static void ReadBatch(List<Token> t, bool sqlServer, List<(RiskKind, string, string)> found, ref bool fills, int nesting)
    {
        for (var i = 0; i < t.Count; i++)
        {
            if (t[i].Kind != TokenKind.Word)
            {
                continue;
            }

            var previous = i > 0 && t[i - 1].Kind == TokenKind.Word ? t[i - 1].Upper : string.Empty;
            switch (t[i].Upper)
            {
                case "DROP" when Is(t, i + 1, "TABLE"):
                    var dropped = NameAt(t, i + 2);
                    if (!IsTemporary(dropped))
                    {
                        found.Add((RiskKind.DeletesData, dropped, "The SQL drops this table with every row in it."));
                    }

                    break;
                case "DROP" when Is(t, i + 1, "COLUMN"):
                    found.Add((RiskKind.DeletesData, $"{AlteredTable(t, i)}.{NameAt(t, i + 2)}", "The SQL drops this column with everything in it."));
                    break;
                case "DROP" when Is(t, i + 1, "DATABASE"):
                    found.Add((RiskKind.DeletesData, NameAt(t, i + 2), "The SQL drops a whole database."));
                    break;
                case "TRUNCATE" when Is(t, i + 1, "TABLE"):
                    var emptied = NameAt(t, i + 2);
                    if (!IsTemporary(emptied))
                    {
                        found.Add((RiskKind.DeletesData, emptied, "The SQL empties this table."));
                    }

                    break;
                case "DELETE" when previous is not ("ON" or "FOR" or "AFTER" or "OF" or "GRANT" or "DENY" or "REVOKE") && !IsSymbol(t, i - 1, ","):
                    var from = AfterTop(t, i + 1);
                    var deletedFrom = previous == "THEN" ? "MERGE" : Unaliased(t, i, NameAt(t, Is(t, from, "FROM") ? from + 1 : from));
                    if (!IsTemporary(deletedFrom))
                    {
                        found.Add((RiskKind.DeletesData, deletedFrom, "The SQL deletes rows. Check which ones with a SELECT first."));
                    }

                    break;
                case "MERGE" when previous is not ("INNER" or "LEFT" or "RIGHT" or "FULL" or "OPTION") && !Is(t, i + 1, "JOIN") && !Is(t, i + 1, "UNION"):
                    fills = true;
                    var into = AfterTop(t, i + 1);
                    found.Add((RiskKind.ChangesData, NameAt(t, Is(t, into, "INTO") ? into + 1 : into), "The SQL merges rows into this table, and can overwrite the ones it has."));
                    break;
                case "UPDATE" when previous is not ("ON" or "FOR" or "AFTER" or "OF" or "THEN" or "GRANT" or "DENY" or "REVOKE")
                                   && !IsSymbol(t, i - 1, ",") && !IsSymbol(t, i + 1, "(") && !Is(t, i + 1, "STATISTICS"):
                    var updated = Unaliased(t, i, NameAt(t, AfterTop(t, i + 1)));
                    if (!IsTemporary(updated))
                    {
                        found.Add((RiskKind.ChangesData, updated, "The SQL overwrites values, and reverting doesn't bring the old ones back unless Down says how."));
                    }

                    break;
                case "INSERT":
                    fills = true;
                    break;
                case "INTO" when previous != "INSERT":
                    fills = true;
                    break;
                case "ALTER" when Is(t, i + 1, "COLUMN"):
                    found.Add((RiskKind.CantTell, $"{AlteredTable(t, i)}.{NameAt(t, i + 2)}", "The SQL changes this column, and doesn't say what it was before: check that the values fit."));
                    break;
                case "INDEX" when sqlServer && (previous is "CREATE" or "UNIQUE" or "CLUSTERED" or "NONCLUSTERED" or "COLUMNSTORE") && !SaysOnline(t, i):
                    var on = t.FindIndex(i, x => x.Upper == "ON");
                    var indexed = on < 0 ? NameAt(t, i + 1) : NameAt(t, on + 1);
                    if (!IsTemporary(indexed))
                    {
                        found.Add((RiskKind.Blocks, indexed, "The SQL creates an index: nobody can write to the table until it's built. WITH (ONLINE = ON) avoids it on Enterprise edition and Azure SQL."));
                    }

                    break;
                case "EXEC" or "EXECUTE" when previous != "GRANT" && previous != "AS":
                    ReadExec(t, i, sqlServer, found, ref fills, nesting);
                    break;
            }
        }
    }

    /// <summary><c>EXEC('...')</c> and <c>sp_executesql N'...'</c> hold SQL as text: read that too.</summary>
    private static void ReadExec(List<Token> t, int at, bool sqlServer, List<(RiskKind, string, string)> found, ref bool fills, int nesting)
    {
        if (Is(t, at + 1, "AS"))
        {
            return;
        }

        var name = NameAt(t, at + 1);
        var shortName = name[(name.LastIndexOf('.') + 1)..];
        var text = IsSymbol(t, at + 1, "(") && IsSymbol(t, at + 3, ")") ? at + 2
            : shortName.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase) ? t.FindIndex(at, x => x.Kind == TokenKind.Text)
            : -1;
        if (text >= 0 && text <= at + 6 && text < t.Count && t[text].Kind == TokenKind.Text && !IsSymbol(t, text + 1, "+") && nesting < MaxNesting)
        {
            Read(t[text].Value, sqlServer, found, ref fills, nesting + 1);
            return;
        }

        if (SafeProcedures.Contains(shortName))
        {
            return;
        }

        fills = true;
        found.Add((RiskKind.CantTell, "SQL", IsSymbol(t, at + 1, "(") || shortName.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase)
            ? "The SQL is put together while it runs: read it."
            : $"The SQL runs the procedure {name}: what it does isn't in the migration."));
    }

    /// <summary>Creating a procedure, function, trigger or view doesn't run what is in it.</summary>
    private static bool DefinesModule(List<Token> t)
    {
        var i = 0;
        if (Is(t, 0, "CREATE"))
        {
            i = Is(t, 1, "OR") && Is(t, 2, "ALTER") ? 3 : 1;
        }
        else if (Is(t, 0, "ALTER"))
        {
            i = 1;
        }

        return i > 0 && i < t.Count && t[i].Kind == TokenKind.Word && t[i].Upper is "PROC" or "PROCEDURE" or "FUNCTION" or "TRIGGER" or "VIEW";
    }

    private static bool SaysOnline(List<Token> t, int from)
    {
        for (var i = from; i < t.Count && !IsSymbol(t, i, ";"); i++)
        {
            if (Is(t, i, "ONLINE") && IsSymbol(t, i + 1, "=") && Is(t, i + 2, "ON"))
            {
                return true;
            }
        }

        return false;
    }

    private static string AlteredTable(List<Token> t, int before)
    {
        for (var i = before - 1; i > 0; i--)
        {
            if (Is(t, i, "TABLE") && Is(t, i - 1, "ALTER"))
            {
                return NameAt(t, i + 1);
            }
        }

        return "?";
    }

    private static int AfterTop(List<Token> t, int at)
    {
        if (!Is(t, at, "TOP"))
        {
            return at;
        }

        at++;
        if (IsSymbol(t, at, "("))
        {
            while (at < t.Count && !IsSymbol(t, at, ")"))
            {
                at++;
            }
        }

        return Is(t, at + 1, "PERCENT") ? at + 2 : at + 1;
    }

    /// <summary>The name at a position, with its schema, after an IF EXISTS.</summary>
    private static string NameAt(List<Token> t, int at)
    {
        if (Is(t, at, "IF") && Is(t, at + 1, "EXISTS"))
        {
            at += 2;
        }

        var name = new StringBuilder();
        for (var i = at; i < t.Count; i++)
        {
            if (IsSymbol(t, i, "."))
            {
                name.Append('.');
            }
            else if (t[i].Kind is TokenKind.Word or TokenKind.Name && (name.Length == 0 || name[^1] == '.'))
            {
                name.Append(t[i].Value);
            }
            else
            {
                break;
            }
        }

        var text = name.ToString();
        return text.Length == 0 ? "SQL" : text.StartsWith("dbo.", StringComparison.OrdinalIgnoreCase) ? text[4..] : text;
    }

    /// <summary><c>DELETE o FROM Orders AS o</c>: the table behind the alias.</summary>
    private static string Unaliased(List<Token> t, int statement, string name)
    {
        for (var i = statement + 1; i < t.Count && !IsSymbol(t, i, ";"); i++)
        {
            if (Is(t, i, "FROM") || Is(t, i, "JOIN"))
            {
                var end = i + 1;
                while (IsSymbol(t, end + 1, "."))
                {
                    end += 2;
                }

                var alias = Is(t, end + 1, "AS") ? end + 2 : end + 1;
                if (alias < t.Count && t[alias].Kind is TokenKind.Word or TokenKind.Name && t[alias].Value.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return NameAt(t, i + 1);
                }
            }
        }

        return name;
    }

    private static bool IsTemporary(string name) => name.Length > 0 && name[0] is '#' or '@';

    private static bool Is(List<Token> t, int i, string word) => i >= 0 && i < t.Count && t[i].Kind == TokenKind.Word && t[i].Upper == word;

    private static bool IsSymbol(List<Token> t, int i, string symbol) => i >= 0 && i < t.Count && t[i].Kind == TokenKind.Symbol && t[i].Value == symbol;

    /// <summary>EF Core splits the script where a line is only GO, as the SQL Server tools do.</summary>
    private static IEnumerable<List<Token>> Batches(List<Token> tokens)
    {
        var batch = new List<Token>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var alone = tokens[i].StartsLine && (i + 1 == tokens.Count || tokens[i + 1].StartsLine || (char.IsDigit(tokens[i + 1].Value[0]) && (i + 2 == tokens.Count || tokens[i + 2].StartsLine)));
            if (alone && tokens[i].Kind == TokenKind.Word && tokens[i].Upper == "GO")
            {
                yield return batch;
                batch = [];
            }
            else
            {
                batch.Add(tokens[i]);
            }
        }

        yield return batch;
    }

    private static List<Token> Tokens(string sql)
    {
        var tokens = new List<Token>();
        var startsLine = true;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c == '\n')
            {
                startsLine = true;
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && At(sql, i + 1) == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && At(sql, i + 1) == '*')
            {
                var depth = 1;
                i += 2;
                while (i < sql.Length && depth > 0)
                {
                    var step = At(sql, i) == '*' && At(sql, i + 1) == '/' ? -1 : At(sql, i) == '/' && At(sql, i + 1) == '*' ? 1 : 0;
                    depth += step;
                    i += step == 0 ? 1 : 2;
                }
            }
            else if (c is '\'' or '"' or '[' || (c is 'N' or 'n' && At(sql, i + 1) == '\''))
            {
                var open = c is 'N' or 'n' ? '\'' : c;
                i += c is 'N' or 'n' ? 2 : 1;
                var value = Quoted(sql, ref i, open == '[' ? ']' : open);
                tokens.Add(new Token(open == '\'' ? TokenKind.Text : TokenKind.Name, value, startsLine));
                startsLine = false;
            }
            else if (char.IsLetterOrDigit(c) || c is '_' or '#' or '@')
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '#' or '@' or '$'))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Word, sql[start..i], startsLine));
                startsLine = false;
            }
            else
            {
                tokens.Add(new Token(TokenKind.Symbol, c.ToString(), startsLine));
                startsLine = false;
                i++;
            }
        }

        return tokens;
    }

    /// <summary>The text up to the closing quote; a doubled quote is one of the text.</summary>
    private static string Quoted(string sql, ref int i, char close)
    {
        var text = new StringBuilder();
        while (i < sql.Length)
        {
            if (sql[i] == close)
            {
                if (At(sql, i + 1) != close)
                {
                    i++;
                    break;
                }

                i++;
            }

            text.Append(sql[i]);
            i++;
        }

        return text.ToString();
    }

    private static char At(string text, int i) => i < text.Length ? text[i] : '\0';

    private sealed record Token(TokenKind Kind, string Value, bool StartsLine)
    {
        public string Upper { get; } = Kind == TokenKind.Word ? Value.ToUpperInvariant() : string.Empty;
    }
}
