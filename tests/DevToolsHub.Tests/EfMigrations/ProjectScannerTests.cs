using DevToolsHub.EfMigrations.Core.Services;

namespace DevToolsHub.Tests.EfMigrations;

public class ProjectScannerTests
{
    [Fact]
    public void Finds_contexts_migrations_and_project_facts()
    {
        using var dir = new TempDir();
        var repo = SampleRepo.Create(dir);

        var projects = ProjectScanner.Scan(dir.Root, TestContext.Current.CancellationToken);

        var data = Assert.Single(projects, p => p.Name == "Bookstore.Data");
        Assert.False(data.IsExecutable);
        Assert.True(data.ReferencesEf);
        Assert.False(data.ReferencesEfDesign);
        Assert.Equal("9.0.4", data.EfVersion); // from Directory.Packages.props
        Assert.Equal(repo, data.RepoRoot);

        Assert.Equal(["BookstoreContext", "ReportingContext"], data.Contexts.Select(c => c.Name));
        var bookstore = data.Contexts[0];
        Assert.Equal("Bookstore.Data.BookstoreContext", bookstore.FullName);
        Assert.Equal([SampleRepo.FirstId, SampleRepo.SecondId], bookstore.Migrations.Select(m => m.Id));
        Assert.Equal("AddBookIsbn", bookstore.Migrations[1].Name);
        Assert.EndsWith("20250203093000_AddBookIsbn.cs", bookstore.Migrations[1].CodePath, StringComparison.Ordinal);
        Assert.EndsWith("BookstoreContextModelSnapshot.cs", bookstore.SnapshotPath, StringComparison.Ordinal);
        Assert.Equal(new DateTime(2025, 2, 3, 9, 30, 0, DateTimeKind.Utc), bookstore.Migrations[1].CreatedUtc);

        // A context that derives from an abstract context of the project.
        Assert.Empty(data.Contexts[1].Migrations);
        Assert.DoesNotContain(data.Contexts, c => c.Name == "AuditedContext");

        var api = Assert.Single(projects, p => p.Name == "Bookstore.Api");
        Assert.True(api.IsExecutable);
        Assert.True(api.ReferencesEfDesign);
        Assert.Empty(api.Contexts);
        Assert.Equal(data.ProjectPath, Assert.Single(api.ProjectReferences));

        // Test projects reference EF but are never startup apps.
        var tests = Assert.Single(projects, p => p.Name == "Bookstore.Tests");
        Assert.False(tests.IsExecutable);
    }

    [Fact]
    public void Shows_a_context_under_the_project_that_holds_its_migrations()
    {
        using var dir = new TempDir();
        dir.Write("Shop/.git/HEAD", "ref");
        dir.Write("Shop/Shop.Data/Shop.Data.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Microsoft.EntityFrameworkCore" Version="8.0.1" /></ItemGroup></Project>""");
        dir.Write("Shop/Shop.Data/ShopContext.cs", "namespace Shop.Data; public class ShopContext : Microsoft.EntityFrameworkCore.DbContext { }");
        dir.Write("Shop/Shop.Migrations/Shop.Migrations.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="../Shop.Data/Shop.Data.csproj" /></ItemGroup></Project>""");
        SampleRepo.Migration(dir, "Shop/Shop.Migrations/Migrations", "20240101000000_First", "Shop.Data.ShopContext");

        var projects = ProjectScanner.Scan(dir.Root, TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(projects, p => p.Name == "Shop.Data").Contexts);
        var migrations = Assert.Single(projects, p => p.Name == "Shop.Migrations");
        var context = Assert.Single(migrations.Contexts);
        Assert.Equal("Shop.Data.ShopContext", context.FullName);
        Assert.Single(context.Migrations);
    }

    [Fact]
    public void Skips_build_output_and_projects_without_ef()
    {
        using var dir = new TempDir();
        dir.Write("App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>""");
        dir.Write("App/obj/Old.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Microsoft.EntityFrameworkCore" Version="8.0.1" /></ItemGroup></Project>""");
        dir.Write("Broken/Broken.csproj", "<Project");

        Assert.Empty(ProjectScanner.Scan(dir.Root, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Reads_identity_contexts_and_version_from_the_project_file()
    {
        using var dir = new TempDir();
        dir.Write("Web/Web.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFrameworks>net8.0;net9.0</TargetFrameworks></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.AspNetCore.Identity.EntityFrameworkCore"><Version>8.0.2</Version></PackageReference>
                <PackageReference Include="Microsoft.EntityFrameworkCore.Tools" Version="8.0.2" />
              </ItemGroup>
            </Project>
            """);
        dir.Write("Web/Data/AppDbContext.cs", """
            namespace Web.Data
            {
                public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
                    : IdentityDbContext<ApplicationUser>(options)
                {
                }
            }
            """);

        var web = Assert.Single(ProjectScanner.Scan(dir.Root, TestContext.Current.CancellationToken));

        Assert.True(web.IsExecutable);
        Assert.True(web.ReferencesEfDesign);
        Assert.Equal("8.0.2", web.EfVersion);
        Assert.Equal(["net8.0", "net9.0"], web.TargetFrameworks);
        Assert.Equal("Web.Data.ApplicationDbContext", Assert.Single(web.Contexts).FullName);
    }
}
