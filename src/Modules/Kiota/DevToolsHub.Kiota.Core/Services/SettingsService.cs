using System.Globalization;
using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;
using DevToolsHub.Kiota.Core.Interfaces;
using Microsoft.Data.Sqlite;

namespace DevToolsHub.Kiota.Core.Services;

/// <summary>The module's section of the hub's settings: a small set of keys and text values.</summary>
public sealed class KiotaSettings
{
    public Dictionary<string, string> Values { get; set; } = new(StringComparer.Ordinal);
}

[JsonSerializable(typeof(KiotaSettings))]
internal sealed partial class KiotaSettingsJsonContext : JsonSerializerContext;

/// <summary>
/// Keeps the tool's settings in the hub's settings file. The first time, it starts from the values of the
/// standalone KiotaUiClient app (its SQLite database is only read, never changed).
/// </summary>
public sealed class SettingsService : ISettingsService
{
    public const string ModuleId = "kiota-client";

    /// <summary>Keys worth bringing over from the old app; window size and theme belong to the hub now.</summary>
    private static readonly string[] _legacyKeys = ["Kiota.RecentProfiles"];

    private readonly ISettingsStore _store;
    private readonly string _legacyDatabasePath;
    private readonly Lock _gate = new();
    private KiotaSettings? _settings;

    public SettingsService(ISettingsStore store, string? legacyDatabasePath = null)
    {
        _store = store;
        _legacyDatabasePath = legacyDatabasePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KiotaUiClient", "kiotauiclient.sqlite");
    }

    public Task<double> GetDoubleAsync(string key, double defaultValue)
    {
        var text = Get(key);
        return Task.FromResult(
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : defaultValue);
    }

    public Task SetDoubleAsync(string key, double value)
    {
        Set(key, value.ToString(CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }

    public Task<string?> GetStringAsync(string key) => Task.FromResult(Get(key));

    public Task SetStringAsync(string key, string value)
    {
        Set(key, value);
        return Task.CompletedTask;
    }

    private string? Get(string key)
    {
        lock (_gate)
        {
            return Settings.Values.TryGetValue(key, out var value) ? value : null;
        }
    }

    private void Set(string key, string value)
    {
        lock (_gate)
        {
            Settings.Values[key] = value;
            _store.Save(ModuleId, Settings, KiotaSettingsJsonContext.Default.KiotaSettings);
        }
    }

    private KiotaSettings Settings
        => _settings ??= _store.Load(ModuleId, KiotaSettingsJsonContext.Default.KiotaSettings)
                         ?? LoadLegacy()
                         ?? new KiotaSettings();

    private KiotaSettings? LoadLegacy()
    {
        if (!File.Exists(_legacyDatabasePath))
        {
            return null;
        }

        try
        {
            var settings = new KiotaSettings();
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = _legacyDatabasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };
            using var connection = new SqliteConnection(builder.ToString());
            connection.Open();
            foreach (var key in _legacyKeys)
            {
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT Value FROM AppSettings WHERE Key = $key";
                command.Parameters.AddWithValue("$key", key);
                if (command.ExecuteScalar() is string value)
                {
                    settings.Values[key] = value;
                }
            }

            return settings;
        }
        catch (SqliteException)
        {
            return null;
        }
    }
}
