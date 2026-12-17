using System.Text.Json;
using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>What the tool remembers between runs. Never holds a connection string.</summary>
public sealed class AppSettings
{
    /// <summary>Folder scanned for projects (e.g. the folder holding all your repos).</summary>
    public string? ProjectRoot { get; set; }

    /// <summary>The DbContext open last: "project path|context name".</summary>
    public string? LastContext { get; set; }

    /// <summary>Build before each command (off adds --no-build).</summary>
    public bool Build { get; set; } = true;

    /// <summary>Startup project chosen for each project, by project path.</summary>
    public Dictionary<string, string> StartupProjects { get; set; } = [];

    /// <summary>ASPNETCORE_ENVIRONMENT chosen for each project, by project path.</summary>
    public Dictionary<string, string> Environments { get; set; } = [];

    /// <summary>Generate idempotent scripts.</summary>
    public bool IdempotentScripts { get; set; } = true;
}

[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// The tool's section of the hub's settings. The first time, it starts from the settings of the
/// standalone EfMigrationsUI app if they exist (read only: that file is left as it is).
/// </summary>
public sealed class SettingsStore(ISettingsStore store, string? legacyFilePath = null)
{
    public const string ModuleId = "ef-migrations";

    private readonly string _legacyFilePath = legacyFilePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EfMigrationsUI", "settings.json");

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
