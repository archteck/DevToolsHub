using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using Avalonia.Threading;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Services;

/// <summary>
/// Global keys (Windows: RegisterHotKey) and the command pipe used by <c>DevToolsHub --run &lt;command&gt;</c>,
/// which works on every system and can be bound to a key in the desktop's own shortcut settings.
/// </summary>
public sealed class GlobalShortcuts : IGlobalShortcuts, IDisposable
{
    private readonly ConcurrentDictionary<string, Action> _commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _stop = new();
    private readonly WindowsHotkeys? _hotkeys = OperatingSystem.IsWindows() ? new WindowsHotkeys() : null;

    public string? GlobalKeysUnavailableReason =>
        OperatingSystem.IsWindows()
            ? null
            : OperatingSystem.IsMacOS()
                ? "macOS only lets apps with the Accessibility permission see keys pressed in other apps."
                : "Linux desktops (Wayland above all) don't let an app see keys pressed in other apps.";

    public string CommandLineFor(string command)
    {
        var exe = Environment.ProcessPath ?? "DevToolsHub";
        if (exe.EndsWith("dotnet", StringComparison.OrdinalIgnoreCase) || exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            exe = "DevToolsHub";
        }

        return (exe.Contains(' ', StringComparison.Ordinal) ? $"\"{exe}\"" : exe) + " --run " + command;
    }

    public async Task<ShortcutRegistration> RegisterAsync(string command, string gesture, Action action)
    {
        _commands[command] = action;
        var keyRegistered = false;
        string? problem = GlobalKeysUnavailableReason;
        int? hotkeyId = null;
        if (_hotkeys is not null)
        {
            (hotkeyId, problem) = await _hotkeys.RegisterAsync(gesture, () => Dispatcher.UIThread.Post(action)).ConfigureAwait(true);
            keyRegistered = hotkeyId is not null;
        }

        return new ShortcutRegistration(command, gesture, keyRegistered, problem, () =>
        {
            _commands.TryRemove(new KeyValuePair<string, Action>(command, action));
            if (hotkeyId is { } id)
            {
                _hotkeys?.Unregister(id);
            }
        });
    }

    /// <summary>Starts answering <c>--run</c> calls; quietly does nothing if another copy of the app already does.</summary>
    public void StartCommandServer() => _ = Task.Run(() => ServeAsync(_stop.Token));

    public void Dispose()
    {
        _stop.Cancel();
        _hotkeys?.Dispose();
        _stop.Dispose();
    }

    internal static string PipeName
    {
        get
        {
            var user = new string([.. Environment.UserName.Where(char.IsAsciiLetterOrDigit)]);
            return "DevToolsHub-" + (user.Length == 0 ? "user" : user);
        }
    }

    /// <summary>The client side, used by Program before any UI: 0 done, 1 app not running, 2 unknown command.</summary>
    public static int SendCommand(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
            writer.WriteLine(command);
            var answer = reader.ReadLine();
            if (answer == "ok")
            {
                return 0;
            }

            Console.Error.WriteLine($"DevToolsHub doesn't know the command '{command}' right now (is the tool that offers it turned on?).");
            return 2;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("DevToolsHub isn't running.");
            return 1;
        }
    }

    private async Task ServeAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (IOException ex)
            {
                HubLog.Write(HubLogLevel.Warning, "Shortcuts", "Command pipe not started (another copy of the app?): " + ex.Message);
                return;
            }

            await using (pipe.ConfigureAwait(false))
            {
                try
                {
                    await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                    var command = (await reader.ReadLineAsync(token).ConfigureAwait(false))?.Trim() ?? string.Empty;
                    if (_commands.TryGetValue(command, out var action))
                    {
                        Dispatcher.UIThread.Post(action);
                        await writer.WriteLineAsync("ok").ConfigureAwait(false);
                    }
                    else
                    {
                        await writer.WriteLineAsync("unknown").ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException ex)
                {
                    HubLog.Write(HubLogLevel.Warning, "Shortcuts", "Command pipe: " + ex.Message);
                }
            }
        }
    }
}
