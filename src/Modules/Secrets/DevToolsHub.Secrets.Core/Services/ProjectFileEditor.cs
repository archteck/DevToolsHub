using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Secrets.Core.Services;

/// <summary>
/// Adds a UserSecretsId to a project file, like <c>dotnet user-secrets init</c>: into the first PropertyGroup
/// without a condition, keeping the file's formatting, encoding and line endings.
/// </summary>
public static class ProjectFileEditor
{
    public static string AddUserSecretsId(string projectPath, string? id = null)
    {
        id ??= Guid.NewGuid().ToString();
        if (!UserSecretsPaths.IsValidId(id))
        {
            throw new ArgumentException($"'{id}' is not a valid UserSecretsId.", nameof(id));
        }

        var bytes = File.ReadAllBytes(projectPath);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        XDocument doc;
        using (var reader = new StringReader(text))
        {
            doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }

        var root = doc.Root ?? throw new InvalidOperationException("The project file has no root element.");
        var ns = root.Name.Namespace;
        if (root.Elements(ns + "PropertyGroup").Elements(ns + ProjectScanner.PropertyName).Any(e => e.Value.Trim().Length > 0))
        {
            throw new InvalidOperationException("The project already has a UserSecretsId.");
        }

        var element = new XElement(ns + ProjectScanner.PropertyName, id);
        var group = root.Elements(ns + "PropertyGroup").FirstOrDefault(g => g.Attribute("Condition") is null);
        if (group is not null)
        {
            var last = group.Elements().LastOrDefault();
            if (last is not null)
            {
                var indent = last.PreviousNode is XText ws && string.IsNullOrWhiteSpace(ws.Value)
                    ? ws.Value
                    : "\n    ";
                last.AddAfterSelf(new XText(indent), element);
            }
            else
            {
                var outer = IndentOf(group);
                group.Add(new XText(outer + "  "), element, new XText(outer));
            }
        }
        else
        {
            var childIndent = root.Elements().FirstOrDefault()?.PreviousNode is XText ws && string.IsNullOrWhiteSpace(ws.Value)
                ? ws.Value
                : "\n  ";
            group = new XElement(ns + "PropertyGroup", new XText(childIndent + "  "), element, new XText(childIndent));
            root.AddFirst(new XText(childIndent), group);
        }

        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = doc.Declaration is null,
            Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.None,
            Indent = false,
        };
        // The XML reader turns CRLF into LF, so the file's line endings are put back when writing.
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            doc.Save(writer);
        }

        var output = new UTF8Encoding(false).GetString(stream.ToArray());
        if (newLine == "\r\n")
        {
            output = output.Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        var body = Encoding.UTF8.GetBytes(output);
        File.WriteAllBytes(projectPath, hasBom ? [.. Encoding.UTF8.Preamble, .. body] : body);

        return id;
    }

    private static string IndentOf(XElement element) =>
        element.PreviousNode is XText ws && string.IsNullOrWhiteSpace(ws.Value) ? ws.Value : "\n  ";
}
