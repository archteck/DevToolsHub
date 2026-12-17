using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace DevToolsHub.Toolbox.Core;

public sealed record XPathHit(string Kind, string Text);

public sealed record XPathResult(IReadOnlyList<XPathHit> Hits, string? Scalar, string? Error, IReadOnlyList<string> Prefixes);

/// <summary>Formats or minifies XML (csproj, web.config, SOAP...) and runs XPath queries on it.</summary>
public static class XmlTools
{
    public static TextResult Format(string xml, int indent = 2, bool attributesOnNewLines = false)
    {
        if (!TryLoad(xml, out var doc, out var error))
        {
            return new TextResult(string.Empty, error);
        }

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = new string(' ', indent),
            OmitXmlDeclaration = doc.Declaration is null,
            NewLineOnAttributes = attributesOnNewLines,
            NewLineChars = "\n",
            Encoding = new UTF8Encoding(false),
        };
        return new TextResult(Write(doc, settings), null);
    }

    public static TextResult Minify(string xml)
    {
        if (!TryLoad(xml, out var doc, out var error))
        {
            return new TextResult(string.Empty, error);
        }

        var settings = new XmlWriterSettings { Indent = false, OmitXmlDeclaration = doc.Declaration is null, Encoding = new UTF8Encoding(false) };
        return new TextResult(Write(doc, settings), null);
    }

    /// <summary>
    /// Runs an XPath expression. Namespaces declared in the document are available by their prefixes, and the
    /// default namespace as "x" (or "x1"...), so /x:Project works on an SDK-less csproj.
    /// </summary>
    public static XPathResult Query(string xml, string xpath)
    {
        if (string.IsNullOrWhiteSpace(xpath))
        {
            return new XPathResult([], null, null, []);
        }

        if (!TryLoad(xml, out var doc, out var error))
        {
            return new XPathResult([], null, error, []);
        }

        var resolver = new XmlNamespaceManager(new NameTable());
        var prefixes = new List<string>();
        foreach (var ns in doc.Descendants().Attributes().Where(a => a.IsNamespaceDeclaration).Select(a => (Prefix: a.Name.Namespace == XNamespace.None ? null : a.Name.LocalName, Uri: a.Value)).Distinct())
        {
            var prefix = ns.Prefix;
            if (prefix is null)
            {
                prefix = "x";
                for (var n = 1; resolver.HasNamespace(prefix) && resolver.LookupNamespace(prefix) != ns.Uri; n++)
                {
                    prefix = "x" + n;
                }
            }

            if (!resolver.HasNamespace(prefix))
            {
                resolver.AddNamespace(prefix, ns.Uri);
                prefixes.Add($"{prefix} = {ns.Uri}");
            }
        }

        try
        {
            var value = doc.XPathEvaluate(xpath, resolver);
            switch (value)
            {
                case IEnumerable<object> items:
                    var hits = items.Take(1000).Select(Hit).ToList();
                    return new XPathResult(hits, null, null, prefixes);
                case bool b:
                    return new XPathResult([], b ? "true" : "false", null, prefixes);
                case double d:
                    return new XPathResult([], d.ToString(System.Globalization.CultureInfo.InvariantCulture), null, prefixes);
                default:
                    return new XPathResult([], Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), null, prefixes);
            }
        }
        catch (XPathException ex)
        {
            return new XPathResult([], null, ex.Message, prefixes);
        }
    }

    private static XPathHit Hit(object item) => item switch
    {
        XElement e => new XPathHit("element", e.ToString(SaveOptions.None)),
        XAttribute a => new XPathHit("attribute", $"{a.Name.LocalName}=\"{a.Value}\""),
        XText t => new XPathHit("text", t.Value),
        XComment c => new XPathHit("comment", c.Value),
        _ => new XPathHit("node", item.ToString() ?? string.Empty),
    };

    private static bool TryLoad(string xml, out XDocument doc, out string? error)
    {
        doc = new XDocument();
        error = null;
        if (string.IsNullOrWhiteSpace(xml))
        {
            return false;
        }

        try
        {
            doc = XDocument.Parse(xml, LoadOptions.SetLineInfo);
            return true;
        }
        catch (XmlException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string Write(XDocument doc, XmlWriterSettings settings)
    {
        var sb = new StringBuilder();
        using (var writer = XmlWriter.Create(new StringWriterUtf8(sb), settings))
        {
            doc.Save(writer);
        }

        return sb.ToString();
    }

    /// <summary>Writes encoding="utf-8" in the declaration instead of utf-16.</summary>
    private sealed class StringWriterUtf8(StringBuilder sb) : StringWriter(sb, System.Globalization.CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
