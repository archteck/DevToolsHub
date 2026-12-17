using DevToolsHub.Secrets.Core.Services;

namespace DevToolsHub.Tests.Secrets;

public sealed class UserSecretsPathsTests
{
    [Fact]
    public void UsesAppDataWhenSet()
    {
        var root = UserSecretsPaths.ResolveRoot(name => name == "APPDATA" ? Path.Combine("C", "Roaming") : "/home/someone");

        Assert.Equal(Path.Combine("C", "Roaming", "Microsoft", "UserSecrets"), root);
    }

    [Fact]
    public void UsesHomeOtherwise()
    {
        var root = UserSecretsPaths.ResolveRoot(name => name == "HOME" ? "/home/someone" : null);

        Assert.Equal(Path.Combine("/home/someone", ".microsoft", "usersecrets"), root);
    }

    [Theory]
    [InlineData("c4f1a6e2-1111-4a2b-9c3d-000000000001", true)]
    [InlineData("my-app-secrets", true)]
    [InlineData("", false)]
    [InlineData(" padded ", false)]
    [InlineData("..", false)]
    [InlineData("a/b", false)]
    [InlineData("a\\b", false)]
    [InlineData("a:b", false)]
    public void ValidatesIds(string id, bool valid) => Assert.Equal(valid, UserSecretsPaths.IsValidId(id));

    [Fact]
    public void BuildsSecretsPath()
    {
        using var temp = new TempDir();
        var paths = new UserSecretsPaths(temp.Root);

        Assert.Equal(Path.Combine(temp.Root, "abc", "secrets.json"), paths.GetSecretsPath("abc"));
        Assert.Throws<ArgumentException>(() => paths.GetSecretsPath("../escape"));
    }

    [Fact]
    public void ListsStoreFolders()
    {
        using var temp = new TempDir();
        temp.Write(Path.Combine("b-store", "secrets.json"));
        temp.Create("a-store");
        var paths = new UserSecretsPaths(temp.Root);

        Assert.Equal(["a-store", "b-store"], paths.ListStoreIds());
        Assert.Empty(new UserSecretsPaths(Path.Combine(temp.Root, "missing")).ListStoreIds());
    }
}
