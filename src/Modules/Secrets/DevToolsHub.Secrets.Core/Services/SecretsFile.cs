using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using DevToolsHub.Secrets.Core.Models;

namespace DevToolsHub.Secrets.Core.Services;

/// <summary>Thrown when secrets.json changed on disk after it was loaded.</summary>
public sealed class SecretsChangedOnDiskException(string path)
    : IOException($"{path} changed on disk since it was loaded. Reload it before saving.");

/// <summary>
/// Reads and writes secrets.json the way <c>dotnet user-secrets</c> does: nested sections become
/// "Section:Key" names, every value is a string, and saving writes one flat JSON object.
/// </summary>
public static class SecretsFile
{
    private static readonly JsonDocumentOptions s_readOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonWriterOptions s_writeOptions = new()
    {
        Indented = true,
        // Keep secrets readable in the file (connection strings use '+', '&', '<' and the like).
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static SecretsDocument Load(string path)
    {
        if (!File.Exists(path))
        {
            return new SecretsDocument(path, false, [], null, []);
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SecretsDocument(path, true, [], null, [], $"Couldn't read the file: {ex.Message}");
        }

        var hash = Hash(bytes);
        var warnings = new List<string>();
        var span = bytes.AsSpan();
        if (span.StartsWith(Encoding.UTF8.Preamble))
        {
            span = span[Encoding.UTF8.Preamble.Length..];
        }

        if (span.IsEmpty || span.ToArray().All(b => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
        {
            return new SecretsDocument(path, true, [], hash, warnings);
        }

        try
        {
            using var doc = JsonDocument.Parse(span.ToArray(), s_readOptions);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new SecretsDocument(path, true, [], hash, [], "The file must hold a JSON object.");
            }

            var entries = new List<KeyValuePair<string, string>>();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Flatten(doc.RootElement, null, entries, index, warnings);
            return new SecretsDocument(path, true, entries, hash, warnings);
        }
        catch (JsonException ex)
        {
            return new SecretsDocument(path, true, [], hash, [], $"The file isn't valid JSON: {ex.Message}");
        }
    }

    private static void Flatten(JsonElement element, string? prefix, List<KeyValuePair<string, string>> entries,
        Dictionary<string, int> index, List<string> warnings)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var any = false;
                foreach (var property in element.EnumerateObject())
                {
                    any = true;
                    Flatten(property.Value, prefix is null ? property.Name : $"{prefix}:{property.Name}", entries, index, warnings);
                }

                if (!any && prefix is not null)
                {
                    warnings.Add($"\"{prefix}\" is an empty section; it is dropped when you save.");
                }

                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten(item, $"{prefix}:{i}", entries, index, warnings);
                    i++;
                }

                if (i == 0)
                {
                    warnings.Add($"\"{prefix}\" is an empty array; it is dropped when you save.");
                }
                else
                {
                    warnings.Add($"\"{prefix}\" is an array; it is saved as {prefix}:0, {prefix}:1, … like dotnet user-secrets does.");
                }

                break;
            default:
                var key = prefix ?? string.Empty;
                var value = element.ValueKind switch
                {
                    JsonValueKind.String => element.GetString() ?? string.Empty,
                    JsonValueKind.Null => string.Empty,
                    _ => element.GetRawText(),
                };
                if (index.TryGetValue(key, out var at))
                {
                    // Configuration keys are case-insensitive and the last one wins.
                    warnings.Add($"\"{key}\" appears more than once; the last value is kept.");
                    entries[at] = new KeyValuePair<string, string>(entries[at].Key, value);
                }
                else
                {
                    index[key] = entries.Count;
                    entries.Add(new KeyValuePair<string, string>(key, value));
                }

                break;
        }
    }

    /// <summary>
    /// Writes the entries as one flat JSON object. With <paramref name="expectedHash"/>, refuses to overwrite a
    /// file that changed since it was loaded (null means the file must not exist yet).
    /// </summary>
    public static string Save(string path, IEnumerable<KeyValuePair<string, string>> entries, string? expectedHash,
        bool checkConflicts = true)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = entries.ToList();
        var problem = Validate(list.Select(e => e.Key));
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }

        if (checkConflicts)
        {
            var current = File.Exists(path) ? Hash(File.ReadAllBytes(path)) : null;
            if (!string.Equals(current, expectedHash, StringComparison.Ordinal))
            {
                throw new SecretsChangedOnDiskException(path);
            }
        }

        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            using (var writer = new Utf8JsonWriter(stream, s_writeOptions))
            {
                writer.WriteStartObject();
                foreach (var (key, value) in list)
                {
                    writer.WriteString(key, value);
                }

                writer.WriteEndObject();
            }

            stream.Write("\n"u8);
            bytes = stream.ToArray();
        }

        var folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        // Write next to the file and swap it in, so a crash never leaves half a secrets.json.
        var temp = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var file = new FileStream(temp, options))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
        return Hash(bytes);
    }

    /// <summary>Null when the keys can be saved, otherwise why not.</summary>
    public static string? Validate(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return "A secret has no name.";
            }

            if (key.Trim() != key)
            {
                return $"\"{key}\" starts or ends with a space.";
            }

            if (key.StartsWith(':') || key.EndsWith(':') || key.Contains("::", StringComparison.Ordinal))
            {
                return $"\"{key}\" has an empty section name.";
            }

            if (!seen.Add(key))
            {
                return $"\"{key}\" is there twice (names ignore case).";
            }
        }

        return null;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
