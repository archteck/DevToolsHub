using System.Text;
using DevToolsHub.Secrets.Core.Services;

namespace DevToolsHub.Tests.Secrets;

public sealed class ProjectFileEditorTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AddsToFirstUnconditionalPropertyGroupKeepingFormatting()
    {
        var path = _temp.Write("Web.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">

              <PropertyGroup Condition="'$(Configuration)' == 'Debug'">
                <Optimize>false</Optimize>
              </PropertyGroup>

              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>

            </Project>

            """);

        var id = ProjectFileEditor.AddUserSecretsId(path, "new-id");

        Assert.Equal("new-id", id);
        Assert.Equal("""
            <Project Sdk="Microsoft.NET.Sdk.Web">

              <PropertyGroup Condition="'$(Configuration)' == 'Debug'">
                <Optimize>false</Optimize>
              </PropertyGroup>

              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <Nullable>enable</Nullable>
                <UserSecretsId>new-id</UserSecretsId>
              </PropertyGroup>

            </Project>

            """, File.ReadAllText(path));
        Assert.Equal("new-id", ProjectScanner.Read(path).UserSecretsId);
    }

    [Fact]
    public void KeepsCrLfBomAndDeclaration()
    {
        var text = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Project>\r\n  <PropertyGroup>\r\n    <OutputType>Exe</OutputType>\r\n  </PropertyGroup>\r\n</Project>\r\n";
        var path = Path.Combine(_temp.Root, "App.csproj");
        File.WriteAllBytes(path, [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)]);

        ProjectFileEditor.AddUserSecretsId(path, "abc");

        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Project>\r\n  <PropertyGroup>\r\n    <OutputType>Exe</OutputType>\r\n    <UserSecretsId>abc</UserSecretsId>\r\n  </PropertyGroup>\r\n</Project>\r\n",
            Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    [Fact]
    public void CreatesAPropertyGroupWhenThereIsNone()
    {
        var path = _temp.Write("Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <Compile Include=\"a.cs\" />\n  </ItemGroup>\n</Project>\n");

        ProjectFileEditor.AddUserSecretsId(path, "abc");

        Assert.Equal(
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <UserSecretsId>abc</UserSecretsId>\n  </PropertyGroup>\n  <ItemGroup>\n    <Compile Include=\"a.cs\" />\n  </ItemGroup>\n</Project>\n",
            File.ReadAllText(path));
    }

    [Fact]
    public void RefusesWhenAnIdIsThere()
    {
        var path = _temp.Write("Lib.csproj", "<Project><PropertyGroup><UserSecretsId>x</UserSecretsId></PropertyGroup></Project>");

        Assert.Throws<InvalidOperationException>(() => ProjectFileEditor.AddUserSecretsId(path));
    }

    [Fact]
    public void NewIdsAreGuids()
    {
        var path = _temp.Write("Lib.csproj", "<Project><PropertyGroup></PropertyGroup></Project>");

        var id = ProjectFileEditor.AddUserSecretsId(path);

        Assert.True(Guid.TryParse(id, out _));
        Assert.Equal(id, ProjectScanner.Read(path).UserSecretsId);
    }
}
