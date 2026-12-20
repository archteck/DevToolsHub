using System.Runtime;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Services;

/// <summary>
/// Gives memory back to the system while the window is in the background: a full compacting
/// collection that returns the GC's spare memory, and on Linux the C heap's free pages too.
/// The app then shows its real size in Task Manager instead of what it once needed.
/// </summary>
internal sealed class MemoryTrimmer
{
    private static readonly TimeSpan s_delay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan s_minimumGap = TimeSpan.FromMinutes(1);
    private readonly DispatcherTimer _timer;
    private DateTime _lastTrim = DateTime.MinValue;

    public MemoryTrimmer(Window window)
    {
        _timer = new DispatcherTimer { Interval = s_delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Trim();
        };
        window.Deactivated += (_, _) => _timer.Start();
        window.Activated += (_, _) => _timer.Stop();
    }

    /// <summary>Trims, at most once a minute unless <paramref name="now"/> (the About menu's button).</summary>
    public void Trim(bool now = false)
    {
        if (!now && DateTime.UtcNow - _lastTrim < s_minimumGap)
        {
            return;
        }

        _lastTrim = DateTime.UtcNow;
        var before = Environment.WorkingSet;
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (OperatingSystem.IsLinux())
        {
            try
            {
                _ = MallocTrim(0);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                // Not glibc (musl): nothing to trim.
            }
        }

        HubLog.Write(HubLogLevel.Information, "Memory", $"Trimmed while in the background: {before / 1048576} MB -> {Environment.WorkingSet / 1048576} MB");
    }

    [DllImport("libc", EntryPoint = "malloc_trim")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int MallocTrim(nuint pad);
}
