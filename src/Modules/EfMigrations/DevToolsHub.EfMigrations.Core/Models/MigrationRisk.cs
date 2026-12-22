namespace DevToolsHub.EfMigrations.Core.Models;

/// <summary>What a migration can do to a database that already has data, worst first.</summary>
public enum RiskKind
{
    /// <summary>Rows or columns go, with what they hold.</summary>
    DeletesData,

    /// <summary>Values stay but aren't what they were: rounded, cut or overwritten.</summary>
    ChangesData,

    /// <summary>Stops with an error when the data doesn't fit.</summary>
    MayFail,

    /// <summary>Nobody can use, or write to, a table while SQL Server goes through its rows.</summary>
    Blocks,

    /// <summary>The code doesn't say: someone has to read it.</summary>
    CantTell,
}

/// <summary>One thing to look at in a migration.</summary>
/// <param name="Subject">The table, or the table and column, or the call.</param>
/// <param name="Detail">What happens and what to do about it, in one or two sentences.</param>
/// <param name="Line">Where it is in the migration's code file, from 1; 0 when there is no line.</param>
public sealed record MigrationRisk(RiskKind Kind, string Subject, string Detail, int Line);

/// <summary>A risk and the migration it is in.</summary>
public sealed record PlannedRisk(MigrationFile Migration, MigrationRisk Risk);

/// <summary>What to look at in one migration, for each direction.</summary>
public sealed record MigrationRisks(IReadOnlyList<MigrationRisk> Up, IReadOnlyList<MigrationRisk> Down);
