using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

public sealed record JsonToCSharpOptions(
    string RootName = "Root",
    string? Namespace = null,
    bool Records = false,
    bool JsonPropertyNames = true,
    bool NullableReferences = true);

/// <summary>Writes C# classes (or records) that System.Text.Json can read the JSON into.</summary>
public static class JsonToCSharp
{
    private static readonly JsonDocumentOptions s_read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static TextResult Generate(string json, JsonToCSharpOptions? options = null)
    {
        options ??= new JsonToCSharpOptions();
        if (string.IsNullOrWhiteSpace(json))
        {
            return new(string.Empty);
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json, documentOptions: s_read);
        }
        catch (JsonException ex)
        {
            return TextResult.Fail(ex.Message);
        }

        var builder = new Builder(options);
        var rootName = Pascal(options.RootName.Length > 0 ? options.RootName : "Root");
        var rootType = builder.TypeOf([node], rootName);
        if (builder.Classes.Count == 0)
        {
            return TextResult.Fail($"The JSON is a single {rootType} value: there is no object to make a class from.");
        }

        return new(builder.Write());
    }

    internal static string Pascal(string name)
    {
        var sb = new StringBuilder(name.Length);
        var upper = true;
        foreach (var c in name)
        {
            if (!char.IsLetterOrDigit(c))
            {
                upper = true;
                continue;
            }

            sb.Append(upper ? char.ToUpperInvariant(c) : c);
            upper = false;
        }

        if (sb.Length == 0)
        {
            return "Value";
        }

        if (char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    private static string Singular(string name) => name switch
    {
        _ when name.EndsWith("ies", StringComparison.Ordinal) && name.Length > 3 => name[..^3] + "y",
        _ when name.EndsWith("sses", StringComparison.Ordinal) => name[..^2],
        _ when name.EndsWith('s') && !name.EndsWith("ss", StringComparison.Ordinal) && name.Length > 1 => name[..^1],
        _ => name + "Item",
    };

    private sealed class ClassDef(string name)
    {
        public string Name { get; } = name;

        /// <summary>Property JSON name → (C# name, type, seen in how many objects, nullable).</summary>
        public List<PropertyDef> Properties { get; } = [];

        public int Objects { get; set; }
    }

    private sealed class PropertyDef(string jsonName, string name)
    {
        public string JsonName { get; } = jsonName;

        public string Name { get; } = name;

        public string Type { get; set; } = "object";

        public bool Nullable { get; set; }
    }

    private sealed class Builder(JsonToCSharpOptions options)
    {
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);

        public List<ClassDef> Classes { get; } = [];

        /// <summary>The C# type for all the values seen at one place in the JSON.</summary>
        public string TypeOf(List<JsonNode?> values, string suggestedName)
        {
            var present = values.Where(v => v is not null).ToList();
            var nullable = present.Count < values.Count;
            if (present.Count == 0)
            {
                return "object?";
            }

            var kinds = present.Select(v => v!.GetValueKind()).Distinct().ToList();
            string type;
            if (kinds.All(k => k == JsonValueKind.Object))
            {
                type = ClassFor(present.Cast<JsonObject>().ToList(), suggestedName);
            }
            else if (kinds.All(k => k == JsonValueKind.Array))
            {
                var items = present.SelectMany(a => a!.AsArray()).ToList();
                var item = items.Count == 0 ? "object" : TypeOf(items, Singular(suggestedName));
                type = $"List<{item}>";
            }
            else if (kinds.All(k => k is JsonValueKind.True or JsonValueKind.False))
            {
                type = "bool";
            }
            else if (kinds.All(k => k == JsonValueKind.Number))
            {
                type = NumberType(present);
            }
            else if (kinds.All(k => k == JsonValueKind.String))
            {
                type = StringType(present);
            }
            else
            {
                type = "JsonElement";
            }

            return nullable && !type.EndsWith('?') ? type + "?" : type;
        }

        private static string NumberType(List<JsonNode?> values)
        {
            var integral = values.All(v => v!.AsValue().TryGetValue<long>(out _));
            if (!integral)
            {
                return "double";
            }

            return values.All(v => v!.AsValue().TryGetValue<int>(out _)) ? "int" : "long";
        }

        private static string StringType(List<JsonNode?> values)
        {
            var texts = values.Select(v => v!.GetValue<string>()).ToList();
            if (texts.All(t => Guid.TryParseExact(t, "D", out _)))
            {
                return "Guid";
            }

            if (texts.All(t => t.Length >= 10 && t[4] == '-' && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            {
                return texts.All(t => t.Length == 10) ? "DateOnly" : "DateTimeOffset";
            }

            return "string";
        }

        private string ClassFor(List<JsonObject> objects, string suggestedName)
        {
            var name = Unique(Pascal(suggestedName));
            var def = new ClassDef(name) { Objects = objects.Count };
            Classes.Add(def);
            var keys = objects.SelectMany(o => o.Select(p => p.Key)).Distinct(StringComparer.Ordinal).ToList();
            var propertyNames = new HashSet<string>(StringComparer.Ordinal) { name };
            foreach (var key in keys)
            {
                var values = objects.Select(o => o.TryGetPropertyValue(key, out var v) ? v : null).ToList();
                var missing = objects.Count(o => !o.ContainsKey(key));
                var propertyName = Pascal(key);
                while (!propertyNames.Add(propertyName))
                {
                    propertyName += "_";
                }

                var property = new PropertyDef(key, propertyName) { Type = TypeOf(values, propertyName) };
                if (missing > 0 && !property.Type.EndsWith('?'))
                {
                    property.Type += "?";
                }

                def.Properties.Add(property);
            }

            return name;
        }

        private string Unique(string name)
        {
            var candidate = name;
            for (var i = 2; !_names.Add(candidate); i++)
            {
                candidate = name + i.ToString(CultureInfo.InvariantCulture);
            }

            return candidate;
        }

        public string Write()
        {
            var sb = new StringBuilder();
            var usesAttributes = options.JsonPropertyNames && Classes.Any(c => c.Properties.Any(p => p.JsonName != p.Name));
            var usesJsonElement = Classes.Any(c => c.Properties.Any(p => p.Type.Contains("JsonElement", StringComparison.Ordinal)));
            if (usesAttributes || usesJsonElement)
            {
                sb.AppendLine(usesAttributes ? "using System.Text.Json.Serialization;" : "using System.Text.Json;");
                if (usesAttributes && usesJsonElement)
                {
                    sb.Insert(0, "using System.Text.Json;" + Environment.NewLine);
                }

                sb.AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(options.Namespace))
            {
                sb.Append("namespace ").Append(options.Namespace.Trim()).AppendLine(";").AppendLine();
            }

            for (var c = 0; c < Classes.Count; c++)
            {
                var def = Classes[c];
                if (c > 0)
                {
                    sb.AppendLine();
                }

                sb.Append("public ").Append(options.Records ? "sealed record " : "sealed class ").AppendLine(def.Name).AppendLine("{");
                for (var i = 0; i < def.Properties.Count; i++)
                {
                    var p = def.Properties[i];
                    if (i > 0)
                    {
                        sb.AppendLine();
                    }

                    if (options.JsonPropertyNames && p.JsonName != p.Name)
                    {
                        sb.Append("    [JsonPropertyName(\"").Append(p.JsonName.Replace("\"", "\\\"", StringComparison.Ordinal)).AppendLine("\")]");
                    }

                    var type = p.Type;
                    var init = string.Empty;
                    if (options.NullableReferences && !type.EndsWith('?') && IsReference(type))
                    {
                        init = type.StartsWith("List<", StringComparison.Ordinal) ? " = [];" : type == "string" ? " = string.Empty;" : " = new();";
                    }

                    if (!options.NullableReferences)
                    {
                        type = IsReference(type.TrimEnd('?')) ? type.TrimEnd('?') : type;
                    }

                    sb.Append("    public ").Append(type).Append(' ').Append(p.Name)
                        .Append(options.Records ? " { get; init; }" : " { get; set; }").AppendLine(init);
                }

                sb.AppendLine("}");
            }

            return sb.ToString();
        }

        private bool IsReference(string type) =>
            type is "string" or "object" || type.StartsWith("List<", StringComparison.Ordinal) || Classes.Any(c => c.Name == type);
    }
}
