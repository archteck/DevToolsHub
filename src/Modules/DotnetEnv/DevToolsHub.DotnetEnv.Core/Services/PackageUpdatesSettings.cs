using System.Text.Json.Serialization;
using DevToolsHub.Abstractions;

namespace DevToolsHub.DotnetEnv.Core.Services;

public sealed class PackageUpdatesSettings
{
    public const string ModuleId = "dotnet-updates";

    public bool IncludePrerelease { get; set; }

    /// <summary>Package ids the user unticked: "Update all" leaves them alone from then on.</summary>
    public List<string> Skipped { get; set; } = [];

    public static PackageUpdatesSettings Load(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.Load(ModuleId, PackageUpdatesJsonContext.Default.PackageUpdatesSettings) ?? new PackageUpdatesSettings();
    }

    public void Save(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        store.Save(ModuleId, this, PackageUpdatesJsonContext.Default.PackageUpdatesSettings);
    }
}

[JsonSerializable(typeof(PackageUpdatesSettings))]
internal sealed partial class PackageUpdatesJsonContext : JsonSerializerContext;
