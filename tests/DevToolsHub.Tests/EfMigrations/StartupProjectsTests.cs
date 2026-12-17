using DevToolsHub.EfMigrations.Core.Models;
using DevToolsHub.EfMigrations.Core.Services;

namespace DevToolsHub.Tests.EfMigrations;

public class StartupProjectsTests
{
    private static EfProject P(string name, bool exe = false, string repo = "/r", params string[] refs) => new()
    {
        ProjectPath = $"{repo}/{name}/{name}.csproj",
        RepoRoot = repo,
        IsExecutable = exe,
        ProjectReferences = refs.Select(r => $"{repo}/{r}/{r}.csproj").ToList(),
    };

    [Fact]
    public void Apps_that_reference_the_project_come_first()
    {
        var data = P("Data");
        var infra = P("Infra", refs: "Data");
        var admin = P("Admin", exe: true);
        var api = P("Api", exe: true, refs: "Infra"); // references Data through Infra
        var other = P("Api", exe: true, repo: "/other", refs: "Data");

        var candidates = StartupProjects.Candidates(data, [data, infra, admin, api, other]);

        Assert.Equal([api, admin, data], candidates);
    }

    [Fact]
    public void An_app_with_its_own_context_is_its_own_startup()
    {
        var web = P("Web", exe: true);
        var worker = P("Worker", exe: true, refs: "Web");

        Assert.Equal([web, worker], StartupProjects.Candidates(web, [web, worker]));
    }
}
