using DevToolsHub.Secrets.Core.Services;

namespace DevToolsHub.Tests.Secrets;

public sealed class ProjectScannerTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Project(string properties) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net11.0</TargetFramework>
            {properties}
          </PropertyGroup>
        </Project>
        """;

    [Fact]
    public void ReadsIdFromProjectFile()
    {
        var path = _temp.Write(Path.Combine("Bookstore", "Bookstore.Api.csproj"), Project("<UserSecretsId>bookstore-api</UserSecretsId>"));

        var project = ProjectScanner.Read(path);

        Assert.Equal("Bookstore.Api", project.Name);
        Assert.Equal("bookstore-api", project.UserSecretsId);
        Assert.True(project.HasUsableId);
        Assert.False(project.IdFromProps);
    }

    [Fact]
    public void ReadsIdFromNearestDirectoryBuildProps()
    {
        _temp.Write(Path.Combine("repo", "Directory.Build.props"), Project("<UserSecretsId>shared-id</UserSecretsId>"));
        var path = _temp.Write(Path.Combine("repo", "src", "Web", "Web.csproj"), Project(string.Empty));

        var project = ProjectScanner.Read(path);

        Assert.Equal("shared-id", project.UserSecretsId);
        Assert.True(project.IdFromProps);
        Assert.EndsWith("Directory.Build.props", project.IdSourcePath, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectValueWinsOverProps()
    {
        _temp.Write(Path.Combine("repo", "Directory.Build.props"), Project("<UserSecretsId>shared-id</UserSecretsId>"));
        var path = _temp.Write(Path.Combine("repo", "Web", "Web.csproj"), Project("<UserSecretsId>own-id</UserSecretsId>"));

        Assert.Equal("own-id", ProjectScanner.Read(path).UserSecretsId);
    }

    [Fact]
    public void FlagsMsBuildExpressions()
    {
        var path = _temp.Write(Path.Combine("x", "X.csproj"), Project("<UserSecretsId>$(MSBuildProjectName)-secrets</UserSecretsId>"));

        var project = ProjectScanner.Read(path);

        Assert.False(project.HasUsableId);
        Assert.Contains("MSBuild expression", project.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ScanFindsProjectsAndSkipsOutputFolders()
    {
        _temp.Write(Path.Combine("repos", "A", "A.csproj"), Project("<UserSecretsId>a</UserSecretsId>"));
        _temp.Write(Path.Combine("repos", "B", "B.fsproj"), Project(string.Empty));
        _temp.Write(Path.Combine("repos", "A", "bin", "Copy.csproj"), Project("<UserSecretsId>copy</UserSecretsId>"));
        _temp.Write(Path.Combine("repos", ".git", "Hidden.csproj"), Project(string.Empty));
        _temp.Write(Path.Combine("repos", "C", "notes.proj.txt"), "x");

        var found = ProjectScanner.Scan(Path.Combine(_temp.Root, "repos"), ct: TestContext.Current.CancellationToken);

        Assert.Equal(["A", "B"], found.Select(p => p.Name));
        Assert.Null(found[1].UserSecretsId);
    }

    [Fact]
    public void BrokenXmlIsAProblemNotACrash()
    {
        var path = _temp.Write(Path.Combine("x", "Broken.csproj"), "<Project><PropertyGroup>");

        var project = ProjectScanner.Read(path);

        Assert.NotNull(project.Problem);
        Assert.False(project.HasUsableId);
    }
}
