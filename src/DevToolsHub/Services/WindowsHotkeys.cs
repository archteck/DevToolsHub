using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace DevToolsHub.Services;

/// <summary>
/// System-wide keys on Windows with RegisterHotKey. The keys belong to one background thread with its own
/// message loop (no window needed): WM_HOTKEY arrives in that thread's queue.
/// </summary>
internal sealed class WindowsHotkeys : IDisposable
{
    private const uint WmHotkey = 0x0312;
    private const uint WmApp = 0x8000;
    private const uint WmQuit = 0x0012;
    private const uint ModNoRepeat = 0x4000;

    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Dictionary<int, Action> _actions = [];
    private readonly TaskCompletionSource<uint> _threadId = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _nextId = 1;

    public WindowsHotkeys()
    {
        var thread = new Thread(Loop) { IsBackground = true, Name = "DevToolsHub hotkeys" };
        thread.Start();
    }

    /// <summary>Returns the id of the registered key, or null and why it couldn't be registered.</summary>
    public async Task<(int? Id, string? Problem)> RegisterAsync(string gesture, Action action)
    {
        if (!HotkeyGesture.TryParse(gesture, out var modifiers, out var key))
        {
            return (null, $"'{gesture}' isn't a key this app understands.");
        }

        var done = new TaskCompletionSource<(int?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await PostAsync(() =>
        {
            var id = _nextId++;
            if (NativeMethods.RegisterHotKey(IntPtr.Zero, id, modifiers | ModNoRepeat, key))
            {
                _actions[id] = action;
                done.SetResult((id, null));
            }
            else
            {
                done.SetResult((null, $"{gesture} is already used by another app."));
            }
        }).ConfigureAwait(false);
        return await done.Task.ConfigureAwait(false);
    }

    public void Unregister(int id) => _ = PostAsync(() =>
    {
        NativeMethods.UnregisterHotKey(IntPtr.Zero, id);
        _actions.Remove(id);
    });

    public void Dispose()
    {
        if (_threadId.Task.IsCompletedSuccessfully)
        {
            NativeMethods.PostThreadMessageW(_threadId.Task.Result, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }
    }

    private async Task PostAsync(Action work)
    {
        var threadId = await _threadId.Task.ConfigureAwait(false);
        _work.Enqueue(work);
        NativeMethods.PostThreadMessageW(threadId, WmApp, IntPtr.Zero, IntPtr.Zero);
    }

    private void Loop()
    {
        // Makes sure the thread has a message queue before anyone posts to it.
        NativeMethods.PeekMessageW(out _, IntPtr.Zero, 0, 0, 0);
        _threadId.SetResult(NativeMethods.GetCurrentThreadId());
        while (NativeMethods.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.Message == WmApp)
            {
                while (_work.TryDequeue(out var work))
                {
                    work();
                }
            }
            else if (msg.Message == WmHotkey && _actions.TryGetValue((int)msg.WParam.ToInt64(), out var action))
            {
                action();
            }
        }

        foreach (var id in _actions.Keys)
        {
            NativeMethods.UnregisterHotKey(IntPtr.Zero, id);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PeekMessageW(out Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostThreadMessageW(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern uint GetCurrentThreadId();
    }
}

/// <summary>Reads "Ctrl+Alt+Right" into the modifier flags and virtual key code of RegisterHotKey.</summary>
internal static class HotkeyGesture
{
    private const uint ModAlt = 0x1;
    private const uint ModControl = 0x2;
    private const uint ModShift = 0x4;
    private const uint ModWin = 0x8;

    /// <summary>"Ctrl+Alt+Right", "Ctrl+Shift+F8", "Win+Alt+K".</summary>
    public static bool TryParse(string gesture, out uint modifiers, out uint key)
    {
        modifiers = 0;
        key = 0;
        foreach (var part in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL":
                    modifiers |= ModControl;
                    break;
                case "ALT":
                    modifiers |= ModAlt;
                    break;
                case "SHIFT":
                    modifiers |= ModShift;
                    break;
                case "WIN" or "META":
                    modifiers |= ModWin;
                    break;
                default:
                    if (key != 0 || !TryKey(part.ToUpperInvariant(), out key))
                    {
                        return false;
                    }

                    break;
            }
        }

        return key != 0 && modifiers != 0;
    }

    private static bool TryKey(string name, out uint key)
    {
        key = name switch
        {
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "SPACE" => 0x20,
            "INSERT" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" => 0x21,
            "PAGEDOWN" => 0x22,
            _ when name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]) => name[0],
            _ when name.Length is 2 or 3 && name[0] == 'F' && int.TryParse(name.AsSpan(1), out var f) && f is >= 1 and <= 24 => (uint)(0x70 + f - 1),
            _ => 0,
        };
        return key != 0;
    }
}
