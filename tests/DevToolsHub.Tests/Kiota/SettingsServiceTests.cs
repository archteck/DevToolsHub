using DevToolsHub.Kiota.Core.Services;
using DevToolsHub.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DevToolsHub.Tests.Kiota;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"kiota-settings-{Guid.NewGuid():N}");

    public SettingsServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ValuesAreSavedInTheHubSettings()
    {
        var path = Path.Combine(_root, "settings.json");
        var first = new SettingsService(new HubSettingsStore(path), Path.Combine(_root, "none.sqlite"));
        await first.SetStringAsync("Kiota.RecentProfiles", "[]");
        await first.SetDoubleAsync("Some.Number", 1.5);

        var second = new SettingsService(new HubSettingsStore(path), Path.Combine(_root, "none.sqlite"));

        Assert.Equal("[]", await second.GetStringAsync("Kiota.RecentProfiles"));
        Assert.Equal(1.5, await second.GetDoubleAsync("Some.Number", 0));
        Assert.Equal(7, await second.GetDoubleAsync("Missing", 7));
        Assert.Contains("kiota-client", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RecentProfilesComeFromTheOldAppTheFirstTime()
    {
        var legacy = Path.Combine(_root, "kiotauiclient.sqlite");
        using (var connection = new SqliteConnection($"Data Source={legacy}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE AppSettings (Id INTEGER PRIMARY KEY AUTOINCREMENT, Key TEXT NOT NULL, Value TEXT NOT NULL);" +
                "INSERT INTO AppSettings (Key, Value) VALUES ('Kiota.RecentProfiles', '[{\"ClientName\":\"BookstoreClient\"}]');" +
                "INSERT INTO AppSettings (Key, Value) VALUES ('App.Theme', 'Dark');";
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var service = new SettingsService(new HubSettingsStore(Path.Combine(_root, "settings.json")), legacy);

        Assert.Contains("BookstoreClient", await service.GetStringAsync("Kiota.RecentProfiles"), StringComparison.Ordinal);
        Assert.Null(await service.GetStringAsync("App.Theme"));
    }
}
