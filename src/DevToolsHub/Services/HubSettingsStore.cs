using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Services;

/// <summary>What the shell remembers between runs.</summary>
public sealed class ShellSettings
{
    /// <summary>System, Light or Dark.</summary>
    public string Theme { get; set; } = "System";

    public List<string> Favorites { get; set; } = [];

    public string? LastToolId { get; set; }

    /// <summary>The tools opened last, newest first.</summary>
    public List<string> Recent { get; set; } = [];

    /// <summary>The window as it was closed: size and place when not maximised.</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>The folder of repositories that the scanning tools share.</summary>
    public string? WorkspaceFolder { get; set; }

    /// <summary>The solution of the solution page: its .slnx, .sln or .slnf.</summary>
    public string? Solution { get; set; }

    /// <summary>Side bar groups folded away, by title.</summary>
    public List<string> CollapsedGroups { get; set; } = [];

    /// <summary>Tools turned off in Settings, by id: not listed, not searched, never created.</summary>
    public List<string> DisabledTools { get; set; } = [];

    /// <summary>The panes the user dragged to another size, by splitter.</summary>
    public Dictionary<string, string> PaneSizes { get; set; } = [];

    /// <summary>The side bar shows only the icons.</summary>
    public bool SideBarCollapsed { get; set; }

    /// <summary>The first steps on the home page were read.</summary>
    public bool TipsHidden { get; set; }
}

public sealed class WindowPlacement
{
    public double Width { get; set; }

    public double Height { get; set; }

    public int Left { get; set; }

    public int Top { get; set; }

    public bool Maximized { get; set; }
}

[JsonSerializable(typeof(ShellSettings))]
internal sealed partial class ShellJsonContext : JsonSerializerContext;

/// <summary>
/// The hub's one settings file: <c>{ "shell": {...}, "modules": { "&lt;id&gt;": {...} } }</c> in the user's
/// app data folder. A module only sees its own section. Values are written as soon as they change.
/// </summary>
public sealed class HubSettingsStore : ISettingsStore
{
    private const string ShellKey = "shell";
    private const string ModulesKey = "modules";

    private static readonly JsonSerializerOptions s_writeOptions = new() { WriteIndented = true };

    private readonly Lock _lock = new();
    private readonly string _filePath;
    private JsonObject? _root;
    private bool _readOnly;

    public HubSettingsStore(string? filePath = null) => _filePath = filePath ?? DefaultPath;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DevToolsHub", "settings.json");

    public ShellSettings LoadShell() => Read(Root[ShellKey], ShellJsonContext.Default.ShellSettings) ?? new ShellSettings();

    public void SaveShell(ShellSettings settings)
    {
        lock (_lock)
        {
            Root[ShellKey] = JsonSerializer.SerializeToNode(settings, ShellJsonContext.Default.ShellSettings);
            Save();
        }
    }

    public T? Load<T>(string moduleId, JsonTypeInfo<T> typeInfo)
    {
        lock (_lock)
        {
            return Read(Modules[moduleId], typeInfo);
        }
    }

    public void Save<T>(string moduleId, T value, JsonTypeInfo<T> typeInfo)
    {
        lock (_lock)
        {
            Modules[moduleId] = JsonSerializer.SerializeToNode(value, typeInfo);
            Save();
        }
    }

    private JsonObject Root
    {
        get
        {
            _root ??= Load();
            return _root;
        }
    }

    private JsonObject Modules
    {
        get
        {
            if (Root[ModulesKey] is not JsonObject modules)
            {
                modules = [];
                Root[ModulesKey] = modules;
            }

            return modules;
        }
    }

    private static T? Read<T>(JsonNode? node, JsonTypeInfo<T> typeInfo)
    {
        try
        {
            return node is null ? default : node.Deserialize(typeInfo);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private JsonObject Load()
    {
        try
        {
            return File.Exists(_filePath) && JsonNode.Parse(File.ReadAllText(_filePath)) is JsonObject root ? root : [];
        }
        catch (JsonException)
        {
            // Broken by hand or by a crash: start again, but keep what was there.
            KeepBroken();
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use by something else right now: work without it, and never write over what wasn't read.
            _readOnly = true;
            return [];
        }
    }

    private void KeepBroken()
    {
        try
        {
            File.Copy(_filePath, _filePath + ".broken", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _readOnly = true;
        }
    }

    private void Save()
    {
        if (_readOnly)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, Root.ToJsonString(s_writeOptions));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience: never fail the app over them.
        }
    }
}
