using DevToolsHub.EfMigrations.Core.Models;
using DevToolsHub.EfMigrations.Core.Services;

namespace DevToolsHub.Tests.EfMigrations;

public class EfCommandBuilderTests
{
    private static readonly EfProject Data = new() { ProjectPath = "/r/src/Data/Data.csproj", RepoRoot = "/r" };
    private static readonly EfProject Api = new() { ProjectPath = "/r/src/Api/Api.csproj", RepoRoot = "/r", IsExecutable = true };
    private static readonly DbContextInfo Context = new()
    {
        Name = "BookstoreContext",
        FullName = "Bookstore.Data.BookstoreContext",
        Migrations = [new MigrationFile("20250101120000_InitialCreate", "BookstoreContext", "/x.Designer.cs", null)],
    };

    private static EfTarget Target => new(Data, Context, Api);

    [Fact]
    public void Lists_migrations_with_the_project_startup_and_context()
    {
        var command = EfCommandBuilder.ListMigrations(Target with { Build = false, EnvironmentName = " Staging " });

        Assert.Equal(
            ["ef", "migrations", "list", "--json", "--project", Data.ProjectPath, "--startup-project", Api.ProjectPath,
                "--context", "Bookstore.Data.BookstoreContext", "--no-build", "--prefix-output", "--no-color"],
            command.Arguments);
        Assert.Equal("/r/src/Data", command.WorkingDirectory);
        Assert.Equal("Staging", command.Environment["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("Staging", command.Environment["DOTNET_ENVIRONMENT"]);
    }

    [Fact]
    public void Masks_the_connection_string_in_the_shown_command()
    {
        var command = EfCommandBuilder.UpdateDatabase(Target with { Connection = "Server=db;Password=hunter2" }, "0");

        Assert.Contains("Server=db;Password=hunter2", command.Arguments);
        Assert.DoesNotContain("hunter2", command.DisplayText, StringComparison.Ordinal);
        Assert.Contains("database update 0", command.DisplayText, StringComparison.Ordinal);
        Assert.Contains("--connection \"***\"", command.DisplayText, StringComparison.Ordinal);
        Assert.Equal("Revert all migrations", command.Title);
    }

    [Fact]
    public void Connection_is_not_passed_where_dotnet_ef_has_no_such_option()
    {
        var target = Target with { Connection = "x" };
        Assert.DoesNotContain("--connection", EfCommandBuilder.AddMigration(target, "Next").Arguments);
        Assert.DoesNotContain("--connection", EfCommandBuilder.RemoveMigration(target, force: true).Arguments);
        Assert.DoesNotContain("--connection", EfCommandBuilder.Script(target, null, null, true, "/tmp/o.sql").Arguments);
    }

    [Theory]
    [InlineData(null, null, false, new[] { "migrations", "script", "--output", "/tmp/o.sql" })]
    [InlineData("0", null, true, new[] { "migrations", "script", "0", "--idempotent", "--output", "/tmp/o.sql" })]
    [InlineData(null, "B", false, new[] { "migrations", "script", "0", "B", "--output", "/tmp/o.sql" })]
    [InlineData("A", "B", false, new[] { "migrations", "script", "A", "B", "--output", "/tmp/o.sql" })]
    public void Script_positions_from_and_to(string? from, string? to, bool idempotent, string[] expected)
    {
        var args = EfCommandBuilder.Script(Target, from, to, idempotent, "/tmp/o.sql").Arguments;
        Assert.Equal(expected, args.Skip(1).TakeWhile(a => a != "--project"));
    }

    [Fact]
    public void Passes_the_framework_and_quotes_paths_with_spaces()
    {
        var spaced = new EfProject { ProjectPath = "/my repos/Api/Api.csproj", RepoRoot = "/my repos" };
        var command = EfCommandBuilder.AddMigration(new EfTarget(Data, Context, spaced) { Framework = "net9.0" }, "AddIsbn");

        Assert.Contains("--framework net9.0", command.DisplayText, StringComparison.Ordinal);
        Assert.Contains("--startup-project \"/my repos/Api/Api.csproj\"", command.DisplayText, StringComparison.Ordinal);
        Assert.Equal("Add migration AddIsbn", command.Title);
    }

    [Theory]
    [InlineData("", "Type a name")]
    [InlineData("Add Isbn", "letters, digits")]
    [InlineData("1Isbn", "letters, digits")]
    [InlineData("initialcreate", "already has")]
    [InlineData("AddIsbn", null)]
    [InlineData("Add_Isbn2", null)]
    public void Validates_migration_names(string name, string? error)
    {
        var message = EfCommandBuilder.ValidateMigrationName(name, Context);
        if (error is null)
        {
            Assert.Null(message);
        }
        else
        {
            Assert.Contains(error, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Tool_commands() =>
        Assert.Equal(["tool", "install", "--global", "dotnet-ef"], EfCommandBuilder.InstallTool("/r").Arguments);
}
