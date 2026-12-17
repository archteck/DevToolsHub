using System.Text.Json;
using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Packages.Core.Services;

/// <summary>What the app remembers between runs.</summary>
public sealed class AppSettings
{
    /// <summary>Folder scanned for projects (a repository or a folder of repositories).</summary>
    public string? ProjectRoot { get; set; }

    /// <summary>Offer prerelease versions as updates.</summary>
    public bool IncludePrerelease { get; set; }

    /// <summary>How far "Update all" goes: 0 patch, 1 minor, 2 major.</summary>
    public int BulkLevel { get; set; } = 1;
}

[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// The tool's section of the hub's settings. The first time, it starts from the settings of the
/// standalone PackagesUI app if they exist (read only: that file is left as it is).
/// </summary>
public sealed class SettingsStore(ISettingsStore store, string? legacyFilePath = null)
{
    public const string ModuleId = "nuget-packages";

    private readonly string _legacyFilePath = legacyFilePath ?? Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "PackagesUI", "settings.json");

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
