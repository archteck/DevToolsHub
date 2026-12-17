using Microsoft.EntityFrameworkCore;

namespace DevToolsHub.Collector.Core.Data;

public class AppDbContext : DbContext
{
    public DbSet<NamespaceSelection> NamespaceSelections => Set<NamespaceSelection>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<SolutionReport> SolutionReports => Set<SolutionReport>();
    public DbSet<CoverageRun> CoverageRuns => Set<CoverageRun>();

    /// <summary>For tests: where the database lives instead of the hub's folder.</summary>
    public static string? DatabasePathOverride { get; set; }

    /// <summary>
    /// The hub's own database. The first time, it starts as a copy of the CollectorUI app's database (that file is
    /// left as it is), so the recent solutions, namespace choices and coverage history carry over.
    /// </summary>
    private static string GetDatabasePath()
    {
        if (DatabasePathOverride is { } overridden)
        {
            return overridden;
        }

        var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appDir = Path.Combine(baseDir, "DevToolsHub");
        Directory.CreateDirectory(appDir);
        var dbPath = Path.Combine(appDir, "collector.sqlite");
        var legacy = Path.Combine(baseDir, "CollectorUI", "collectorui.sqlite");
        if (!File.Exists(dbPath) && File.Exists(legacy))
        {
            try
            {
                File.Copy(legacy, dbPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Start empty: the history is a convenience.
            }
        }

        return dbPath;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            var dbPath = GetDatabasePath();
            optionsBuilder.UseSqlite($"Data Source={dbPath}");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NamespaceSelection>()
            .HasIndex(x => new { x.SolutionPath, x.ProjectPath, x.Namespace })
            .IsUnique(false);

        modelBuilder.Entity<AppSetting>()
            .HasIndex(x => x.Key)
            .IsUnique();

        modelBuilder.Entity<SolutionReport>()
            .HasIndex(x => x.SolutionPath)
            .IsUnique();

        modelBuilder.Entity<CoverageRun>()
            .HasIndex(x => new { x.SolutionPath, x.ProjectPath, x.GeneratedAt });
    }

    public static void EnsureCreated()
    {
        using var ctx = new AppDbContext();
        // Apply pending migrations (creates DB if it doesn't exist)
        ctx.Database.Migrate();
    }
}
