using DevToolsHub.Secrets.Core.Services;

namespace DevToolsHub.Tests.Secrets;

public sealed class SecretsFileTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void MissingFileIsAnEmptyStore()
    {
        var doc = SecretsFile.Load(Path.Combine(_temp.Root, "none", "secrets.json"));

        Assert.False(doc.Exists);
        Assert.Empty(doc.Entries);
        Assert.Null(doc.ParseError);
    }

    [Fact]
    public void FlattensLikeConfiguration()
    {
        var path = _temp.Write("secrets.json", """
            {
              // comments are allowed
              "ConnectionStrings": { "Bookstore": "Server=localhost;Password=not-a-real-secret" },
              "Features:Beta": true,
              "Retries": 3,
              "Nothing": null,
              "Hosts": [ "a.example", "b.example" ],
            }
            """);

        var doc = SecretsFile.Load(path);

        Assert.Null(doc.ParseError);
        Assert.Equal(
            [
                new("ConnectionStrings:Bookstore", "Server=localhost;Password=not-a-real-secret"),
                new("Features:Beta", "true"),
                new("Retries", "3"),
                new("Nothing", ""),
                new("Hosts:0", "a.example"),
                new("Hosts:1", "b.example"),
            ],
            doc.Entries);
        Assert.Contains(doc.Warnings, w => w.Contains("\"Hosts\" is an array", StringComparison.Ordinal));
    }

    [Fact]
    public void LastDuplicateWins()
    {
        var path = _temp.Write("secrets.json", """{ "Api:Key": "old", "api": { "key": "new" } }""");

        var doc = SecretsFile.Load(path);

        Assert.Equal([new KeyValuePair<string, string>("Api:Key", "new")], doc.Entries);
        Assert.Single(doc.Warnings);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2]")]
    public void ReportsFilesItCannotUse(string content)
    {
        var doc = SecretsFile.Load(_temp.Write("secrets.json", content));

        Assert.NotNull(doc.ParseError);
    }

    [Fact]
    public void SavesFlatAndReadsBack()
    {
        var path = Path.Combine(_temp.Root, "store", "secrets.json");
        var entries = new List<KeyValuePair<string, string>>
        {
            new("ConnectionStrings:Bookstore", "Server=db;User=app;Password=p+a&s<s>"),
            new("Payments:ApiKey", "test-key-ünïcode"),
        };

        var hash = SecretsFile.Save(path, entries, expectedHash: null);
        var text = File.ReadAllText(path);
        var doc = SecretsFile.Load(path);

        Assert.Equal(entries, doc.Entries);
        Assert.Equal(hash, doc.ContentHash);
        Assert.Contains("\"ConnectionStrings:Bookstore\": \"Server=db;User=app;Password=p+a&s<s>\"", text, StringComparison.Ordinal);
        Assert.Contains("ünïcode", text, StringComparison.Ordinal);
        Assert.False(File.Exists(path + ".tmp"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public void RefusesToOverwriteAFileChangedOnDisk()
    {
        var path = _temp.Write("secrets.json", """{ "A": "1" }""");
        var loaded = SecretsFile.Load(path);
        File.WriteAllText(path, """{ "A": "2" }""");

        Assert.Throws<SecretsChangedOnDiskException>(() => SecretsFile.Save(path, [new("A", "3")], loaded.ContentHash));
        SecretsFile.Save(path, [new("A", "3")], loaded.ContentHash, checkConflicts: false);
        Assert.Equal("3", SecretsFile.Load(path).Entries.Single().Value);
    }

    [Fact]
    public void RefusesToCreateAFileSomeoneElseCreated()
    {
        var path = _temp.Write("secrets.json", """{ "A": "1" }""");

        Assert.Throws<SecretsChangedOnDiskException>(() => SecretsFile.Save(path, [new("B", "2")], expectedHash: null));
    }

    [Theory]
    [InlineData(new[] { "A", "B:C" }, null)]
    [InlineData(new[] { "A", "a" }, "twice")]
    [InlineData(new[] { "" }, "no name")]
    [InlineData(new[] { " A" }, "space")]
    [InlineData(new[] { "A::B" }, "empty section")]
    [InlineData(new[] { "A:" }, "empty section")]
    public void ValidatesKeys(string[] keys, string? problem)
    {
        var result = SecretsFile.Validate(keys);

        if (problem is null)
        {
            Assert.Null(result);
        }
        else
        {
            Assert.Contains(problem, result, StringComparison.Ordinal);
        }
    }
}
