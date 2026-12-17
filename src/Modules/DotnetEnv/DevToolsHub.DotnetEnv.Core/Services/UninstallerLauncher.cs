using System.ComponentModel;
using System.Diagnostics;
using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

public static class UninstallerLauncher
{
    /// <summary>
    /// Starts a registered uninstaller through the shell, so Windows shows its admin prompt.
    /// Returns null when it started, or why it didn't.
    /// </summary>
    public static string? Start(Uninstaller uninstaller)
    {
        ArgumentNullException.ThrowIfNull(uninstaller);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(uninstaller.FileName, uninstaller.Arguments)
            {
                UseShellExecute = true,
            });
            return process is null ? "The uninstaller didn't start." : null;
        }
        catch (Win32Exception ex)
        {
            // 1223: the user said no to the admin prompt.
            return ex.NativeErrorCode == 1223 ? "Cancelled at the admin prompt." : ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }
}
