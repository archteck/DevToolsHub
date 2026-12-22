using DevToolsHub.EfMigrations.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>
/// Reads the Up and Down code of migrations and says what each can do to a database that already has data. Nothing
/// is built or run, and what the code doesn't settle is reported as such.
/// </summary>
public static class MigrationAnalyzer
{
    private const long MaxFileBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Whether the migrations are for SQL Server, from the model snapshot. Other databases lock and convert
    /// differently, so only what they delete or overwrite is reported for them.
    /// </summary>
    public static bool IsSqlServer(DbContextInfo context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var path = context.SnapshotPath ?? (context.Migrations is [.., var last] ? last.DesignerPath : null);
        return path is not null && ReadFile(path) is { } text && text.Contains("SqlServer", StringComparison.Ordinal);
    }

    /// <summary>One migration on its own, from the text of its code file.</summary>
    public static MigrationRisks Read(string code, bool sqlServer)
    {
        ArgumentNullException.ThrowIfNull(code);
        var root = CSharpSyntaxTree.ParseText(code).GetCompilationUnitRoot();
        return new MigrationRisks(
            Method(root, "Up", sqlServer, new HashSet<string>(StringComparer.OrdinalIgnoreCase)),
            Method(root, "Down", sqlServer, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>One migration on its own.</summary>
    public static MigrationRisks Read(MigrationFile migration, bool sqlServer)
    {
        ArgumentNullException.ThrowIfNull(migration);
        return migration.CodePath is { } path && ReadFile(path) is { } code ? Read(code, sqlServer) : new MigrationRisks([Unreadable], [Unreadable]);
    }

    /// <summary>
    /// Migrations that run one after the other, in that order: a table that one creates is still empty in the next, so
    /// changing it there is no risk. <paramref name="down"/> reads what reverting them does.
    /// </summary>
    public static IReadOnlyList<PlannedRisk> ReadPlan(IEnumerable<MigrationFile> migrations, bool down, bool sqlServer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        var result = new List<PlannedRisk>();
        var newTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var migration in migrations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var risks = migration.CodePath is { } path && ReadFile(path) is { } code
                ? Method(CSharpSyntaxTree.ParseText(code, cancellationToken: cancellationToken).GetCompilationUnitRoot(cancellationToken), down ? "Down" : "Up", sqlServer, newTables)
                : [Unreadable];
            result.AddRange(risks.Select(r => new PlannedRisk(migration, r)));
        }

        return result;
    }

    private static MigrationRisk Unreadable { get; } = new(RiskKind.CantTell, "Code file", "The migration's code file is missing or couldn't be read.", 0);

    private static string? ReadFile(string path)
    {
        try
        {
            return new FileInfo(path).Length > MaxFileBytes ? null : File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IReadOnlyList<MigrationRisk> Method(CompilationUnitSyntax root, string name, bool sqlServer, HashSet<string> newTables)
    {
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(m =>
            m.Identifier.ValueText == name && m.ParameterList.Parameters is [{ Type: { } type }] && type.ToString().Split('.')[^1] == "MigrationBuilder");
        if (method is null)
        {
            // Without Down, EF Core throws when it is reverted; without Up, it comes from a base class.
            return name == "Up" ? [new MigrationRisk(RiskKind.CantTell, "Up", "The code of Up isn't in this file.", 0)] : [];
        }

        return new MigrationReader(root, method, sqlServer, newTables).Read();
    }
}
