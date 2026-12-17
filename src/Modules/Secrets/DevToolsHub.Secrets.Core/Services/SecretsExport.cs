using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DevToolsHub.Secrets.Core.Services;

/// <summary>Turns secrets into text to paste elsewhere.</summary>
public static class SecretsExport
{
    /// <summary>Nested JSON, as it would sit in appsettings.json.</summary>
    public static string ToNestedJson(IEnumerable<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var root = new Section();
        foreach (var (key, value) in entries)
        {
            var parts = key.Split(':');
            var section = root;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                section = section.Child(parts[i]);
            }

            section.Values[parts[^1]] = value;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
               {
                   Indented = true,
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
               }))
        {
            root.Write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>One NAME=value line per secret, with ':' turned into '__' as .NET reads environment variables.</summary>
    public static string ToEnvironmentVariables(IEnumerable<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var builder = new StringBuilder();
        foreach (var (key, value) in entries)
        {
            builder.Append(key.Replace(":", "__", StringComparison.Ordinal)).Append('=').Append(value).Append('\n');
        }

        return builder.ToString();
    }

    private sealed class Section
    {
        private readonly List<string> _order = [];
        private readonly Dictionary<string, Section> _children = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Section Child(string name)
        {
            if (!_children.TryGetValue(name, out var child))
            {
                child = new Section();
                _children[name] = child;
                _order.Add(name);
            }

            return child;
        }

        public void Write(Utf8JsonWriter writer)
        {
            writer.WriteStartObject();
            foreach (var (key, value) in Values)
            {
                // A key that is both a value and a section ("A" and "A:B") can't be nested: keep the section.
                if (!_children.ContainsKey(key))
                {
                    writer.WriteString(key, value);
                }
            }

            foreach (var name in _order)
            {
                writer.WritePropertyName(name);
                _children[name].Write(writer);
            }

            writer.WriteEndObject();
        }
    }
}
