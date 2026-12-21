using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

/// <summary>One configuration value with its full key in .NET form (Section:Sub:Key, arrays as Section:0).</summary>
public sealed record SettingEntry(string Key, string Value);

public sealed record FlattenResult(IReadOnlyList<SettingEntry> Entries, string? Error, int Overridden = 0)
{
    public bool Success => Error is null;
}

public enum SettingsKeyStyle
{
    /// <summary>Section:Key, as .NET configuration and the Azure portal show it.</summary>
    Colon,

    /// <summary>Section__Key, for environment variables (Linux App Service, containers, pipelines).</summary>
    DoubleUnderscore,

    /// <summary>Section.Key, as Azure Pipelines JSON variable substitution (File Transform) and variable groups use.</summary>
    Dot,
}

public enum SettingsOutputFormat
{
    /// <summary>Key=value, one per line.</summary>
    KeyValue,

    /// <summary>The JSON of Azure App Service "Advanced edit": [{ "name", "value", "slotSetting" }].</summary>
    AzureAppService,

    /// <summary>A .env file: KEY="value".</summary>
    DotEnv,

    /// <summary>One JSON object with the flat keys, e.g. for local.settings.json "Values".</summary>
    FlatJson,

    /// <summary>Lines for a YAML pipeline or docker-compose environment: - name: value.</summary>
    Yaml,
}

/// <summary>
/// Turns appsettings.json into the flat keys .NET configuration uses (and back), the way
/// Microsoft.Extensions.Configuration.Json reads it: nested objects joined with ':', arrays by index.
/// </summary>
public static class SettingsFlattener
{
    private static readonly JsonDocumentOptions s_read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static readonly JsonSerializerOptions s_write = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Flattens one file.</summary>
    public static FlattenResult Flatten(string json) => Merge([json]);

    /// <summary>
    /// Flattens the files in order, each one on top of the previous ones (appsettings.json, then
    /// appsettings.Production.json...). Keys are compared ignoring case, like .NET configuration.
    /// </summary>
    public static FlattenResult Merge(IReadOnlyList<string> files)
    {
        var values = new Dictionary<string, SettingEntry>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var overridden = 0;
        for (var i = 0; i < files.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(files[i]))
            {
                continue;
            }

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(files[i], documentOptions: s_read);
            }
            catch (JsonException ex)
            {
                var where = files.Count > 1 ? (i == 0 ? "Base file: " : "Override file: ") : string.Empty;
                var line = ex.LineNumber is { } l ? $"line {l + 1}: " : string.Empty;
                var message = ex.Message;
                var cut = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
                return new([], where + line + (cut > 0 ? message[..cut] : message));
            }

            if (root is not JsonObject obj)
            {
                return new([], "An appsettings file must be a JSON object { ... }.");
            }

            var entries = new List<SettingEntry>();
            Visit(obj, null, entries);
            foreach (var entry in entries)
            {
                if (values.TryGetValue(entry.Key, out var previous))
                {
                    if (previous.Value != entry.Value)
                    {
                        overridden++;
                    }
                }
                else
                {
                    order.Add(entry.Key);
                }

                values[entry.Key] = values.TryGetValue(entry.Key, out var old) ? entry with { Key = old.Key } : entry;
            }
        }

        return new([.. order.Select(k => values[k])], null, overridden);
    }

    private static void Visit(JsonNode? node, string? prefix, List<SettingEntry> entries)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj.Count == 0 && prefix is not null)
                {
                    entries.Add(new SettingEntry(prefix, string.Empty));
                }

                foreach (var (name, value) in obj)
                {
                    Visit(value, prefix is null ? name : prefix + ":" + name, entries);
                }

                break;
            case JsonArray array:
                if (array.Count == 0 && prefix is not null)
                {
                    entries.Add(new SettingEntry(prefix, string.Empty));
                }

                for (var i = 0; i < array.Count; i++)
                {
                    Visit(array[i], prefix + ":" + i.ToString(CultureInfo.InvariantCulture), entries);
                }

                break;
            case JsonValue value when prefix is not null:
                entries.Add(new SettingEntry(prefix, value.GetValueKind() switch
                {
                    JsonValueKind.String => value.GetValue<string>(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => value.ToJsonString(),
                }));
                break;
            case null when prefix is not null:
                entries.Add(new SettingEntry(prefix, string.Empty));
                break;
        }
    }

    public static string KeyFor(string key, SettingsKeyStyle style) => style switch
    {
        SettingsKeyStyle.DoubleUnderscore => key.Replace(":", "__", StringComparison.Ordinal),
        SettingsKeyStyle.Dot => key.Replace(":", ".", StringComparison.Ordinal),
        _ => key,
    };

    /// <summary>
    /// True when a part of the key has a dot of its own ("Logging:LogLevel:Microsoft.AspNetCore"):
    /// with <see cref="SettingsKeyStyle.Dot"/> the key can't be told apart from a deeper one.
    /// </summary>
    public static bool HasDotInName(string key) => key.Contains('.', StringComparison.Ordinal);

    /// <summary>The entries whose key contains the filter (any case; ':', '__' and '.' are the same).</summary>
    public static IReadOnlyList<SettingEntry> Filter(IReadOnlyList<SettingEntry> entries, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return entries;
        }

        var f = filter.Trim().Replace("__", ":", StringComparison.Ordinal);
        return [.. entries.Where(e => e.Key.Contains(f, StringComparison.OrdinalIgnoreCase)
            || e.Key.Replace(':', '.').Contains(f, StringComparison.OrdinalIgnoreCase))];
    }

    public static string Format(IReadOnlyList<SettingEntry> entries, SettingsKeyStyle style, SettingsOutputFormat format, bool slotSetting = false)
    {
        var sb = new StringBuilder();
        switch (format)
        {
            case SettingsOutputFormat.AzureAppService:
                var array = new JsonArray();
                foreach (var e in entries)
                {
                    array.Add(new JsonObject
                    {
                        ["name"] = KeyFor(e.Key, style),
                        ["value"] = e.Value,
                        ["slotSetting"] = slotSetting,
                    });
                }

                return array.ToJsonString(s_write);
            case SettingsOutputFormat.FlatJson:
                var obj = new JsonObject();
                foreach (var e in entries)
                {
                    obj[KeyFor(e.Key, style)] = e.Value;
                }

                return obj.ToJsonString(s_write);
            case SettingsOutputFormat.DotEnv:
                foreach (var e in entries)
                {
                    sb.Append(KeyFor(e.Key, SettingsKeyStyle.DoubleUnderscore)).Append("=\"")
                        .Append(e.Value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
                            .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal))
                        .AppendLine("\"");
                }

                break;
            case SettingsOutputFormat.Yaml:
                foreach (var e in entries)
                {
                    sb.Append("- name: ").AppendLine(KeyFor(e.Key, style))
                        .Append("  value: ").AppendLine(JsonSerializer.Serialize(e.Value, s_write));
                }

                break;
            default:
                foreach (var e in entries)
                {
                    sb.Append(KeyFor(e.Key, style)).Append('=').AppendLine(e.Value);
                }

                break;
        }

        return sb.ToString();
    }

    /// <summary>
    /// The other way: flat keys back to appsettings.json. Reads key=value lines (also KEY: value and
    /// export KEY=value), the Azure App Service JSON or a flat JSON object. ':' and '__' both split keys;
    /// a level whose keys are 0, 1, 2... becomes an array.
    /// </summary>
    public static TextResult Unflatten(string text, bool typedValues = true)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new(string.Empty);
        }

        var pairs = ReadPairs(text, out var error);
        if (error is not null)
        {
            return TextResult.Fail(error);
        }

        var root = new JsonObject();
        foreach (var (key, value) in pairs)
        {
            var parts = key.Replace("__", ":", StringComparison.Ordinal).Split(':', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            var current = root;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                var existing = FindKey(current, parts[i]);
                if (existing is null || current[existing] is not JsonObject child)
                {
                    child = [];
                    current[existing ?? parts[i]] = child;
                }

                current = child;
            }

            current[FindKey(current, parts[^1]) ?? parts[^1]] = typedValues ? Typed(value) : JsonValue.Create(value);
        }

        return new(ToArrays(root)!.ToJsonString(s_write));
    }

    private static string? FindKey(JsonObject obj, string name) =>
        obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    private static JsonValue Typed(string value)
    {
        if (value is "true" or "True" or "false" or "False")
        {
            return JsonValue.Create(bool.Parse(value));
        }

        if (value.Length > 0 && value.Length < 16 && (value[0] != '0' || value == "0" || value.StartsWith("0.", StringComparison.Ordinal))
            && decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            return JsonValue.Create(number);
        }

        return JsonValue.Create(value);
    }

    private static JsonNode? ToArrays(JsonNode? node)
    {
        if (node is not JsonObject obj)
        {
            return node;
        }

        var keys = obj.Select(p => p.Key).ToList();
        foreach (var key in keys)
        {
            var child = obj[key];
            obj.Remove(key);
            obj[key] = ToArrays(child);
        }

        var isArray = keys.Count > 0 && keys.All(k => int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            && keys.Select(k => int.Parse(k, CultureInfo.InvariantCulture)).Order().SequenceEqual(Enumerable.Range(0, keys.Count));
        if (!isArray)
        {
            return obj;
        }

        var array = new JsonArray();
        foreach (var key in keys.OrderBy(k => int.Parse(k, CultureInfo.InvariantCulture)))
        {
            var child = obj[key];
            obj.Remove(key);
            array.Add(child);
        }

        return array;
    }

    internal static List<(string Key, string Value)> ReadPairs(string text, out string? error)
    {
        error = null;
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith('[') || trimmed.StartsWith('{'))
        {
            try
            {
                var node = JsonNode.Parse(text, documentOptions: s_read);
                if (node is JsonArray array)
                {
                    return [.. array.OfType<JsonObject>()
                        .Where(o => o["name"] is not null)
                        .Select(o => (o["name"]!.ToString(), o["value"] is JsonValue v ? ValueText(v) : string.Empty))];
                }

                if (node is JsonObject obj)
                {
                    return [.. obj.Select(p => (p.Key, p.Value is JsonValue v ? ValueText(v) : p.Value?.ToJsonString() ?? string.Empty))];
                }
            }
            catch (JsonException ex)
            {
                error = "Not valid JSON: " + ex.Message;
                return [];
            }
        }

        var pairs = new List<(string, string)>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line[7..].TrimStart();
            }

            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                error = $"Can't read \"{(line.Length > 40 ? line[..40] + "..." : line)}\": use key=value, one per line.";
                return [];
            }

            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
            }

            pairs.Add((line[..eq].Trim(), value));
        }

        return pairs;
    }

    private static string ValueText(JsonValue value) =>
        value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
}
