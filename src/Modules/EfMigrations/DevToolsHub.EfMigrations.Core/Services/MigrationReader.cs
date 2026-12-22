using System.Text;
using DevToolsHub.EfMigrations.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>Reads the calls on the MigrationBuilder in one Up or Down method.</summary>
internal sealed class MigrationReader(CompilationUnitSyntax root, MethodDeclarationSyntax method, bool sqlServer, HashSet<string> newTables)
{
    private const string SameDefault = "Every row gets the default value";

    /// <summary>The first parameters of each call, for arguments written without their name.</summary>
    private static readonly Dictionary<string, string[]> Parameters = new(StringComparer.Ordinal)
    {
        ["DropTable"] = ["name", "schema"],
        ["DropColumn"] = ["name", "table", "schema"],
        ["AddColumn"] = ["name", "table", "type", "unicode", "maxLength", "rowVersion", "schema", "nullable", "defaultValue", "defaultValueSql", "computedColumnSql"],
        ["AlterColumn"] =
        [
            "name", "table", "type", "unicode", "maxLength", "rowVersion", "schema", "nullable", "defaultValue", "defaultValueSql", "computedColumnSql",
            "oldClrType", "oldType", "oldUnicode", "oldMaxLength", "oldRowVersion", "oldNullable", "oldDefaultValue", "oldDefaultValueSql", "oldComputedColumnSql",
        ],
        ["CreateIndex"] = ["name", "table", "columns", "schema", "unique"],
        ["AddPrimaryKey"] = ["name", "table", "columns", "schema"],
        ["AddUniqueConstraint"] = ["name", "table", "columns", "schema"],
        ["DropPrimaryKey"] = ["name", "table", "schema"],
        ["AddForeignKey"] = ["name", "table", "columns", "principalTable", "schema"],
        ["AddCheckConstraint"] = ["name", "table", "sql", "schema"],
        ["CreateTable"] = ["name", "columns", "schema"],
        ["RenameTable"] = ["name", "schema", "newName", "newSchema"],
        ["DeleteData"] = ["table"],
        ["UpdateData"] = ["table"],
        ["InsertData"] = ["table"],
        ["AlterTable"] = ["name", "schema"],
        ["Sql"] = ["sql", "suppressTransaction"],
    };

    /// <summary>Calls that neither touch rows nor keep a table busy.</summary>
    private static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
    {
        "EnsureSchema", "DropSchema", "CreateSequence", "AlterSequence", "RenameSequence", "RestartSequence", "DropSequence", "RenameColumn", "RenameIndex",
        "DropIndex", "DropForeignKey", "DropUniqueConstraint", "DropCheckConstraint", "InsertData", "AlterDatabase", "IsSqlServer", "IsSqlite", "IsNpgsql",
        "IsMySql", "IsOracle", "IsInMemory", "GetType", "ToString", "Equals", "GetHashCode",
    };

    private readonly List<MigrationRisk> _found = [];
    private readonly HashSet<string> _created = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dropped = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Columns added here that give every existing row the same value.</summary>
    private readonly Dictionary<string, string> _sameValue = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<MigrationRisk> Read()
    {
        var builder = method.ParameterList.Parameters[0].Identifier.ValueText;
        var uses = method.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(i => i.Identifier.ValueText == builder && i.Parent is not NameColonSyntax && !(i.Parent is MemberAccessExpressionSyntax m && m.Name == i))
            .ToList();
        var calls = uses.Select(CallOn).ToList();
        foreach (var call in calls.OfType<Call>())
        {
            if (call.Method is "CreateTable")
            {
                _created.Add(Table(call, "name"));
            }
            else if (call.Method is "DropTable")
            {
                _dropped.Add(Table(call, "name"));
            }
        }

        var added = calls.OfType<Call>().Where(c => c.Method == "AddColumn").Select(c => Table(c, "table")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < uses.Count; i++)
        {
            if (calls[i] is { } call)
            {
                ReadCall(call, added);
            }
            else if (!OnlyLooks(uses[i]))
            {
                // Handed to other code, or its Operations changed directly.
                Forget();
                Add(RiskKind.CantTell, OutsideName(uses[i]), "This code changes the database from outside the migration: read it.", uses[i]);
            }
        }

        return _found;
    }

    private void ReadCall(Call call, HashSet<string> tablesWithNewColumns)
    {
        // The period columns of a temporal table come and go with its history, which AlterTable reports.
        if (call.Annotations.Keys.Any(k => k.StartsWith("SqlServer:TemporalIsPeriod", StringComparison.Ordinal)))
        {
            return;
        }

        switch (call.Method)
        {
            case "CreateTable":
                newTables.Add(Table(call, "name"));
                break;
            case "RenameTable":
                if (newTables.Remove(Table(call, "name")))
                {
                    newTables.Add(Named(call.Text("newSchema") ?? call.Text("schema"), call.Text("newName") ?? call.Text("name")));
                }

                break;
            case "DropTable":
                DropTable(call);
                break;
            case "DropColumn" when !IsNew(call):
                Add(RiskKind.DeletesData, Column(call), "The column goes, with everything in it."
                    + (tablesWithNewColumns.Contains(Table(call, "table")) ? " If it only has a new name, use RenameColumn instead of dropping and adding it: that keeps the data." : string.Empty), call.Node);
                break;
            case "AlterColumn" when !IsNew(call):
                AlterColumn(call);
                break;
            case "AddColumn" when !IsNew(call):
                AddColumn(call);
                break;
            case "AlterTable" when !IsNew(call, "name") && call.OldAnnotations.Contains("SqlServer:IsTemporal") && !call.Annotations.ContainsKey("SqlServer:IsTemporal"):
                Add(RiskKind.DeletesData, $"{Table(call, "name")} (history)", "The table stops being temporal: its history table is dropped, with every earlier version of the rows.", call.Node);
                break;
            case "DeleteData" when !IsNew(call):
                Add(RiskKind.DeletesData, Table(call, "table"), "Deletes the rows with these keys, even if someone changed them since they were seeded.", call.Node);
                break;
            case "UpdateData" when !IsNew(call):
                Add(RiskKind.ChangesData, Table(call, "table"), "Overwrites values in the rows with these keys, even if someone changed them since they were seeded.", call.Node);
                break;
            case "CreateIndex" when sqlServer && !IsNew(call):
                CreateIndex(call);
                break;
            case "AddPrimaryKey" or "AddUniqueConstraint" when sqlServer && !IsNew(call):
                Add(RiskKind.MayFail, Table(call, "table"), $"{(call.Method == "AddPrimaryKey" ? "A new primary key" : "A new unique constraint")}: fails if two rows have the same {ColumnList(call)}, and nobody can use the table while it's built.", call.Node);
                break;
            case "DropPrimaryKey" when sqlServer && !IsNew(call):
                Add(RiskKind.Blocks, Table(call, "table"), "Dropping the primary key also rebuilds the other indexes of the table when the key is clustered, which is the default. Nobody can use the table meanwhile.", call.Node);
                break;
            case "AddForeignKey" when sqlServer && !IsNew(call):
                AddForeignKey(call);
                break;
            case "AddCheckConstraint" when sqlServer && !IsNew(call):
                Add(RiskKind.MayFail, Table(call, "table"), "A new check constraint: fails if a row doesn't meet it, and the table is blocked while SQL Server goes through the rows.", call.Node);
                break;
            case "Sql":
                Sql(call);
                break;
            default:
                if (!Parameters.ContainsKey(call.Method) && !Harmless.Contains(call.Method))
                {
                    Forget();
                    Add(RiskKind.CantTell, call.Method, "This isn't one of EF Core's own operations: read what it does.", call.Node);
                }

                break;
        }
    }

    private void DropTable(Call call)
    {
        var table = Table(call, "name");
        if (!newTables.Remove(table))
        {
            Add(RiskKind.DeletesData, table, "The table goes, with every row in it."
                + (_created.Any(t => !_dropped.Contains(t)) ? " If it only has a new name, use RenameTable instead of dropping and creating it: that keeps the data." : string.Empty), call.Node);
        }
    }

    private void AlterColumn(Call call)
    {
        if (call.Source("computedColumnSql") != call.Source("oldComputedColumnSql") || (call.Source("computedColumnSql") is not null && call.Flag("stored") != call.Flag("oldStored")))
        {
            Add(RiskKind.DeletesData, Column(call), call.Source("oldComputedColumnSql") is null
                ? "It becomes a computed column: EF Core drops the column, with everything in it, and adds it again."
                : call.Source("computedColumnSql") is null
                    ? "It stops being a computed column: EF Core drops it and adds it again, and the values it showed are gone."
                      + (call.Flag("nullable") != true && call.Source("defaultValue") is null && call.Source("defaultValueSql") is null
                          ? " It is required and has no default value, so this fails if the table has any row."
                          : string.Empty)
                    : "The formula changes: EF Core drops the column and adds it again. Its values are worked out from the new formula.", call.Node);
            return;
        }

        if (!sqlServer)
        {
            var fromType = call.Text("oldType");
            var toType = call.Text("type");
            if (!string.Equals(fromType, toType, StringComparison.OrdinalIgnoreCase))
            {
                Add(RiskKind.CantTell, Column(call), $"{fromType ?? "The old type"} becomes {toType ?? "another type"}. What happens to the values is only known here for SQL Server: check that they fit.", call.Node);
            }
            else if (BecomesRequired(call))
            {
                Add(RiskKind.MayFail, Column(call), "The column stops accepting NULL: check the rows that have it.", call.Node);
            }

            return;
        }

        (RiskKind Kind, string Detail)? change = null;
        var from = call.Text("oldType");
        var to = call.Text("type");
        if (from is not null && to is not null)
        {
            change = SqlServerTypes.Change(from, to);
        }
        else if (call.TypeArgument != call.ClrType("oldClrType") || call.Source("maxLength") != call.Source("oldMaxLength") || call.Source("type") != call.Source("oldType")
                 || call.Source("precision") != call.Source("oldPrecision") || call.Source("scale") != call.Source("oldScale") || call.Source("unicode") != call.Source("oldUnicode"))
        {
            change = (RiskKind.CantTell, "The type changes, but the migration doesn't write both SQL types: check that the values fit.");
        }

        var changed = change is null ? string.Empty : from is not null && to is not null ? $"{from} becomes {to}. {change.Value.Detail}" : change.Value.Detail;
        if (!BecomesRequired(call))
        {
            if (change is { } only)
            {
                Add(only.Kind, Column(call), changed, call.Node);
            }

            return;
        }

        var value = call.Source("defaultValue") ?? call.Text("defaultValueSql");
        var kind = value is null ? RiskKind.MayFail : RiskKind.ChangesData;
        var required = value is null
            ? "The column stops accepting NULL: fails if a row has it. Fill those rows first."
            : $"The column stops accepting NULL: the rows that have it get {value}, and can't be told apart from the others afterwards.";
        Add(change is { } both && both.Kind < kind ? both.Kind : kind, Column(call), changed.Length == 0 ? required : $"{required} {changed}", call.Node);
    }

    private void AddColumn(Call call)
    {
        var type = call.Text("type") ?? string.Empty;
        var value = call.Source("defaultValue") ?? call.Text("defaultValueSql");
        var required = call.Flag("nullable") != true;
        if (required && call.Source("defaultValue") is { } constant)
        {
            _sameValue[Column(call)] = constant;
        }

        if (!sqlServer)
        {
            return;
        }

        var identity = call.Annotations.ContainsKey("SqlServer:Identity")
            || (call.Annotations.TryGetValue("SqlServer:ValueGenerationStrategy", out var strategy) && strategy.EndsWith("IdentityColumn", StringComparison.Ordinal));
        if (call.Flag("rowVersion") == true || type.Equals("rowversion", StringComparison.OrdinalIgnoreCase) || type.Equals("timestamp", StringComparison.OrdinalIgnoreCase))
        {
            Add(RiskKind.Blocks, Column(call), "A new rowversion column writes a value in every row, and nobody can use the table until it ends.", call.Node);
        }
        else if (identity)
        {
            Add(RiskKind.Blocks, Column(call), "A new identity column numbers every row, and nobody can use the table until it ends.", call.Node);
        }
        else if (call.Source("computedColumnSql") is not null)
        {
            if (call.Flag("stored") == true)
            {
                Add(RiskKind.Blocks, Column(call), "A stored computed column is worked out and written in every row, and nobody can use the table until it ends.", call.Node);
            }
        }
        else if (required && value is null)
        {
            Add(RiskKind.MayFail, Column(call), "A new required column without a default value: fails if the table has any row.", call.Node);
        }
        else if (required && call.Text("defaultValueSql") is { } sql && (sql.Contains("newid", StringComparison.OrdinalIgnoreCase) || sql.Contains("newsequentialid", StringComparison.OrdinalIgnoreCase)
                                                                      || sql.Contains("next value for", StringComparison.OrdinalIgnoreCase)))
        {
            Add(RiskKind.Blocks, Column(call), "Every row gets a value of its own, written one by one, and nobody can use the table until it ends.", call.Node);
        }
        else if (required && type.Length > 0 && SqlServerTypes.IsLarge(type))
        {
            Add(RiskKind.Blocks, Column(call), $"{SameDefault}, and with {type} SQL Server writes it in each one, on any edition. Nobody can use the table until it ends. A maximum length avoids it on Enterprise edition and Azure SQL.", call.Node);
        }
        else if (required)
        {
            Add(RiskKind.Blocks, Column(call), $"{SameDefault}, {value}. On Enterprise edition and Azure SQL that is immediate; on the other editions SQL Server writes it in each one, and nobody can use the table until it ends.", call.Node);
        }
    }

    private void CreateIndex(Call call)
    {
        var table = Table(call, "table");
        var online = call.Annotations.TryGetValue("SqlServer:Online", out var o) && o == "true";
        var clustered = call.Annotations.TryGetValue("SqlServer:Clustered", out var c) && c == "true";
        var busy = online ? string.Empty
            : clustered ? "Nobody can use the table until the index is built."
            : "Nobody can write to the table until the index is built. IsCreatedOnline() avoids it on Enterprise edition and Azure SQL.";
        if (call.Flag("unique") == true)
        {
            var columns = call.List("columns") ?? call.List("column") ?? [];
            var same = columns.Count == 1 && _sameValue.TryGetValue($"{table}.{columns[0]}", out var value)
                ? $"A new unique index on a column that this migration adds with {value} in every row: fails as soon as the table has two rows."
                : $"A new unique index: fails if two rows have the same {ColumnList(call)}.";
            Add(RiskKind.MayFail, table, $"{same} {busy}".TrimEnd(), call.Node);
        }
        else if (!online)
        {
            Add(RiskKind.Blocks, table, $"A new index on {ColumnList(call)}. {busy}", call.Node);
        }
    }

    private void AddForeignKey(Call call)
    {
        var table = Table(call, "table");
        var principal = call.Text("principalTable") ?? "the other table";
        var columns = call.List("columns") ?? call.List("column") ?? [];
        var same = columns.Count == 1 && _sameValue.TryGetValue($"{table}.{columns[0]}", out var value)
            ? $"A new foreign key on a column that this migration adds with {value} in every row: fails if the table has rows and {principal} has none with that key."
            : $"A new foreign key: fails if a row points to one that {principal} doesn't have.";
        Add(RiskKind.MayFail, table, $"{same} Both tables are blocked while SQL Server checks the rows.", call.Node);
    }

    private void Sql(Call call)
    {
        var argument = call.Argument("sql");
        var text = argument is null ? null : Value(argument);
        if (text is null)
        {
            Forget();
            Add(RiskKind.CantTell, "SQL", "The SQL isn't written in the migration, or is put together while it runs: read it.", call.Node);
            return;
        }

        var found = SqlStatements.Read(text, sqlServer, out var fills);
        if (fills)
        {
            Forget();
        }

        foreach (var (kind, subject, detail) in found)
        {
            // An index on a table this migration creates has no rows to go through.
            if (kind != RiskKind.Blocks || !newTables.Contains(subject))
            {
                Add(kind, subject, detail, call.Node);
            }
        }

        if (found.Count == 0 && text.Contains(Hole, StringComparison.Ordinal))
        {
            Add(RiskKind.CantTell, "SQL", "Part of the SQL is put together while it runs: read it.", call.Node);
        }
    }

    // ---------------------------------------------------------------- the code

    private static bool BecomesRequired(Call call) => call.Flag("oldNullable") == true && call.Flag("nullable") != true;

    /// <summary>Rows may have been put in the tables created so far.</summary>
    private void Forget() => newTables.Clear();

    private bool IsNew(Call call, string argument = "table") => newTables.Contains(Table(call, argument));

    private void Add(RiskKind kind, string subject, string detail, SyntaxNode at) =>
        _found.Add(new MigrationRisk(kind, subject, detail, at.GetLocation().GetLineSpan().StartLinePosition.Line + 1));

    private static string Table(Call call, string argument) => Named(call.Text("schema"), call.Text(argument));

    private static string Named(string? schema, string? name) => schema is null or "dbo" ? name ?? "?" : $"{schema}.{name ?? "?"}";

    private static string Column(Call call) => $"{Table(call, "table")}.{call.Text("name") ?? "?"}";

    private static string ColumnList(Call call) => string.Join(", ", call.List("columns") ?? call.List("column") ?? ["key"]);

    /// <summary><c>ActiveProvider</c>, <c>nameof</c> and null checks don't change anything.</summary>
    private static bool OnlyLooks(IdentifierNameSyntax use) =>
        use.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActiveProvider" }
        || (use.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } && call.Expression.ToString() is "nameof" or "ArgumentNullException.ThrowIfNull");

    private static string OutsideName(IdentifierNameSyntax use) =>
        use.Parent is ArgumentSyntax && use.Ancestors().OfType<InvocationExpressionSyntax>().FirstOrDefault() is { } call
            ? call.Expression is MemberAccessExpressionSyntax m ? m.Name.Identifier.ValueText : call.Expression.ToString()
            : "Code";

    private const string Hole = "\uFFFC";

    /// <summary>
    /// The text an expression has, with <see cref="Hole"/> where a part is only known while it runs, or null when none
    /// of it is known. Follows constants and variables of the file that are set only once.
    /// </summary>
    private string? Value(ExpressionSyntax expression, int depth = 0)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return literal.Token.ValueText;
            case ParenthesizedExpressionSyntax p:
                return Value(p.Expression, depth);
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression):
                var left = Value(b.Left, depth);
                var right = Value(b.Right, depth);
                return left is null && right is null ? null : (left ?? Hole) + (right ?? Hole);
            case InterpolatedStringExpressionSyntax interpolated:
                var text = new StringBuilder();
                foreach (var part in interpolated.Contents)
                {
                    text.Append(part is InterpolatedStringTextSyntax t ? t.TextToken.ValueText : Value(((InterpolationSyntax)part).Expression, depth) ?? Hole);
                }

                return text.ToString();
            case IdentifierNameSyntax name when depth < 8:
                var declared = root.DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(v => v.Identifier.ValueText == name.Identifier.ValueText).Take(2).ToList();
                return declared is [{ Initializer.Value: { } value }]
                    && !root.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a => a.Left.ToString().Split('.')[^1] == name.Identifier.ValueText)
                    ? Value(value, depth + 1)
                    : null;
            default:
                return null;
        }
    }

    /// <summary>The call made on the builder, with the annotations chained after it; null when it isn't a call.</summary>
    private Call? CallOn(IdentifierNameSyntax use)
    {
        if (use.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation } member || member.Expression != use)
        {
            return null;
        }

        var annotations = new Dictionary<string, string>(StringComparer.Ordinal);
        var old = new HashSet<string>(StringComparer.Ordinal);
        for (var outer = invocation; outer.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax next } chained; outer = next)
        {
            if (next.ArgumentList.Arguments is [var key, var value] && Value(key.Expression) is { } name)
            {
                if (chained.Name.Identifier.ValueText == "Annotation")
                {
                    annotations[name] = value.Expression.ToString();
                }
                else if (chained.Name.Identifier.ValueText == "OldAnnotation")
                {
                    old.Add(name);
                }
            }
        }

        return new Call(this, invocation, member.Name, annotations, old);
    }

    private sealed class Call(MigrationReader reader, InvocationExpressionSyntax node, SimpleNameSyntax method, Dictionary<string, string> annotations, HashSet<string> oldAnnotations)
    {
        public InvocationExpressionSyntax Node => node;

        public string Method => method.Identifier.ValueText;

        public Dictionary<string, string> Annotations => annotations;

        public HashSet<string> OldAnnotations => oldAnnotations;

        /// <summary>The C# type of the column: the T of <c>AlterColumn&lt;T&gt;</c>.</summary>
        public string? TypeArgument => (method as GenericNameSyntax)?.TypeArgumentList.Arguments.FirstOrDefault()?.ToString();

        public ExpressionSyntax? Argument(string name)
        {
            var arguments = node.ArgumentList.Arguments;
            if (arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == name) is { } named)
            {
                return named.Expression;
            }

            var index = Parameters.TryGetValue(Method, out var parameters) ? Array.IndexOf(parameters, name) : -1;
            return index >= 0 && index < arguments.Count && arguments[index].NameColon is null ? arguments[index].Expression : null;
        }

        /// <summary>The argument as text: its value when the file says it, else its code. Null when missing or null.</summary>
        public string? Text(string name) =>
            Argument(name) is { } e && !IsNull(e) ? reader.Value(e) is { } value && !value.Contains(Hole, StringComparison.Ordinal) ? value : e.ToString() : null;

        /// <summary>The argument as it is written. Null when missing or null.</summary>
        public string? Source(string name) => Argument(name) is { } e && !IsNull(e) ? e.ToString() : null;

        public bool? Flag(string name) => Argument(name) switch
        {
            LiteralExpressionSyntax l when l.IsKind(SyntaxKind.TrueLiteralExpression) => true,
            LiteralExpressionSyntax l when l.IsKind(SyntaxKind.FalseLiteralExpression) => false,
            _ => null,
        };

        public string? ClrType(string name) => Argument(name) is TypeOfExpressionSyntax t ? t.Type.ToString() : TypeArgument;

        /// <summary>One name or an array of them.</summary>
        public List<string>? List(string name) => Argument(name) switch
        {
            null => null,
            ImplicitArrayCreationExpressionSyntax a => Items(a.Initializer.Expressions),
            ArrayCreationExpressionSyntax { Initializer: { } i } => Items(i.Expressions),
            CollectionExpressionSyntax c => Items(c.Elements.OfType<ExpressionElementSyntax>().Select(e => e.Expression)),
            var e => [reader.Value(e) ?? e.ToString()],
        };

        private List<string> Items(IEnumerable<ExpressionSyntax> items) => items.Select(e => reader.Value(e) ?? e.ToString()).ToList();

        private static bool IsNull(ExpressionSyntax e) => e.IsKind(SyntaxKind.NullLiteralExpression);
    }
}
