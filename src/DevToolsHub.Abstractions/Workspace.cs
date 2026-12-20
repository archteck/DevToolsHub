namespace DevToolsHub.Abstractions;

/// <summary>
/// The folder that holds the user's repositories, shared by every tool that scans one (EF Core migrations,
/// user secrets, NuGet packages, .http files, git repositories...): pick it once, in any of them or in the
/// side bar, and the others follow.
/// </summary>
public interface IWorkspace
{
    /// <summary>Full path of the folder, or null before one is picked.</summary>
    string? Folder { get; }

    /// <summary>Raised on the UI thread after <see cref="Folder"/> changed.</summary>
    event EventHandler? FolderChanged;

    /// <summary>Changes the folder; the same folder again (any case, trailing slash) does nothing.</summary>
    void SetFolder(string? folder);
}

/// <summary>The workspace kept in memory; <paramref name="saved"/> is called to store a new folder.</summary>
public sealed class Workspace(string? folder = null, Action<string?>? saved = null) : IWorkspace
{
    public string? Folder { get; private set; } = Normalize(folder);

    public event EventHandler? FolderChanged;

    public void SetFolder(string? folder)
    {
        var value = Normalize(folder);
        if (SamePath(value, Folder))
        {
            return;
        }

        Folder = value;
        saved?.Invoke(value);
        FolderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True when both name the same folder (or both are empty).</summary>
    public static bool SamePath(string? a, string? b)
    {
        a = Normalize(a);
        b = Normalize(b);
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return string.Equals(a, b, comparison);
    }

    private static string? Normalize(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        var path = folder.Trim().Trim('"');
        try
        {
            path = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }

        var root = Path.GetPathRoot(path);
        return path.Length > (root?.Length ?? 0) ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;
    }
}

public static class WorkspaceExtensions
{
    /// <summary>
    /// The folder a tool starts with: the workspace when one is set, otherwise the tool's own last folder,
    /// which then becomes the workspace (so a folder picked before the workspace existed isn't lost).
    /// </summary>
    public static string? Adopt(this IWorkspace workspace, string? ownFolder)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        if (workspace.Folder is { } folder)
        {
            return folder;
        }

        if (!string.IsNullOrWhiteSpace(ownFolder))
        {
            workspace.SetFolder(ownFolder);
        }

        return ownFolder;
    }
}
