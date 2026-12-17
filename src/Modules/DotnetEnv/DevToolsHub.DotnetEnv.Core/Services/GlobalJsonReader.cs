using System.Text.Json;
using DevToolsHub.DotnetEnv.Core.Models;

namespace DevToolsHub.DotnetEnv.Core.Services;

/// <summary>Finds and reads global.json files the way the dotnet muxer does.</summary>
public static class GlobalJsonReader
{
    public const string FileName = "global.json";

    private static readonly JsonDocumentOptions s_options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// The global.json that applies to <paramref name="startDirectory"/>: the first one found in it or in a parent
    /// folder, or null when there is none.
    /// </summary>
    public static string? Find(string startDirectory, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var dir = string.IsNullOrWhiteSpace(startDirectory) ? null : Path.GetFullPath(startDirectory);
        while (!string.IsNullOrEmpty(dir))
        {
            var candidate = Path.Combine(dir, FileName);
            if (fileExists(candidate))
            {
                return candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    public static GlobalJsonFile Load(string filePath)
    {
        try
        {
            return Parse(filePath, File.ReadAllText(filePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Empty(filePath, $"Can't read the file: {ex.Message}");
        }
    }

    public static GlobalJsonFile Parse(string filePath, string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json ?? string.Empty, s_options);
        }
        catch (JsonException ex)
        {
            return Empty(filePath, $"Invalid JSON: {ex.Message}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Empty(filePath, "The file is not a JSON object.");
            }

            string? testRunner = null;
            if (TryGetObject(doc.RootElement, "test", out var test))
            {
                testRunner = GetString(test, "runner");
            }

            if (!TryGetObject(doc.RootElement, "sdk", out var sdk))
            {
                return Empty(filePath, null) with { TestRunner = testRunner };
            }

            var versionText = GetString(sdk, "version");
            DotnetVersion? version = null;
            string? error = null;
            if (versionText is not null && !DotnetVersion.TryParse(versionText, out version))
            {
                error = $"sdk.version '{versionText}' is not a valid SDK version.";
            }

            bool? allowPrerelease = null;
            if (TryGetProperty(sdk, "allowPrerelease", out var pre)
                && pre.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                allowPrerelease = pre.GetBoolean();
            }

            var paths = new List<string>();
            if (TryGetProperty(sdk, "paths", out var pathsElement) && pathsElement.ValueKind == JsonValueKind.Array)
            {
                paths.AddRange(pathsElement.EnumerateArray()
                    .Where(p => p.ValueKind == JsonValueKind.String)
                    .Select(p => p.GetString()!)
                    .Where(p => p.Length > 0));
            }

            return new GlobalJsonFile(filePath, versionText, version, GetString(sdk, "rollForward"), allowPrerelease,
                paths, GetString(sdk, "errorMessage"), testRunner, error);
        }
    }

    private static GlobalJsonFile Empty(string filePath, string? error) =>
        new(filePath, null, null, null, null, [], null, null, error);

    // The SDK reads property names case-insensitively.
    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var property in obj.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetObject(JsonElement obj, string name, out JsonElement value) =>
        TryGetProperty(obj, name, out value) && value.ValueKind == JsonValueKind.Object;

    private static string? GetString(JsonElement obj, string name) =>
        TryGetProperty(obj, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
