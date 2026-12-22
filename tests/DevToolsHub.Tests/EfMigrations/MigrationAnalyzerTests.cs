using DevToolsHub.EfMigrations.Core.Models;
using DevToolsHub.EfMigrations.Core.Services;

namespace DevToolsHub.Tests.EfMigrations;

public class MigrationAnalyzerTests
{
    private static IReadOnlyList<MigrationRisk> Up(string body, bool sqlServer = true, string members = "") => MigrationAnalyzer.Read($$"""
        public partial class Change : Migration
        {
            {{members}}
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                {{body}}
            }

            protected override void Down(MigrationBuilder migrationBuilder)
            {
            }
        }
        """, sqlServer).Up;

    private static MigrationRisk One(string body, bool sqlServer = true, string members = "") => Assert.Single(Up(body, sqlServer, members));

    private static string Alter(string from, string to, string more = "nullable: false") =>
        $"""migrationBuilder.AlterColumn<string>(name: "Value", table: "Orders", type: "{to}", {more}, oldClrType: typeof(string), oldType: "{from}");""";

    [Fact]
    public void Dropping_deletes_data()
    {
        var risks = Up("""
            migrationBuilder.DropTable(name: "Archive", schema: "sales");
            migrationBuilder.DropColumn("Notes", "Orders");
            """);

        Assert.Equal([(RiskKind.DeletesData, "sales.Archive"), (RiskKind.DeletesData, "Orders.Notes")], risks.Select(r => (r.Kind, r.Subject)));
        Assert.Equal(risks[0].Line + 1, risks[1].Line);
        Assert.DoesNotContain("Rename", risks[0].Detail + risks[1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Dropping_and_adding_suggests_a_rename()
    {
        var risks = Up("""
            migrationBuilder.DropColumn(name: "Note", table: "Orders");
            migrationBuilder.AddColumn<string>(name: "Notes", table: "Orders", type: "nvarchar(200)", nullable: true);
            """);

        Assert.Contains("RenameColumn", Assert.Single(risks).Detail, StringComparison.Ordinal);
    }

    // What SQL Server 2022 does with each of these on a table with rows.
    [Theory]
    [InlineData("nvarchar(50)", "nvarchar(100)", null)]
    [InlineData("varbinary(10)", "varbinary(20)", null)]
    [InlineData("text", "varchar(max)", null)]
    [InlineData("decimal(10,2)", "decimal(18,2)", null)]
    [InlineData("NVARCHAR(50)", "nvarchar(50)", null)]
    [InlineData("nvarchar(50)", "nvarchar(max)", RiskKind.Blocks)]
    [InlineData("varchar(50)", "nvarchar(50)", RiskKind.Blocks)]
    [InlineData("int", "bigint", RiskKind.Blocks)]
    [InlineData("int", "decimal(18,2)", RiskKind.Blocks)]
    [InlineData("datetime", "datetime2", RiskKind.Blocks)]
    [InlineData("date", "datetime2", RiskKind.Blocks)]
    [InlineData("nvarchar(max)", "nvarchar(50)", RiskKind.MayFail)]
    [InlineData("bigint", "int", RiskKind.MayFail)]
    [InlineData("int", "decimal(5,2)", RiskKind.MayFail)]
    [InlineData("int", "nvarchar(3)", RiskKind.MayFail)]
    [InlineData("nvarchar(50)", "int", RiskKind.MayFail)]
    [InlineData("nvarchar(50)", "uniqueidentifier", RiskKind.MayFail)]
    [InlineData("int", "uniqueidentifier", RiskKind.MayFail)]
    [InlineData("decimal(18,2)", "decimal(5,2)", RiskKind.MayFail)]
    [InlineData("nvarchar(50)", "varchar(50)", RiskKind.ChangesData)]
    [InlineData("decimal(18,4)", "decimal(18,2)", RiskKind.ChangesData)]
    [InlineData("decimal(18,6)", "money", RiskKind.ChangesData)]
    [InlineData("decimal(18,2)", "int", RiskKind.ChangesData)]
    [InlineData("float", "real", RiskKind.ChangesData)]
    [InlineData("int", "bit", RiskKind.ChangesData)]
    [InlineData("datetime2", "date", RiskKind.ChangesData)]
    [InlineData("datetime2", "datetime", RiskKind.ChangesData)]
    [InlineData("datetimeoffset", "datetime2", RiskKind.ChangesData)]
    [InlineData("datetime", "nvarchar(50)", RiskKind.ChangesData)]
    public void Type_changes(string from, string to, RiskKind? expected)
    {
        var risks = Up(Alter(from, to));

        Assert.Equal(expected, risks.Count == 0 ? null : Assert.Single(risks).Kind);
    }

    [Fact]
    public void A_column_that_stops_accepting_null()
    {
        var fails = One(Alter("int", "int", "nullable: false, oldNullable: true"));
        var overwrites = One(Alter("int", "int", "nullable: false, defaultValue: 0, oldNullable: true"));
        var both = One(Alter("nvarchar(max)", "nvarchar(50)", "nullable: false, defaultValue: \"\", oldNullable: true"));

        Assert.Equal(RiskKind.MayFail, fails.Kind);
        Assert.Equal(RiskKind.ChangesData, overwrites.Kind);
        Assert.Contains("get 0", overwrites.Detail, StringComparison.Ordinal);
        Assert.Equal(RiskKind.ChangesData, both.Kind);
        Assert.Contains("nvarchar(max) becomes nvarchar(50)", both.Detail, StringComparison.Ordinal);
        Assert.Empty(Up(Alter("int", "int", "nullable: true")));
    }

    [Fact]
    public void A_column_that_becomes_computed_is_dropped()
    {
        var risk = One("""migrationBuilder.AlterColumn<int>(name: "Total", table: "Orders", type: "int", nullable: false, computedColumnSql: "[A] + [B]", oldClrType: typeof(int), oldType: "int");""");

        Assert.Equal(RiskKind.DeletesData, risk.Kind);

        var back = One("""migrationBuilder.AlterColumn<int>(name: "Total", table: "Orders", type: "int", nullable: false, oldClrType: typeof(int), oldType: "int", oldComputedColumnSql: "[A] + [B]");""");
        Assert.Contains("fails if the table has any row", back.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("type: \"int\", nullable: true", null)]
    [InlineData("type: \"int\", nullable: false, computedColumnSql: \"[A] + 1\"", null)]
    [InlineData("type: \"int\", nullable: false, defaultValue: 0", RiskKind.Blocks)]
    [InlineData("type: \"nvarchar(max)\", nullable: false, defaultValue: \"\"", RiskKind.Blocks)]
    [InlineData("type: \"uniqueidentifier\", nullable: false, defaultValueSql: \"NEWID()\"", RiskKind.Blocks)]
    [InlineData("type: \"rowversion\", rowVersion: true, nullable: false", RiskKind.Blocks)]
    [InlineData("type: \"int\", nullable: false", RiskKind.MayFail)]
    public void New_columns(string arguments, RiskKind? expected)
    {
        var risks = Up($"""migrationBuilder.AddColumn<int>(name: "Extra", table: "Orders", {arguments});""");

        Assert.Equal(expected, risks.Count == 0 ? null : Assert.Single(risks).Kind);
    }

    [Fact]
    public void A_new_required_foreign_key_points_at_a_row_that_may_not_exist()
    {
        var risks = Up("""
            migrationBuilder.AddColumn<int>(name: "StoreId", table: "Orders", type: "int", nullable: false, defaultValue: 0);
            migrationBuilder.CreateIndex(name: "IX_Orders_StoreId", table: "Orders", column: "StoreId");
            migrationBuilder.AddForeignKey(name: "FK", table: "Orders", column: "StoreId", principalTable: "Stores", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            """);

        Assert.Equal([RiskKind.Blocks, RiskKind.Blocks, RiskKind.MayFail], risks.Select(r => r.Kind));
        Assert.Contains("with 0 in every row", risks[2].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Indexes()
    {
        Assert.Equal(RiskKind.Blocks, One("""migrationBuilder.CreateIndex("IX", "Orders", "Code");""").Kind);
        Assert.Empty(Up("""migrationBuilder.CreateIndex("IX", "Orders", "Code").Annotation("SqlServer:Online", true);"""));
        var unique = One("""migrationBuilder.CreateIndex(name: "IX", table: "Orders", columns: new[] { "Code", "Year" }, unique: true);""");
        Assert.Equal(RiskKind.MayFail, unique.Kind);
        Assert.Contains("the same Code, Year", unique.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_created_in_the_migration_has_nothing_to_lose()
    {
        Assert.Empty(Up("""
            migrationBuilder.CreateTable(name: "Books", columns: table => new { Id = table.Column<int>(type: "int", nullable: false) });
            migrationBuilder.InsertData(table: "Books", column: "Id", value: 1);
            migrationBuilder.CreateIndex(name: "IX", table: "Books", column: "Id", unique: true);
            """));

        // Once the SQL fills it, it has.
        var risks = Up("""
            migrationBuilder.CreateTable(name: "Books", columns: table => new { });
            migrationBuilder.Sql("INSERT INTO Books SELECT * FROM OldBooks");
            migrationBuilder.DropColumn(name: "Title", table: "Books");
            """);
        Assert.Equal(RiskKind.DeletesData, Assert.Single(risks).Kind);
    }

    [Fact]
    public void Ending_temporal_tables_drops_the_history()
    {
        Assert.Equal("Orders (history)", One("""migrationBuilder.AlterTable(name: "Orders").OldAnnotation("SqlServer:IsTemporal", true).OldAnnotation("SqlServer:TemporalHistoryTableName", "OrdersHistory");""").Subject);
        Assert.Empty(Up("""migrationBuilder.AlterTable(name: "Orders").Annotation("SqlServer:IsTemporal", true);"""));
        Assert.Empty(Up("""migrationBuilder.DropColumn(name: "PeriodEnd", table: "Orders").Annotation("SqlServer:TemporalIsPeriodEndColumn", true);"""));
    }

    [Theory]
    [InlineData("DELETE FROM [dbo].[Orders] WHERE Id = 1", RiskKind.DeletesData, "Orders")]
    [InlineData("delete o from sales.Orders as o join Stores s on s.Id = o.StoreId", RiskKind.DeletesData, "sales.Orders")]
    [InlineData("TRUNCATE TABLE Orders", RiskKind.DeletesData, "Orders")]
    [InlineData("DROP TABLE IF EXISTS Orders;", RiskKind.DeletesData, "Orders")]
    [InlineData("ALTER TABLE Orders DROP COLUMN Notes", RiskKind.DeletesData, "Orders.Notes")]
    [InlineData("UPDATE TOP (10) Orders SET Code = 'x'", RiskKind.ChangesData, "Orders")]
    [InlineData("EXEC(N'UPDATE Orders SET Code = ''x''')", RiskKind.ChangesData, "Orders")]
    [InlineData("EXEC sp_executesql N'DELETE FROM Orders'", RiskKind.DeletesData, "Orders")]
    [InlineData("CREATE UNIQUE NONCLUSTERED INDEX IX ON Orders (Code)", RiskKind.Blocks, "Orders")]
    [InlineData("EXEC dbo.CleanUp", RiskKind.CantTell, "SQL")]
    [InlineData("EXEC(@sql)", RiskKind.CantTell, "SQL")]
    [InlineData("CREATE VIEW V AS SELECT 1 AS A\nGO\nDELETE FROM Orders", RiskKind.DeletesData, "Orders")]
    public void Sql_that_needs_a_look(string sql, RiskKind kind, string subject)
    {
        var risk = One($"""""migrationBuilder.Sql(@"{sql}");""""");

        Assert.Equal((kind, subject), (risk.Kind, risk.Subject));
    }

    [Theory]
    [InlineData("-- DELETE FROM Orders\nSELECT 1 /* DROP TABLE Orders */")]
    [InlineData("INSERT INTO Log(Text) VALUES ('DELETE FROM Orders')")]
    [InlineData("CREATE OR ALTER PROCEDURE CleanUp AS DELETE FROM Orders")]
    [InlineData("CREATE TRIGGER T ON Orders AFTER INSERT, UPDATE, DELETE AS UPDATE Orders SET Code = 'x'")]
    [InlineData("ALTER TABLE Orders ADD CONSTRAINT FK FOREIGN KEY (A) REFERENCES B (Id) ON DELETE CASCADE ON UPDATE CASCADE")]
    [InlineData("GRANT SELECT, UPDATE, DELETE ON Orders TO reader")]
    [InlineData("DROP TABLE #Copy; UPDATE STATISTICS Orders")]
    [InlineData("SELECT [Delete], [Update] FROM Orders")]
    [InlineData("CREATE INDEX IX ON Orders (Code) WITH (ONLINE = ON)")]
    [InlineData("EXEC sp_rename 'Orders.Code', 'Reference', 'COLUMN'")]
    public void Sql_that_is_fine(string sql) => Assert.Empty(Up($"""""migrationBuilder.Sql(@"{sql}");"""""));

    [Fact]
    public void Follows_sql_kept_in_a_constant_and_says_when_it_cannot()
    {
        Assert.Equal(RiskKind.DeletesData, One("migrationBuilder.Sql(Clean);", members: "private const string Clean = \"DELETE FROM \" + \"Orders\";").Kind);
        Assert.Equal(RiskKind.CantTell, One("migrationBuilder.Sql(File.ReadAllText(\"clean.sql\"));").Kind);
        Assert.Equal(RiskKind.CantTell, One("migrationBuilder.Sql($\"{Statement} Orders\");").Kind);
        Assert.Equal(RiskKind.CantTell, One("var sql = \"SELECT 1\"; sql += Rest(); migrationBuilder.Sql(sql);").Kind);
    }

    [Fact]
    public void Code_outside_the_migration_is_reported()
    {
        Assert.Equal("CreateAudit", One("migrationBuilder.CreateAudit(\"Orders\");").Subject);
        Assert.Equal("Run", One("Seed.Run(migrationBuilder);").Subject);
        Assert.Equal(RiskKind.CantTell, One("migrationBuilder.Operations.Add(new Custom());").Kind);
        Assert.Empty(Up("ArgumentNullException.ThrowIfNull(migrationBuilder); if (migrationBuilder.ActiveProvider == \"x\") { }"));
    }

    [Fact]
    public void Other_databases_only_get_what_deletes_or_overwrites()
    {
        Assert.Equal(RiskKind.DeletesData, One("""migrationBuilder.DropColumn("Notes", "Orders");""", sqlServer: false).Kind);
        Assert.Empty(Up("""migrationBuilder.CreateIndex("IX", "Orders", "Code");""", sqlServer: false));
        Assert.Equal(RiskKind.CantTell, One(Alter("text", "integer"), sqlServer: false).Kind);
    }

    [Fact]
    public void A_plan_remembers_the_tables_its_migrations_created()
    {
        using var dir = new TempDir();
        SampleRepo.Migration(dir, "m", SampleRepo.FirstId, "C", """migrationBuilder.CreateTable(name: "Books", columns: table => new { });""", """migrationBuilder.DropTable(name: "Books");""");
        SampleRepo.Migration(dir, "m", SampleRepo.SecondId, "C", """migrationBuilder.DropColumn("Isbn", "Books");""", """migrationBuilder.AddColumn<string>(name: "Isbn", table: "Books", type: "nvarchar(20)", nullable: true);""");
        MigrationFile File(string id) => new(id, "C", Path.Combine(dir.Root, "m", id + ".Designer.cs"), Path.Combine(dir.Root, "m", id + ".cs"));
        var token = TestContext.Current.CancellationToken;

        Assert.Empty(MigrationAnalyzer.ReadPlan([File(SampleRepo.FirstId), File(SampleRepo.SecondId)], down: false, sqlServer: true, token));
        Assert.Equal("Books.Isbn", Assert.Single(MigrationAnalyzer.ReadPlan([File(SampleRepo.SecondId)], down: false, sqlServer: true, token)).Risk.Subject);
        Assert.Equal("Books", Assert.Single(MigrationAnalyzer.ReadPlan([File(SampleRepo.SecondId), File(SampleRepo.FirstId)], down: true, sqlServer: true, token)).Risk.Subject);
        Assert.Equal(RiskKind.CantTell, Assert.Single(MigrationAnalyzer.ReadPlan([File("20250101120000_Gone")], down: false, sqlServer: true, token)).Risk.Kind);
    }
}
