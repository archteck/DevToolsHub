using System.Text.Json;
using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;

namespace DevToolsHub.DotnetEnv.Core.Services;

public sealed class AppSettings
{
    /// <summary>Folder whose global.json resolution was checked last.</summary>
    public string? LastFolder { get; set; }

    /// <summary>Folders scanned for global.json files (e.g. the folder holding all your repos).</summary>
    public List<string> ProjectRoots { get; set; } = [];
}

[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// The tool's section of the hub's settings. The first time, it starts from the settings of the
/// standalone DotnetEnvUI app if they exist (read only: that file is left as it is).
/// </summary>
public sealed class SettingsStore(ISettingsStore store, string? legacyFilePath = null)
{
    public const string ModuleId = "dotnet-sdks";

    private readonly string _legacyFilePath = legacyFilePath ?? Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "DotnetEnvUI", "settings.json");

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
