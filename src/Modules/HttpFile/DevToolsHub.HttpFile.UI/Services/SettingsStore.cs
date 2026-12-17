using System.Text.Json;
using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;

namespace DevToolsHub.HttpFile.UI.Services;

/// <summary>What the app remembers between runs. Never any variable or secret values.</summary>
public sealed class AppSettings
{
    /// <summary>Folder searched for .http files (a repository or a folder of repositories).</summary>
    public string? RootFolder { get; set; }

    /// <summary>The .http file open last time.</summary>
    public string? LastFile { get; set; }

    /// <summary>Name of the environment picked last time.</summary>
    public string? Environment { get; set; }

    public int TimeoutSeconds { get; set; } = 100;

    public bool FollowRedirects { get; set; } = true;

    /// <summary>Accept untrusted certificates from localhost only (the ASP.NET development certificate).</summary>
    public bool TrustLocalhostCertificates { get; set; }

    public bool WrapResponse { get; set; }
}

[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// The tool's section of the hub's settings. The first time, it starts from the settings of the
/// standalone HttpFileUI app if they exist (read only: that file is left as it is).
/// </summary>
public sealed class SettingsStore(ISettingsStore store, string? legacyFilePath = null)
{
    public const string ModuleId = "http-file";

    private readonly string _legacyFilePath = legacyFilePath ?? Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "HttpFileUI", "settings.json");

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
