using DevToolsHub.EfMigrations.Core.Services;

namespace DevToolsHub.Tests.EfMigrations;

public class ToolManifestTests
{
    [Fact]
    public void Finds_the_manifest_that_lists_dotnet_ef()
    {
        using var dir = new TempDir();
        var manifest = dir.Write("repo/.config/dotnet-tools.json", """
            { "version": 1, "isRoot": true, "tools": { "dotnet-ef": { "version": "9.0.4", "commands": ["dotnet-ef"] } } }
            """);
        var project = dir.Create("repo/src/Data");

        Assert.Equal(manifest, ToolManifest.FindWithDotnetEf(project));
    }

    [Fact]
    public void Ignores_a_manifest_without_dotnet_ef()
    {
        using var dir = new TempDir();
        dir.Write("repo/.config/dotnet-tools.json", """{ "version": 1, "tools": { "kiota": { "version": "1.0.0" } } }""");

        Assert.Null(ToolManifest.FindWithDotnetEf(dir.Create("repo/src")));
    }
}
