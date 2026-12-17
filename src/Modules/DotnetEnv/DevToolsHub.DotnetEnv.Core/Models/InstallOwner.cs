namespace DevToolsHub.DotnetEnv.Core.Models;

public enum InstallOwnerKind
{
    /// <summary>A Linux package (dpkg, rpm or pacman owns the folder).</summary>
    LinuxPackage,

    /// <summary>An entry in Windows "Installed apps", with its own uninstaller.</summary>
    WindowsInstaller,
}

/// <summary>What put an SDK or runtime on the machine, as the system itself reports it.</summary>
/// <param name="Name">Package name, or the display name in Installed apps.</param>
/// <param name="Manager">Linux: the package manager to remove it with (apt, dnf, pacman, …).</param>
/// <param name="Uninstaller">Windows: the uninstaller registered for it.</param>
public sealed record InstallOwner(InstallOwnerKind Kind, string Name, string? Manager = null, Uninstaller? Uninstaller = null);

/// <summary>A program to start to uninstall something: Microsoft's own uninstaller on Windows.</summary>
public sealed record Uninstaller(string FileName, string Arguments, string DisplayName)
{
    /// <summary>
    /// Splits a registry UninstallString: <c>"C:\…\dotnet-sdk-8.0.404-win-x64.exe" /uninstall</c> or
    /// <c>MsiExec.exe /X{GUID}</c>.
    /// </summary>
    public static Uninstaller? Parse(string? uninstallString, string displayName)
    {
        var text = uninstallString?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end <= 1 ? null : new Uninstaller(text[1..end], text[(end + 1)..].Trim(), displayName);
        }

        var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0)
        {
            var split = exe + ".exe".Length;
            return new Uninstaller(text[..split], text[split..].Trim(), displayName);
        }

        var space = text.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? new Uninstaller(text, string.Empty, displayName) : new Uninstaller(text[..space], text[(space + 1)..].Trim(), displayName);
    }
}
