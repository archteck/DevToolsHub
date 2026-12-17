using System.Globalization;

namespace DevToolsHub.EfMigrations.Core.Models;

/// <summary>A project file found by the scan, with what the app needs to run <c>dotnet ef</c> on it.</summary>
public sealed class EfProject
{
    /// <summary>Full path of the .csproj.</summary>
    public required string ProjectPath { get; init; }

    public string Name => Path.GetFileNameWithoutExtension(ProjectPath);

    public string Directory => Path.GetDirectoryName(ProjectPath)!;

    /// <summary>The nearest folder above the project with a .git folder or file (or the scanned folder).</summary>
    public required string RepoRoot { get; init; }

    /// <summary>A web, worker or console app: something <c>dotnet ef</c> can use as the startup project.</summary>
    public bool IsExecutable { get; init; }

    /// <summary>Version of the first Microsoft.EntityFrameworkCore* package referenced, when it can be read.</summary>
    public string? EfVersion { get; init; }

    /// <summary>References any Microsoft.EntityFrameworkCore* package.</summary>
    public bool ReferencesEf { get; init; }

    /// <summary>References Microsoft.EntityFrameworkCore.Design (needed by the startup project).</summary>
    public bool ReferencesEfDesign { get; init; }

    /// <summary>From TargetFramework or TargetFrameworks.</summary>
    public IReadOnlyList<string> TargetFrameworks { get; init; } = [];

    /// <summary>Full paths of the projects this one references.</summary>
    public IReadOnlyList<string> ProjectReferences { get; init; } = [];

    /// <summary>DbContext classes declared in this project, plus contexts named by its migrations.</summary>
    public IReadOnlyList<DbContextInfo> Contexts { get; init; } = [];

    public override string ToString() => Name;
}

/// <summary>A DbContext and the migrations in its project.</summary>
public sealed class DbContextInfo
{
    /// <summary>Class name, e.g. BloggingContext.</summary>
    public required string Name { get; init; }

    /// <summary>Namespace-qualified name when known, else <see cref="Name"/>. Passed to <c>--context</c>.</summary>
    public required string FullName { get; init; }

    /// <summary>The file that declares the class, when it was found.</summary>
    public string? SourcePath { get; init; }

    /// <summary>Migrations of this context, oldest first.</summary>
    public IReadOnlyList<MigrationFile> Migrations { get; init; } = [];

    /// <summary>The ModelSnapshot file, when there is one.</summary>
    public string? SnapshotPath { get; init; }
}

/// <summary>A migration read from its .Designer.cs file.</summary>
public sealed record MigrationFile(string Id, string ContextName, string DesignerPath, string? CodePath)
{
    /// <summary>The part after the timestamp, e.g. "AddBlogUrl".</summary>
    public string Name => Id.Length > 15 && Id[14] == '_' && Id[..14].All(char.IsAsciiDigit) ? Id[15..] : Id;

    /// <summary>When the migration was created, from the id's timestamp (UTC).</summary>
    public DateTime? CreatedUtc => Id.Length >= 14 &&
        DateTime.TryParseExact(Id[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when)
            ? when
            : null;
}

/// <summary>A migration as <c>dotnet ef migrations list --json</c> reports it.</summary>
public sealed record MigrationStatus(string Id, string Name, bool? Applied);

/// <summary>Severity of a line of tool output.</summary>
public enum OutputLevel
{
    Info,
    Data,
    Verbose,
    Warning,
    Error,
    Command,
}

/// <summary>One line of a command's output.</summary>
public sealed record OutputLine(OutputLevel Level, string Text);
