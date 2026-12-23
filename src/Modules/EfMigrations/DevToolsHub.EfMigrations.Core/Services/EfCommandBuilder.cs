using System.Text.RegularExpressions;
using DevToolsHub.EfMigrations.Core.Models;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>How to run <c>dotnet ef</c> for one DbContext.</summary>
public sealed record EfTarget(EfProject Project, DbContextInfo Context, EfProject StartupProject)
{
    /// <summary>ASPNETCORE_ENVIRONMENT and DOTNET_ENVIRONMENT for the run; empty leaves them as they are.</summary>
    public string? EnvironmentName { get; init; }

    /// <summary>Overrides the connection string the app configures (<c>--connection</c>). Never saved.</summary>
    public string? Connection { get; init; }

    /// <summary>False adds <c>--no-build</c>.</summary>
    public bool Build { get; init; } = true;

    /// <summary>For a startup project with several target frameworks.</summary>
    public string? Framework { get; init; }
}

/// <summary>Builds the <c>dotnet ef</c> and <c>dotnet tool</c> command lines the app runs.</summary>
public static partial class EfCommandBuilder
{
    public const string ToolPackage = "dotnet-ef";

    public const string DesignPackage = "Microsoft.EntityFrameworkCore.Design";

    public static EfCommand ListMigrations(EfTarget target) =>
        Ef(target, "List migrations", ["migrations", "list", "--json"], connection: true);

    public static EfCommand AddMigration(EfTarget target, string name, string? outputDir = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var args = new List<string> { "migrations", "add", name };
        if (!string.IsNullOrWhiteSpace(outputDir))
        {
            args.AddRange(["--output-dir", outputDir]);
        }

        return Ef(target, $"Add migration {name}", args, connection: false);
    }

    public static EfCommand RemoveMigration(EfTarget target, bool force) =>
        Ef(target, force ? "Remove last migration (revert it in the database)" : "Remove last migration",
            force ? ["migrations", "remove", "--force"] : ["migrations", "remove"], connection: false);

    /// <summary>Applies or reverts migrations. <paramref name="migration"/> null means the latest, "0" reverts all.</summary>
    public static EfCommand UpdateDatabase(EfTarget target, string? migration)
    {
        var args = new List<string> { "database", "update" };
        if (!string.IsNullOrEmpty(migration))
        {
            args.Add(migration);
        }

        var title = migration switch
        {
            null or "" => "Update database to the latest migration",
            "0" => "Revert all migrations",
            _ => $"Update database to {migration}",
        };
        return Ef(target, title, args, connection: true);
    }

    /// <summary>SQL from <paramref name="from"/> ("0" = empty database) to <paramref name="to"/> (null = latest).</summary>
    public static EfCommand Script(EfTarget target, string? from, string? to, bool idempotent, string outputFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFile);
        var args = new List<string> { "migrations", "script" };
        if (!string.IsNullOrEmpty(from) || !string.IsNullOrEmpty(to))
        {
            args.Add(string.IsNullOrEmpty(from) ? "0" : from);
        }

        if (!string.IsNullOrEmpty(to))
        {
            args.Add(to);
        }

        if (idempotent)
        {
            args.Add("--idempotent");
        }

        args.AddRange(["--output", outputFile]);
        return Ef(target, "Generate SQL script", args, connection: false);
    }

    /// <summary>EF Core 8 and later: exit code 0 when the model matches the last migration.</summary>
    public static EfCommand HasPendingModelChanges(EfTarget target) =>
        Ef(target, "Check for model changes", ["migrations", "has-pending-model-changes"], connection: false);

    public static EfCommand ToolVersion(string workingDirectory) =>
        Plain("Check dotnet-ef", ["ef", "--version"], workingDirectory);

    public static EfCommand InstallTool(string workingDirectory) =>
        Plain("Install dotnet-ef", ["tool", "install", "--global", ToolPackage], workingDirectory);

    public static EfCommand UpdateTool(string workingDirectory) =>
        Plain("Update dotnet-ef", ["tool", "update", "--global", ToolPackage], workingDirectory);

    /// <summary>The global tools installed for the user, as a table (<c>Package Id  Version  Commands</c>).</summary>
    public static EfCommand ListGlobalTools(string workingDirectory) =>
        Plain("List global tools", ["tool", "list", "--global"], workingDirectory);

    /// <summary>Installs the tools of the repository's tool manifest (.config/dotnet-tools.json).</summary>
    public static EfCommand RestoreTools(string workingDirectory) =>
        Plain("Restore local tools", ["tool", "restore"], workingDirectory);

    /// <summary>
    /// Adds the package dotnet ef needs to the startup project, in the version of EF Core the project uses. dotnet writes it
    /// in Directory.Packages.props when the repository has central versions, and changes nothing when it doesn't restore.
    /// </summary>
    public static EfCommand AddDesignPackage(EfProject project, string version)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        return Plain($"Add {DesignPackage} {version}", ["add", project.ProjectPath, "package", DesignPackage, "--version", version], project.Directory);
    }

    /// <summary>A valid C# class name that no migration of the context already has.</summary>
    public static string? ValidateMigrationName(string? name, DbContextInfo context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return "Type a name for the migration.";
        }

        if (!IdentifierRegex().IsMatch(name))
        {
            return "Use letters, digits and _ only, starting with a letter (it becomes a C# class name).";
        }

        if (context.Migrations.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return $"{context.Name} already has a migration named {name}.";
        }

        return null;
    }

    private static EfCommand Ef(EfTarget target, string title, IReadOnlyList<string> verb, bool connection)
    {
        ArgumentNullException.ThrowIfNull(target);
        var args = new List<string> { "ef" };
        args.AddRange(verb);
        args.AddRange(["--project", target.Project.ProjectPath]);
        args.AddRange(["--startup-project", target.StartupProject.ProjectPath]);
        args.AddRange(["--context", target.Context.FullName]);
        if (!string.IsNullOrWhiteSpace(target.Framework))
        {
            args.AddRange(["--framework", target.Framework]);
        }

        if (!target.Build)
        {
            args.Add("--no-build");
        }

        var masked = new HashSet<int>();
        if (connection && !string.IsNullOrWhiteSpace(target.Connection))
        {
            args.Add("--connection");
            masked.Add(args.Count);
            args.Add(target.Connection);
        }

        args.AddRange(["--prefix-output", "--no-color"]);

        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(target.EnvironmentName))
        {
            env["ASPNETCORE_ENVIRONMENT"] = target.EnvironmentName.Trim();
            env["DOTNET_ENVIRONMENT"] = target.EnvironmentName.Trim();
        }

        return new EfCommand(title, args, target.Project.Directory, env, masked);
    }

    private static EfCommand Plain(string title, IReadOnlyList<string> args, string workingDirectory) =>
        new(title, args, workingDirectory, new Dictionary<string, string>(), new HashSet<int>());

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegex();
}
