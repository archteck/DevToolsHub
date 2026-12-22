using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;

namespace DevToolsHub.HttpFile.Core.Services.OpenApi;

/// <summary>
/// A schema as a client sees it: references followed, <c>allOf</c> joined, and the ways to say "or null" (3.0's
/// <c>nullable</c>, 3.1's type list, a <c>oneOf</c> with null) made the same. Two descriptions that say the same thing in
/// different ways, or in different OpenAPI versions, then compare as equal.
/// </summary>
internal sealed class OpenApiShape
{
    private const int MaxReferences = 20;

    /// <summary>The name under components/schemas, which generators use for the class. Null when written in place.</summary>
    public string? Name { get; private set; }

    /// <summary>True when a reference leads nowhere (another file, or a name that isn't there).</summary>
    public bool IsUnresolved { get; private set; }

    /// <summary>Without null; 0 means anything.</summary>
    public JsonSchemaType Type { get; private set; }

    public bool IsNullable { get; private set; }

    public string? Format { get; private set; }

    /// <summary>The allowed values as JSON, or null when any value goes.</summary>
    public IReadOnlyList<string>? Values { get; private set; }

    public Dictionary<string, IOpenApiSchema> Properties { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Required { get; } = new(StringComparer.Ordinal);

    public IOpenApiSchema? Items { get; private set; }

    /// <summary>The schema of the values of a dictionary.</summary>
    public IOpenApiSchema? MapValues { get; private set; }

    public bool AllowsOtherProperties { get; private set; } = true;

    /// <summary>The choices of a oneOf or anyOf.</summary>
    public IReadOnlyList<IOpenApiSchema> Choices { get; private set; } = [];

    public OpenApiDiscriminator? Discriminator { get; private set; }

    /// <summary>The schemas that make it up: the schema itself, and the parts of its allOf.</summary>
    public List<IOpenApiSchema> Parts { get; } = [];

    public bool IsNamedInCode => Values is not null || Properties.Count > 0 || Type == JsonSchemaType.Object;

    /// <summary>Every type it can have when they are all plain values without a name (text, numbers, true or false); otherwise 0.</summary>
    public JsonSchemaType PlainTypes()
    {
        if (Choices.Count > 0)
        {
            var types = Choices.Select(c => Read(c)).Select(c => c.Choices.Count == 0 ? c.PlainTypes() : 0).ToList();
            return types.Contains(0) ? 0 : types.Aggregate((x, y) => x | y);
        }

        const JsonSchemaType Plain = JsonSchemaType.String | JsonSchemaType.Integer | JsonSchemaType.Number | JsonSchemaType.Boolean;
        return Name is null && Values is null && (Type & ~Plain) == 0 ? Type : 0;
    }

    public static OpenApiShape Read(IOpenApiSchema? schema)
    {
        var shape = new OpenApiShape();
        for (var i = 0; i < MaxReferences && schema is not null; i++)
        {
            if (schema is OpenApiSchemaReference reference)
            {
                shape.Name ??= reference.Reference.Id;
                if (reference.Target is null)
                {
                    shape.IsUnresolved = true;
                    return shape;
                }

                schema = reference.Target;
                continue;
            }

            shape.IsNullable |= schema.Type is { } type && type != JsonSchemaType.Null && type.HasFlag(JsonSchemaType.Null);
            var bare = schema.Properties is not { Count: > 0 } && schema.Required is not { Count: > 0 } && schema.Enum is not { Count: > 0 } && schema.AdditionalProperties is null;
            if (bare && schema.AllOf is { Count: 1 } && schema.OneOf is not { Count: > 0 } && schema.AnyOf is not { Count: > 0 })
            {
                schema = schema.AllOf[0];
                continue;
            }

            var choices = ((IOpenApiSchema[])[.. schema.OneOf ?? [], .. schema.AnyOf ?? []]).ToList();
            if (choices.RemoveAll(c => c is not OpenApiSchemaReference && c.Type == JsonSchemaType.Null) > 0)
            {
                shape.IsNullable = true;
            }

            if (bare && choices.Count == 1 && schema.AllOf is not { Count: > 0 })
            {
                schema = choices[0];
                continue;
            }

            shape.Choices = choices;
            shape.Join(schema, []);
            break;
        }

        if (shape.Type == 0)
        {
            shape.Type = shape.Properties.Count > 0 || shape.MapValues is not null ? JsonSchemaType.Object
                : shape.Items is not null ? JsonSchemaType.Array
                : shape.Values is { Count: > 0 } values && values.All(v => v.StartsWith('"')) ? JsonSchemaType.String
                : 0;
        }

        return shape;
    }

    private void Join(IOpenApiSchema schema, HashSet<IOpenApiSchema> seen)
    {
        for (var i = 0; i < MaxReferences && schema is OpenApiSchemaReference reference; i++)
        {
            if (reference.Target is null)
            {
                IsUnresolved = true;
                return;
            }

            schema = reference.Target;
        }

        if (schema is OpenApiSchemaReference || !seen.Add(schema))
        {
            return;
        }

        foreach (var part in schema.AllOf ?? [])
        {
            Join(part, seen);
        }

        Parts.Add(schema);
        foreach (var (name, property) in schema.Properties ?? new Dictionary<string, IOpenApiSchema>())
        {
            Properties[name] = property;
        }

        Required.UnionWith(schema.Required ?? new HashSet<string>());
        var type = (schema.Type ?? 0) & ~JsonSchemaType.Null;
        Type = type == 0 ? Type : type;
        Format = schema.Format ?? Format;
        Items = schema.Items ?? Items;
        MapValues = schema.AdditionalProperties ?? MapValues;
        AllowsOtherProperties &= schema.AdditionalPropertiesAllowed;
        Discriminator = schema.Discriminator ?? Discriminator;
        if (schema.Enum is { Count: > 0 } values)
        {
            // A null in the list says "or null", as nullable does.
            var some = values.Where(v => v is not null && !v.IsJsonNullSentinel()).ToList();
            IsNullable |= some.Count < values.Count && schema.Type is null;
            // The YAML reader gives an empty text for a null in the list.
            Values = [.. some.Select(Json).Where(v => !(IsNullable && v == "\"\"")).Distinct(StringComparer.Ordinal)];
        }
        else if (schema.Const is { } one)
        {
            Values = [JsonSerializer.Serialize(one)];
        }
    }

    public static string Json(JsonNode? node) => node is null || node.IsJsonNullSentinel() ? "null" : node.ToJsonString();

    /// <summary>The type in a few words: "string (uuid)", "array of Book", "Book".</summary>
    public string Describe() => Describe(3);

    private string Describe(int depth)
    {
        var text = Name is not null && (IsNamedInCode || IsUnresolved || Choices.Count > 0) ? Name
            : Choices.Count > 0 && depth > 0 ? string.Join(" or ", Choices.Select(c => Read(c).Describe(depth - 1)))
            : Type == JsonSchemaType.Array && depth > 0 ? "array of " + Read(Items).Describe(depth - 1)
            : MapValues is not null && Properties.Count == 0 && depth > 0 ? "dictionary of " + Read(MapValues).Describe(depth - 1)
            : TypeText(Type) + (Format is { Length: > 0 } format ? $" ({format})" : string.Empty);
        return IsNullable ? text + " or null" : text;
    }

    private static string TypeText(JsonSchemaType type) => type == 0
        ? "anything"
        : string.Join(" or ", Enum.GetValues<JsonSchemaType>().Where(t => type.HasFlag(t)).Select(t => t.ToString().ToLower(CultureInfo.InvariantCulture)));
}
