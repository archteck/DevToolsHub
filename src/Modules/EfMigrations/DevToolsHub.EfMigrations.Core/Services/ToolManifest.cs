using System.Text.Json;

namespace DevToolsHub.EfMigrations.Core.Services;

/// <summary>Finds a local tool manifest (dotnet-tools.json) that lists dotnet-ef.</summary>
public static class ToolManifest
{
    /// <summary>The manifest that <c>dotnet ef</c> would use from <paramref name="directory"/>, when it lists dotnet-ef.</summary>
    public static string? FindWithDotnetEf(string directory)
    {
        for (var dir = directory; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            foreach (var candidate in new[] { Path.Combine(dir, ".config", "dotnet-tools.json"), Path.Combine(dir, "dotnet-tools.json") })
            {
                if (File.Exists(candidate) && ListsDotnetEf(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static bool ListsDotnetEf(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Object
                && tools.EnumerateObject().Any(t => t.Name.Equals(EfCommandBuilder.ToolPackage, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }
}
