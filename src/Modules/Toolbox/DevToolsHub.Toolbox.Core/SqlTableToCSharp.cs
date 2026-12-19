using System.Globalization;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

public sealed record SqlToCSharpOptions(
    string? Namespace = null,
    bool Records = false,
    bool Annotations = true,
    bool Singular = true,
    bool DbContext = false,
    string ContextName = "AppDbContext");

/// <summary>A column of a CREATE TABLE, as read.</summary>
public sealed record SqlColumn(string Name, string SqlType, bool Nullable, bool Identity, bool Computed, bool RowVersion, int? MaxLength, string? Precision, bool HasDefault);

/// <summary>A table of a CREATE TABLE script, as read.</summary>
public sealed record SqlTable(string Schema, string Name, IReadOnlyList<SqlColumn> Columns, IReadOnlyList<string> Keys);

/// <summary>
/// Turns CREATE TABLE scripts (as SQL Server Management Studio or EF Core write them; PostgreSQL, MySQL and
/// SQLite types work too) into C# entity classes for EF Core, with data annotations and a DbContext if asked.
/// </summary>
public static class SqlTableToCSharp
{
    public static TextResult Generate(string sql, SqlToCSharpOptions? options = null)
    {
        options ??= new SqlToCSharpOptions();
        if (string.IsNullOrWhiteSpace(sql))
        {
            return new(string.Empty);
        }

        IReadOnlyList<SqlTable> tables;
        try
        {
            tables = Parse(sql);
        }
        catch (FormatException ex)
        {
            return TextResult.Fail(ex.Message);
        }

        return tables.Count == 0 ? TextResult.Fail("No CREATE TABLE found. Paste the script of one or more tables.") : new(Write(tables, options));
    }

    public static IReadOnlyList<SqlTable> Parse(string sql)
    {
        var tokens = Tokenize(sql);
        var tables = new List<SqlTable>();
        var byName = new Dictionary<string, (SqlTable Table, List<string> Keys)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tokens.Count; i++)
        {
            if (Is(tokens, i, "CREATE"))
            {
                var j = i + 1;
                while (j < tokens.Count && (Is(tokens, j, "TEMPORARY") || Is(tokens, j, "TEMP") || Is(tokens, j, "OR") || Is(tokens, j, "REPLACE")))
                {
                    j++;
                }

                if (!Is(tokens, j, "TABLE"))
                {
                    continue;
                }

                j++;
                if (Is(tokens, j, "IF") && Is(tokens, j + 1, "NOT") && Is(tokens, j + 2, "EXISTS"))
                {
                    j += 3;
                }

                var (schema, name, next) = ReadName(tokens, j);
                if (next >= tokens.Count || tokens[next].Text != "(")
                {
                    continue;
                }

                var (table, end) = ReadTable(tokens, next, schema, name);
                tables.Add(table);
                byName[name] = (table, (List<string>)table.Keys);
                i = end;
            }
            else if (Is(tokens, i, "ALTER") && Is(tokens, i + 1, "TABLE"))
            {
                // ALTER TABLE x ADD [CONSTRAINT n] PRIMARY KEY [CLUSTERED] (cols): SSMS writes keys this way sometimes.
                var (_, name, next) = ReadName(tokens, i + 2);
                var k = next;
                while (k < tokens.Count && tokens[k].Text != ";" && !Is(tokens, k, "GO") && !Is(tokens, k, "ALTER") && !Is(tokens, k, "CREATE"))
                {
                    if (Is(tokens, k, "PRIMARY") && Is(tokens, k + 1, "KEY") && byName.TryGetValue(name, out var entry) && entry.Keys.Count == 0)
                    {
                        var open = k + 2;
                        while (open < tokens.Count && tokens[open].Text != "(")
                        {
                            open++;
                        }

                        entry.Keys.AddRange(ReadColumnList(tokens, open, out _));
                    }

                    k++;
                }

                i = k - 1;
            }
        }

        return tables;
    }

    private static (SqlTable Table, int End) ReadTable(List<Token> tokens, int open, string schema, string name)
    {
        var columns = new List<SqlColumn>();
        var keys = new List<string>();
        var i = open + 1;
        while (i < tokens.Count)
        {
            // One definition runs to the next comma at this depth, or to the closing parenthesis.
            var start = i;
            var depth = 0;
            while (i < tokens.Count && !(depth == 0 && tokens[i].Text is "," or ")"))
            {
                if (tokens[i].Text == "(")
                {
                    depth++;
                }
                else if (tokens[i].Text == ")")
                {
                    depth--;
                }

                i++;
            }

            if (i >= tokens.Count)
            {
                throw new FormatException($"The column list of {name} never closes: a ) is missing.");
            }

            var def = tokens.GetRange(start, i - start);
            if (def.Count > 0)
            {
                ReadDefinition(def, columns, keys);
            }

            if (tokens[i].Text == ")")
            {
                return (new SqlTable(schema, name, columns, keys), i);
            }

            i++;
        }

        throw new FormatException($"The column list of {name} never closes: a ) is missing.");
    }

    private static void ReadDefinition(List<Token> def, List<SqlColumn> columns, List<string> keys)
    {
        var first = def[0];
        if (!first.Quoted && first.Text.ToUpperInvariant() is "CONSTRAINT" or "PRIMARY" or "FOREIGN" or "UNIQUE" or "CHECK" or "INDEX" or "KEY" or "PERIOD")
        {
            for (var k = 0; k + 1 < def.Count; k++)
            {
                if (Is(def, k, "PRIMARY") && Is(def, k + 1, "KEY"))
                {
                    var open = k + 2;
                    while (open < def.Count && def[open].Text != "(")
                    {
                        open++;
                    }

                    keys.Clear();
                    keys.AddRange(ReadColumnList(def, open, out _));
                    break;
                }
            }

            return;
        }

        var name = first.Text;
        if (def.Count > 1 && Is(def, 1, "AS"))
        {
            columns.Add(new SqlColumn(name, "computed", true, false, true, false, null, null, false));
            return;
        }

        // The type: one word ([sys].[nvarchar] → nvarchar), plus the words of "double precision",
        // "character varying" and "timestamp with time zone".
        var i = 1;
        while (i + 2 < def.Count && def[i + 1].Text == ".")
        {
            i += 2;
        }

        var type = new StringBuilder(i < def.Count ? def[i].Text : "sql_variant");
        i++;
        while (i < def.Count && !def[i].Quoted && def[i].Text.ToUpperInvariant() is "PRECISION" or "VARYING" or "WITHOUT" or "TIME" or "ZONE"
               || (Is(def, i, "WITH") && Is(def, i + 1, "TIME")))
        {
            type.Append(' ').Append(def[i].Text);
            i++;
        }

        string? args = null;
        if (i < def.Count && def[i].Text == "(")
        {
            var close = i;
            while (close < def.Count && def[close].Text != ")")
            {
                close++;
            }

            args = string.Concat(def.GetRange(i + 1, Math.Max(0, close - i - 1)).Select(t => t.Text)).Replace(",", ", ", StringComparison.Ordinal);
            i = close + 1;
        }

        var nullable = true;
        var identity = false;
        var hasDefault = false;
        var isKey = false;
        for (; i < def.Count; i++)
        {
            if (Is(def, i, "NOT") && Is(def, i + 1, "NULL"))
            {
                nullable = false;
                i++;
            }
            else if (Is(def, i, "IDENTITY") || Is(def, i, "AUTO_INCREMENT") || Is(def, i, "AUTOINCREMENT") || (Is(def, i, "GENERATED") && def.Skip(i).Any(t => t.Text.Equals("IDENTITY", StringComparison.OrdinalIgnoreCase))))
            {
                identity = true;
            }
            else if (Is(def, i, "PRIMARY") && Is(def, i + 1, "KEY"))
            {
                isKey = true;
                nullable = false;
            }
            else if (Is(def, i, "DEFAULT"))
            {
                hasDefault = true;
            }
        }

        var baseType = type.ToString().ToLowerInvariant();
        if (baseType is "serial" or "bigserial" or "smallserial")
        {
            identity = true;
            nullable = false;
        }

        int? maxLength = null;
        string? precision = null;
        if (args is not null)
        {
            if (args.Equals("max", StringComparison.OrdinalIgnoreCase))
            {
                maxLength = null;
            }
            else if (IsText(baseType) || IsBinary(baseType))
            {
                maxLength = int.TryParse(args, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
            }
            else if (baseType is "decimal" or "numeric" or "number")
            {
                precision = args;
            }
        }

        if (isKey)
        {
            keys.Clear();
            keys.Add(name);
        }

        columns.Add(new SqlColumn(name, baseType + (args is null ? string.Empty : "(" + args + ")"), nullable, identity, false,
            baseType is "rowversion" or "timestamp" && IsSqlServerTimestamp(baseType), maxLength, precision, hasDefault));
    }

    private static bool IsSqlServerTimestamp(string type) => type is "rowversion" or "timestamp";

    private static List<string> ReadColumnList(List<Token> tokens, int open, out int end)
    {
        var list = new List<string>();
        end = open;
        if (open >= tokens.Count || tokens[open].Text != "(")
        {
            return list;
        }

        var i = open + 1;
        while (i < tokens.Count && tokens[i].Text != ")")
        {
            if (tokens[i].Text != "," && !(tokens[i].Text.ToUpperInvariant() is "ASC" or "DESC" && !tokens[i].Quoted))
            {
                list.Add(tokens[i].Text);
            }

            i++;
        }

        end = i;
        return list;
    }

    private static (string Schema, string Name, int Next) ReadName(List<Token> tokens, int i)
    {
        var parts = new List<string>();
        if (i < tokens.Count && tokens[i].Text is not "(" and not ";" and not ".")
        {
            parts.Add(tokens[i].Text);
            i++;
            while (i + 1 < tokens.Count && tokens[i].Text == "." && tokens[i + 1].Text is not "(")
            {
                if (tokens[i + 1].Text != ".")
                {
                    parts.Add(tokens[i + 1].Text);
                }

                i += 2;
            }
        }

        return parts.Count switch
        {
            0 => (string.Empty, "Table", i),
            1 => (string.Empty, parts[0], i),
            _ => (parts[^2], parts[^1], i),
        };
    }

    private static bool Is(List<Token> tokens, int i, string word) =>
        i < tokens.Count && !tokens[i].Quoted && tokens[i].Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    private readonly record struct Token(string Text, bool Quoted);

    private static List<Token> Tokenize(string sql)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
            }
            else if (c is '[' or '"' or '`')
            {
                var close = c == '[' ? ']' : c;
                var sb = new StringBuilder();
                i++;
                while (i < sql.Length)
                {
                    if (sql[i] == close)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == close)
                        {
                            sb.Append(close);
                            i += 2;
                            continue;
                        }

                        break;
                    }

                    sb.Append(sql[i++]);
                }

                i++;
                tokens.Add(new Token(sb.ToString(), true));
            }
            else if (c == '\'' || ((c is 'N' or 'n') && i + 1 < sql.Length && sql[i + 1] == '\''))
            {
                i += c == '\'' ? 1 : 2;
                var sb = new StringBuilder("'");
                while (i < sql.Length)
                {
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            sb.Append("''");
                            i += 2;
                            continue;
                        }

                        break;
                    }

                    sb.Append(sql[i++]);
                }

                i++;
                tokens.Add(new Token(sb.Append('\'').ToString(), false));
            }
            else if (char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$')
            {
                var start = i;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '@' or '#' or '$'))
                {
                    i++;
                }

                tokens.Add(new Token(sql[start..i], false));
            }
            else
            {
                tokens.Add(new Token(c.ToString(), false));
                i++;
            }
        }

        return tokens;
    }

    private static bool IsText(string t) => t is "char" or "varchar" or "nchar" or "nvarchar" or "character" or "character varying" or "varchar2" or "nvarchar2";

    private static bool IsBinary(string t) => t is "binary" or "varbinary";

    /// <summary>The C# type of a SQL type, and whether it is a value type (which needs ? to be nullable).</summary>
    public static (string Type, bool ValueType) MapType(string sqlType)
    {
        var t = sqlType;
        var paren = t.IndexOf('(', StringComparison.Ordinal);
        if (paren >= 0)
        {
            t = t[..paren];
        }

        return t.Trim().ToLowerInvariant() switch
        {
            "int" or "integer" or "int4" or "serial" or "mediumint" => ("int", true),
            "bigint" or "int8" or "bigserial" => ("long", true),
            "smallint" or "int2" or "smallserial" => ("short", true),
            "tinyint" => ("byte", true),
            "bit" or "bool" or "boolean" => ("bool", true),
            "decimal" or "numeric" or "money" or "smallmoney" or "number" => ("decimal", true),
            "float" or "double" or "double precision" or "float8" => ("double", true),
            "real" or "float4" => ("float", true),
            "date" => ("DateOnly", true),
            "time" or "time without time zone" => ("TimeOnly", true),
            "datetime" or "datetime2" or "smalldatetime" or "timestamp without time zone" => ("DateTime", true),
            "datetimeoffset" or "timestamptz" or "timestamp with time zone" => ("DateTimeOffset", true),
            "timestamp" or "rowversion" => ("byte[]", false),
            "uniqueidentifier" or "uuid" => ("Guid", true),
            "binary" or "varbinary" or "image" or "blob" or "bytea" or "longblob" => ("byte[]", false),
            "sql_variant" => ("object", false),
            "interval" => ("TimeSpan", true),
            _ => ("string", false),
        };
    }

    private static string Write(IReadOnlyList<SqlTable> tables, SqlToCSharpOptions options)
    {
        var sb = new StringBuilder();
        var usings = new SortedSet<string>(StringComparer.Ordinal);
        if (options.Annotations)
        {
            usings.Add("System.ComponentModel.DataAnnotations");
            usings.Add("System.ComponentModel.DataAnnotations.Schema");
            usings.Add("Microsoft.EntityFrameworkCore"); // [PrimaryKey], [Unicode]
        }

        if (options.DbContext)
        {
            usings.Add("Microsoft.EntityFrameworkCore");
        }

        foreach (var u in usings)
        {
            sb.Append("using ").Append(u).AppendLine(";");
        }

        if (usings.Count > 0)
        {
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(options.Namespace))
        {
            sb.Append("namespace ").Append(options.Namespace.Trim()).AppendLine(";").AppendLine();
        }

        var classNames = new List<(SqlTable Table, string ClassName)>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            var className = ClassName(table.Name, options.Singular);
            var unique = className;
            for (var n = 2; !used.Add(unique); n++)
            {
                unique = className + n.ToString(CultureInfo.InvariantCulture);
            }

            classNames.Add((table, unique));
        }

        for (var t = 0; t < classNames.Count; t++)
        {
            if (t > 0)
            {
                sb.AppendLine();
            }

            WriteClass(sb, classNames[t].Table, classNames[t].ClassName, options);
        }

        if (options.DbContext)
        {
            var context = string.IsNullOrWhiteSpace(options.ContextName) ? "AppDbContext" : Identifier(options.ContextName);
            sb.AppendLine();
            sb.Append("public class ").Append(context).Append("(DbContextOptions<").Append(context).AppendLine("> options) : DbContext(options)").AppendLine("{");
            foreach (var (table, className) in classNames)
            {
                sb.Append("    public DbSet<").Append(className).Append("> ").Append(Plural(className)).AppendLine(" => Set<" + className + ">();");
            }

            var composite = options.Annotations ? [] : classNames.Where(c => c.Table.Keys.Count > 1).ToList();
            var keyless = options.Annotations ? [] : classNames.Where(c => c.Table.Keys.Count == 1).ToList();
            if (composite.Count > 0 || keyless.Count > 0)
            {
                sb.AppendLine().AppendLine("    protected override void OnModelCreating(ModelBuilder modelBuilder)").AppendLine("    {");
                foreach (var (table, className) in composite)
                {
                    var props = string.Join(", ", table.Keys.Select(k => "e." + PropertyName(k, className)));
                    sb.Append("        modelBuilder.Entity<").Append(className).Append(">().HasKey(e => new { ").Append(props).AppendLine(" });");
                }

                foreach (var (table, className) in keyless)
                {
                    sb.Append("        modelBuilder.Entity<").Append(className).Append(">().HasKey(e => e.").Append(PropertyName(table.Keys[0], className)).AppendLine(");");
                }

                sb.AppendLine("    }");
            }

            sb.AppendLine("}");
        }

        return sb.ToString();
    }

    private static void WriteClass(StringBuilder sb, SqlTable table, string className, SqlToCSharpOptions options)
    {
        if (options.Annotations)
        {
            sb.Append("[Table(\"").Append(table.Name).Append('"');
            if (table.Schema.Length > 0 && !table.Schema.Equals("dbo", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(", Schema = \"").Append(table.Schema).Append('"');
            }

            sb.AppendLine(")]");
            if (table.Keys.Count > 1)
            {
                sb.Append("[PrimaryKey(").Append(string.Join(", ", table.Keys.Select(k => "nameof(" + PropertyName(k, className) + ")"))).AppendLine(")]");
            }
        }

        sb.Append("public ").Append(options.Records ? "sealed record " : "class ").AppendLine(className).AppendLine("{");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var first = true;
        foreach (var column in table.Columns)
        {
            var name = PropertyName(column.Name, className);
            for (var n = 2; !names.Add(name); n++)
            {
                name = PropertyName(column.Name, className) + n.ToString(CultureInfo.InvariantCulture);
            }

            if (!first && options.Annotations)
            {
                sb.AppendLine();
            }

            first = false;
            var (type, valueType) = column.Computed ? ("string", false) : MapType(column.SqlType);
            if (options.Annotations)
            {
                WriteAttributes(sb, column, name, table, type);
            }

            if (column.Computed)
            {
                sb.AppendLine("    // Computed by the database: check the type.");
            }

            var nullable = column.Nullable && !(table.Keys.Count == 1 && table.Keys[0].Equals(column.Name, StringComparison.OrdinalIgnoreCase));
            var setter = options.Records ? "init" : "set";
            sb.Append("    public ");
            if (!nullable && !valueType && !column.RowVersion && !column.Computed && !column.HasDefault)
            {
                sb.Append("required ");
            }

            sb.Append(type).Append(nullable ? "?" : string.Empty).Append(' ').Append(name).Append(" { get; ").Append(setter).Append("; }");
            if (column.RowVersion && !nullable)
            {
                sb.Append(" = [];");
            }
            sb.AppendLine();
        }

        sb.AppendLine("}");
    }

    private static void WriteAttributes(StringBuilder sb, SqlColumn column, string name, SqlTable table, string type)
    {
        if (table.Keys.Count == 1 && table.Keys[0].Equals(column.Name, StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine("    [Key]");
        }

        if (column.Identity && !(table.Keys.Count == 1 && table.Keys[0].Equals(column.Name, StringComparison.OrdinalIgnoreCase) && type is "int" or "long"))
        {
            sb.AppendLine("    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]");
        }

        if (column.Computed)
        {
            sb.AppendLine("    [DatabaseGenerated(DatabaseGeneratedOption.Computed)]");
        }

        if (column.RowVersion)
        {
            sb.AppendLine("    [Timestamp]");
        }

        var columnArgs = new List<string>();
        if (name != column.Name)
        {
            columnArgs.Add("\"" + column.Name.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"");
        }

        var baseType = column.SqlType.Split('(')[0];
        if (column.Precision is not null || baseType is "money" or "smallmoney" or "datetime" or "smalldatetime" or "varchar" or "char" or "text" or "ntext" or "image" or "xml")
        {
            if (!(baseType is "varchar" or "char" && column.MaxLength is not null))
            {
                columnArgs.Add("TypeName = \"" + column.SqlType + "\"");
            }
        }

        if (columnArgs.Count > 0)
        {
            sb.Append("    [Column(").Append(string.Join(", ", columnArgs)).AppendLine(")]");
        }

        if (column.MaxLength is { } max)
        {
            sb.Append("    [MaxLength(").Append(max).AppendLine(")]");
            if (baseType is "varchar" or "char")
            {
                sb.AppendLine("    [Unicode(false)]");
            }
        }
    }

    /// <summary>A C# class name from a table name: PascalCase, without a "tbl" prefix, singular if asked.</summary>
    public static string ClassName(string table, bool singular)
    {
        var name = table;
        if (name.StartsWith("tbl", StringComparison.OrdinalIgnoreCase) && name.Length > 3 && (char.IsUpper(name[3]) || name[3] == '_'))
        {
            name = name[3..].TrimStart('_');
        }

        name = Pascal(name);
        return singular ? Singular(name) : name;
    }

    private static string PropertyName(string column, string className)
    {
        var name = Pascal(column);
        return name == className ? name + "Value" : name;
    }

    /// <summary>snake_case, kebab-case and spaces become PascalCase; names that are already cased stay as they are.</summary>
    public static string Pascal(string text)
    {
        var parts = text.Split(['_', ' ', '-', '.', '$', '#', '@'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "Column";
        }

        var allLowerOrUpper = text.All(c => !char.IsLetter(c) || char.IsLower(c)) || text.All(c => !char.IsLetter(c) || char.IsUpper(c));
        var sb = new StringBuilder();
        foreach (var part in parts)
        {
            var p = allLowerOrUpper ? part.ToLowerInvariant() : part;
            sb.Append(char.ToUpperInvariant(p[0])).Append(p.AsSpan(1));
        }

        return Identifier(sb.ToString());
    }

    private static string Identifier(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                sb.Append(c);
            }
        }

        if (sb.Length == 0 || char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    /// <summary>A simple English singular: Categories → Category, Addresses → Address, Orders → Order.</summary>
    public static string Singular(string name)
    {
        if (name.Length < 4)
        {
            return name;
        }

        if (name.EndsWith("ies", StringComparison.Ordinal))
        {
            return name[..^3] + "y";
        }

        if (name.EndsWith("sses", StringComparison.Ordinal) || name.EndsWith("xes", StringComparison.Ordinal) || name.EndsWith("ches", StringComparison.Ordinal) || name.EndsWith("shes", StringComparison.Ordinal))
        {
            return name[..^2];
        }

        if (name.EndsWith("Status", StringComparison.Ordinal) || name.EndsWith("ss", StringComparison.Ordinal) || name.EndsWith("us", StringComparison.Ordinal) || name.EndsWith("is", StringComparison.Ordinal))
        {
            return name;
        }

        return name.EndsWith('s') ? name[..^1] : name;
    }

    private static string Plural(string name)
    {
        if (name.EndsWith('y') && name.Length > 1 && !"aeiou".Contains(name[^2], StringComparison.Ordinal))
        {
            return name[..^1] + "ies";
        }

        return name.EndsWith('s') || name.EndsWith('x') || name.EndsWith("ch", StringComparison.Ordinal) || name.EndsWith("sh", StringComparison.Ordinal) ? name + "es" : name + "s";
    }
}
