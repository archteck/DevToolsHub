using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DevToolsHub.Toolbox.Core;

/// <summary>Formats, minifies and checks JSON. Comments and trailing commas are accepted when reading.</summary>
public static class JsonTool
{
    private static readonly JsonDocumentOptions s_read = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static TextResult Format(string text, int indent = 2, bool sortKeys = false) => Write(text, indent, sortKeys);

    public static TextResult Minify(string text, bool sortKeys = false) => Write(text, 0, sortKeys);

    private static TextResult Write(string text, int indent, bool sortKeys)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new(string.Empty);
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text, documentOptions: s_read);
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is { } line
                ? $"Line {line + 1}, column {(ex.BytePositionInLine ?? 0) + 1}: "
                : string.Empty;
            var message = ex.Message;
            var cut = message.IndexOf(" LineNumber:", StringComparison.Ordinal);
            return TextResult.Fail(where + (cut > 0 ? message[..cut] : message));
        }

        if (sortKeys && node is not null)
        {
            node = Sort(node);
        }

        var options = new JsonWriterOptions
        {
            Indented = indent > 0,
            IndentSize = Math.Clamp(indent, 1, 8),
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, options))
        {
            if (node is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                node.WriteTo(writer);
            }
        }

        return new(Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sort(p.Value?.DeepClone())))),
        JsonArray array => new JsonArray([.. array.Select(item => Sort(item?.DeepClone()))]),
        _ => node?.DeepClone(),
    };
}
