using System.Text.Json.Serialization.Metadata;

namespace DevToolsHub.Abstractions;

/// <summary>
/// One section of the hub's settings file per module. Never store secret values here:
/// the file is plain JSON in the user's app data folder.
/// </summary>
public interface ISettingsStore
{
    T? Load<T>(string moduleId, JsonTypeInfo<T> typeInfo);

    void Save<T>(string moduleId, T value, JsonTypeInfo<T> typeInfo);
}

public sealed record FileFilter(string Name, IReadOnlyList<string> Patterns);

public interface IDialogService
{
    /// <summary>Local path of the picked file, or null.</summary>
    Task<string?> OpenFileAsync(string title, IReadOnlyList<FileFilter>? filters = null);

    /// <summary>Local path to save to, or null.</summary>
    Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FileFilter>? filters = null);

    Task<string?> PickFolderAsync(string title, string? startFolder = null);
}

public interface IClipboardService
{
    Task SetTextAsync(string text);

    Task<string?> GetTextAsync();
}

public interface INotifier
{
    /// <summary>A short message in the status bar ("Copied", "Saved to ...").</summary>
    void ShowInfo(string message);

    void ShowError(string message);
}
