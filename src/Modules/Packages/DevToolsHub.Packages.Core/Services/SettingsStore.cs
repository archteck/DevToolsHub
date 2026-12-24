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

/// <summary>
/// What the last finished check of a folder found: the home page shows it with its date, so it says how things were
/// without going on the network by itself, and the solution page which packages to update.
/// </summary>
public sealed class PackageCheckResult
{
    public string Folder { get; set; } = string.Empty;

    public DateTimeOffset CheckedAt { get; set; }

    public int Packages { get; set; }

    public int Vulnerable { get; set; }

    public int Outdated { get; set; }

    /// <summary>Packages no feed answered for: with some, "none vulnerable" isn't the whole story.</summary>
    public int NotChecked { get; set; }

    /// <summary>The vulnerable ones. Null in a check of a version that only kept how many.</summary>
    public List<FoundVulnerability>? Found { get; set; }
}

/// <summary>A vulnerable package of the last check, and the projects that have it.</summary>
public sealed class FoundVulnerability
{
    public string Id { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    /// <summary>High, Critical...</summary>
    public string Severity { get; set; } = string.Empty;

    /// <summary>The package that brings it, when no project asks for it.</summary>
    public string? ComesWith { get; set; }

    /// <summary>The project files, in full.</summary>
    public List<string> Projects { get; set; } = [];
}

[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(PackageCheckResult))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// The tool's section of the hub's settings. The first time, it starts from the settings of the
/// standalone PackagesUI app if they exist (read only: that file is left as it is).
/// </summary>
public sealed class SettingsStore(ISettingsStore store, string? legacyFilePath = null)
{
    public const string ModuleId = "nuget-packages";
    private const string LastCheckId = "nuget-packages-last-check";

    private readonly string _legacyFilePath = legacyFilePath ?? Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "PackagesUI", "settings.json");

    public AppSettings Load() =>
        store.Load(ModuleId, SettingsJsonContext.Default.AppSettings) ?? LoadLegacy() ?? new AppSettings();

    public void Save(AppSettings settings) => store.Save(ModuleId, settings, SettingsJsonContext.Default.AppSettings);

    public PackageCheckResult? LoadLastCheck() => store.Load(LastCheckId, SettingsJsonContext.Default.PackageCheckResult);

    public void SaveLastCheck(PackageCheckResult result) => store.Save(LastCheckId, result, SettingsJsonContext.Default.PackageCheckResult);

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
