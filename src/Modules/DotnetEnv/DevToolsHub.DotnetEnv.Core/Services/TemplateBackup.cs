using System.Text.Json;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>
/// A template package as it was before an update. <c>dotnet new install</c> removes the installed version before it
/// downloads the new one, so a network failure in between leaves the user without the templates: this puts back the
/// package and the list <c>dotnet new</c> keeps of them. Held in memory (these packages are small).
/// </summary>
internal sealed class TemplateBackup
{
    private readonly string _listPath;
    private readonly byte[] _list;
    private readonly string _packagePath;
    private readonly byte[] _package;

    private TemplateBackup(string listPath, byte[] list, string packagePath, byte[] package) =>
        (_listPath, _list, _packagePath, _package) = (listPath, list, packagePath, package);

    /// <summary>Where <c>dotnet new</c> keeps what is installed.</summary>
    public static string DefaultFolder()
    {
        var home = Environment.GetEnvironmentVariable("DOTNET_CLI_HOME");
        return Path.Combine(string.IsNullOrEmpty(home) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : home, ".templateengine");
    }

    /// <summary>Null when the package or the list isn't where it is expected.</summary>
    public static TemplateBackup? Take(string folder, string id)
    {
        try
        {
            var listPath = Path.Combine(folder, "packages.json");
            var list = File.ReadAllBytes(listPath);
            using var json = JsonDocument.Parse(File.ReadAllText(listPath));
            foreach (var entry in json.RootElement.GetProperty("Packages").EnumerateArray())
            {
                if (entry.TryGetProperty("Details", out var details) && details.ValueKind == JsonValueKind.Object
                    && details.TryGetProperty("PackageId", out var packageId) && string.Equals(packageId.GetString(), id, StringComparison.OrdinalIgnoreCase)
                    && entry.GetProperty("MountPointUri").GetString() is { } path)
                {
                    return new TemplateBackup(listPath, list, path, File.ReadAllBytes(path));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Another layout than the one known here: no backup.
        }

        return null;
    }

    /// <summary>False when the files couldn't be written.</summary>
    public bool Restore()
    {
        try
        {
            if (!File.Exists(_packagePath))
            {
                File.WriteAllBytes(_packagePath, _package);
            }

            var temporary = _listPath + ".devtoolshub";
            File.WriteAllBytes(temporary, _list);
            File.Move(temporary, _listPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
