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

    /// <summary>Local paths of the picked files, one or more; empty when none was.</summary>
    async Task<IReadOnlyList<string>> OpenFilesAsync(string title, IReadOnlyList<FileFilter>? filters = null) =>
        await OpenFileAsync(title, filters).ConfigureAwait(true) is { } path ? [path] : [];

    /// <summary>Local path to save to, or null.</summary>
    Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FileFilter>? filters = null);

    Task<string?> PickFolderAsync(string title, string? startFolder = null);

    /// <summary>A modal question with a few buttons. Returns the index of the button pressed, or -1 when closed.</summary>
    Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> buttons, int defaultIndex = 0, int accentIndex = 0);

    /// <summary>Opens a file or folder with the system's default app, or an https:// address in the browser. False when it couldn't, or when the file is a program: those are never run.</summary>
    Task<bool> OpenInSystemAsync(string path);
}

public static class DialogServiceExtensions
{
    /// <summary>Asks "confirm or cancel"; true when the user confirmed.</summary>
    public static async Task<bool> ConfirmAsync(this IDialogService dialogs, string title, string message, string confirm)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        return await dialogs.ChooseAsync(title, message, [confirm, "Cancel"], defaultIndex: 1, accentIndex: 0).ConfigureAwait(true) == 0;
    }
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

/// <summary>
/// Shortcuts that work while another app has the focus, and commands that can be run from a terminal
/// or a desktop shortcut: <c>DevToolsHub --run &lt;command&gt;</c> calls the action in the running app.
/// </summary>
public interface IGlobalShortcuts
{
    /// <summary>Null when keys pressed in other apps can be caught here; otherwise why not, in one sentence.</summary>
    string? GlobalKeysUnavailableReason { get; }

    /// <summary>The command line that runs <paramref name="command"/> in the running app.</summary>
    string CommandLineFor(string command);

    /// <summary>
    /// Registers <paramref name="command"/> and, where global keys work, <paramref name="gesture"/>
    /// ("Ctrl+Alt+Right"). The action runs on the UI thread. Dispose the result to release both.
    /// </summary>
    Task<ShortcutRegistration> RegisterAsync(string command, string gesture, Action action);
}

/// <summary>A registered shortcut; <see cref="KeyProblem"/> says why the key itself didn't register.</summary>
public sealed class ShortcutRegistration(string command, string gesture, bool keyRegistered, string? keyProblem, Action release) : IDisposable
{
    private Action? _release = release;

    public string Command { get; } = command;

    public string Gesture { get; } = gesture;

    public bool KeyRegistered { get; } = keyRegistered;

    public string? KeyProblem { get; } = keyProblem;

    public void Dispose()
    {
        Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
