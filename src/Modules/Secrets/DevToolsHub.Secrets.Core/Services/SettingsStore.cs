using System.Text.Json;
using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Secrets.Core.Services;

/// <summary>What the app remembers between runs. Never holds a secret value.</summary>
public sealed class AppSettings
{
    /// <summary>Folder scanned for projects (e.g. the folder holding all your repos).</summary>
    public string? ProjectRoot { get; set; }

    /// <summary>UserSecretsId of the store that was open last.</summary>
    public string? LastSecretsId { get; set; }

    /// <summary>List projects that have no UserSecretsId too.</summary>
    public bool ShowAllProjects { get; set; }

    /// <summary>Hide the secret stores that no project in the scanned folder uses.</summary>
    public bool HideOtherStores { get; set; }
}

[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// The tool's section of the hub's settings. The first time, it starts from the settings of the
/// standalone SecretsUI app if they exist (read only: that file is left as it is).
/// </summary>
public sealed class SettingsStore(ISettingsStore store, string? legacyFilePath = null)
{
    public const string ModuleId = "user-secrets";

    private readonly string _legacyFilePath = legacyFilePath ?? Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "SecretsUI", "settings.json");

    public AppSettings Load() =>
        store.Load(ModuleId, SettingsJsonContext.Default.AppSettings) ?? LoadLegacy() ?? new AppSettings();

    public void Save(AppSettings settings) => store.Save(ModuleId, settings, SettingsJsonContext.Default.AppSettings);

    private AppSettings? LoadLegacy()
    {
        try
        {
            return File.Exists(_legacyFilePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(_legacyFilePath), SettingsJsonContext.Default.AppSettings)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
