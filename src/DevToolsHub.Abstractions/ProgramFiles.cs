namespace DevToolsHub.Abstractions;

/// <summary>Tells programs and scripts, which "open" would run, from documents.</summary>
public static class ProgramFiles
{
    private static readonly HashSet<string> s_extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".pif", ".cpl", ".msi", ".msp", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller",
        ".application", ".appref-ms", ".gadget", ".msc", ".bat", ".cmd", ".ps1", ".psc1", ".vbs", ".vbe", ".js", ".jse", ".wsf",
        ".wsh", ".hta", ".sct", ".reg", ".inf", ".lnk", ".url", ".scf", ".chm", ".settingcontent-ms", ".library-ms", ".jar",
        ".sh", ".command", ".tool", ".workflow", ".pkg", ".app", ".desktop", ".appimage", ".run", ".deb", ".rpm",
    };

    /// <summary>True when the system would run the file, or install it, instead of showing it.</summary>
    public static bool IsProgram(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        // Windows drops dots and spaces at the end of a name: "a.exe. " is a.exe.
        return s_extensions.Contains(Path.GetExtension(path.TrimEnd('.', ' ')));
    }
}
