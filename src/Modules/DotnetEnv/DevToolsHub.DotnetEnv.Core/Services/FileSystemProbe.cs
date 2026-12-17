using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

public static class FileSystemProbe
{
    /// <summary>True when the current user can create and delete files in <paramref name="directory"/>.</summary>
    public static bool CanWriteTo(string directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return false;
        }

        var probe = Path.Combine(directory, $".dotnetenvui-{Guid.NewGuid():N}.tmp");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(probe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort.
            }
        }
    }

    /// <summary>
    /// Deletes a target's folder. Refuses anything that isn't exactly "&lt;sdk or shared folder&gt;/&lt;version&gt;",
    /// so a bad path can never take a parent folder with it.
    /// </summary>
    public static void DeleteTarget(RemovalTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var dir = Path.GetFullPath(target.Directory);
        var parent = Path.GetDirectoryName(dir);
        var basePath = Path.GetFullPath(target.BasePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parent is null
            || !string.Equals(parent, basePath, StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(dir), target.Version.ToString(), StringComparison.Ordinal)
            || !LooksLikeDotnetFolder(basePath, target))
        {
            throw new InvalidOperationException($"Refusing to delete '{dir}': it doesn't look like a .NET {target.Kind} folder.");
        }

        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static bool LooksLikeDotnetFolder(string basePath, RemovalTarget target) => target.Kind == ComponentKind.Sdk
        ? string.Equals(Path.GetFileName(basePath), "sdk", StringComparison.OrdinalIgnoreCase)
        : string.Equals(Path.GetFileName(basePath), target.Name, StringComparison.OrdinalIgnoreCase)
          && string.Equals(Path.GetFileName(Path.GetDirectoryName(basePath)), "shared", StringComparison.OrdinalIgnoreCase);
}
