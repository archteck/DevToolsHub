using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace DevToolsHub.Toolbox.Core;

public sealed record XdtResult(string Text, IReadOnlyList<string> Log, string? Error)
{
    public bool Success => Error is null;
}

/// <summary>
/// Applies a web.config transform (Web.Release.config, the XDT syntax of Visual Studio and Web Deploy) to a
/// web.config: Replace, Insert, InsertIfMissing, InsertBefore, InsertAfter, Remove, RemoveAll, SetAttributes and
/// RemoveAttributes, with the Match, Condition and XPath locators. Written here from the documented syntax.
/// </summary>
public static class XdtTransform
{
    public static readonly XNamespace Xdt = "http://schemas.microsoft.com/XML-Document-Transform";

    public static XdtResult Apply(string source, string transform)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(transform))
        {
            return new XdtResult(string.Empty, [], null);
        }

        XDocument doc;
        XDocument xdt;
        try
        {
            doc = XDocument.Parse(source, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            return new XdtResult(string.Empty, [], "web.config: " + ex.Message);
        }

        try
        {
            xdt = XDocument.Parse(transform, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex)
        {
            return new XdtResult(string.Empty, [], "Transform: " + ex.Message);
        }

        if (doc.Root is null || xdt.Root is null || doc.Root.Name != xdt.Root.Name)
        {
            return new XdtResult(string.Empty, [], $"The transform's root <{xdt.Root?.Name.LocalName}> doesn't match the web.config's <{doc.Root?.Name.LocalName}>.");
        }

        var log = new List<string>();
        try
        {
            if (xdt.Root.Attribute(Xdt + "Transform") is { } rootTransform)
            {
                log.Add($"xdt:Transform=\"{rootTransform.Value}\" on the root element is ignored.");
            }

            foreach (var child in xdt.Root.Elements().ToList())
            {
                Process(child, [doc.Root], log);
            }
        }
        catch (Exception ex) when (ex is XPathException or InvalidOperationException or ArgumentException)
        {
            return new XdtResult(string.Empty, log, ex.Message);
        }

        return new XdtResult(Write(doc), log, null);
    }

    private static void Process(XElement t, List<XElement> parents, List<string> log)
    {
        var path = PathOf(t);
        var candidates = Locate(t, parents, log);
        var transform = t.Attribute(Xdt + "Transform")?.Value.Trim();
        if (string.IsNullOrEmpty(transform))
        {
            if (candidates.Count == 0 && t.Elements().Any(HasXdt))
            {
                log.Add($"{path}: not found in web.config, so the transforms inside it did nothing.");
            }

            foreach (var child in t.Elements().ToList())
            {
                Process(child, candidates, log);
            }

            return;
        }

        var (verb, args) = Split(transform);
        switch (verb)
        {
            case "Replace":
                if (Missing(candidates, path, verb, log))
                {
                    return;
                }

                candidates[0].ReplaceWith(Clean(t));
                log.Add($"{path}: replaced.");
                return;
            case "Remove":
                if (!Missing(candidates, path, verb, log))
                {
                    RemoveWithWhitespace(candidates[0]);
                    log.Add($"{path}: removed.");
                }

                return;
            case "RemoveAll":
                if (!Missing(candidates, path, verb, log))
                {
                    candidates.ToList().ForEach(RemoveWithWhitespace);
                    log.Add($"{path}: removed {candidates.Count}.");
                }

                return;
            case "Insert":
                foreach (var parent in parents)
                {
                    AddChild(parent, Clean(t));
                }

                log.Add($"{path}: inserted{Times(parents.Count)}.");
                return;
            case "InsertIfMissing":
                if (candidates.Count == 0)
                {
                    foreach (var parent in parents)
                    {
                        AddChild(parent, Clean(t));
                    }

                    log.Add($"{path}: inserted (it was missing).");
                }
                else
                {
                    log.Add($"{path}: already there, not inserted.");
                }

                return;
            case "InsertBefore" or "InsertAfter":
                var anchor = (parents.Count > 0 ? parents[0].Document : null)?.XPathSelectElements(args ?? string.Empty).FirstOrDefault();
                if (anchor is null)
                {
                    log.Add($"{path}: {verb}({args}) found nothing to insert next to.");
                    return;
                }

                var indent = IndentOf(anchor);
                if (verb == "InsertBefore")
                {
                    anchor.AddBeforeSelf(Clean(t), new XText(indent ?? string.Empty));
                }
                else
                {
                    anchor.AddAfterSelf(new XText(indent ?? string.Empty), Clean(t));
                }

                log.Add($"{path}: inserted {(verb == "InsertBefore" ? "before" : "after")} {args}.");
                return;
            case "SetAttributes":
                if (!Missing(candidates, path, verb, log))
                {
                    var names = Names(args);
                    foreach (var c in candidates)
                    {
                        foreach (var a in t.Attributes().Where(a => IsPlain(a) && (names.Count == 0 || names.Contains(a.Name.LocalName))))
                        {
                            c.SetAttributeValue(a.Name, a.Value);
                        }
                    }

                    log.Add($"{path}: set {string.Join(", ", t.Attributes().Where(a => IsPlain(a) && (names.Count == 0 || names.Contains(a.Name.LocalName))).Select(a => a.Name.LocalName))}{Times(candidates.Count)}.");
                }

                break;
            case "RemoveAttributes":
                if (!Missing(candidates, path, verb, log))
                {
                    foreach (var c in candidates)
                    {
                        foreach (var name in Names(args))
                        {
                            c.Attribute(name)?.Remove();
                        }
                    }

                    log.Add($"{path}: removed the attributes {args}{Times(candidates.Count)}.");
                }

                break;
            default:
                throw new InvalidOperationException($"{path}: xdt:Transform=\"{transform}\" isn't supported.");
        }

        foreach (var child in t.Elements().ToList())
        {
            Process(child, candidates, log);
        }
    }

    private static List<XElement> Locate(XElement t, List<XElement> parents, List<string> log)
    {
        var locator = t.Attribute(Xdt + "Locator")?.Value.Trim();
        if (string.IsNullOrEmpty(locator))
        {
            return [.. parents.SelectMany(p => p.Elements(t.Name))];
        }

        var (verb, args) = Split(locator);
        switch (verb)
        {
            case "Match":
                var names = Names(args);
                return [.. parents.SelectMany(p => p.Elements(t.Name)).Where(c =>
                    names.All(n => string.Equals((string?)c.Attribute(n), (string?)t.Attribute(n), StringComparison.Ordinal)))];
            case "Condition":
                return [.. parents.SelectMany(p => p.Elements(t.Name)).Where(c => (bool)c.XPathEvaluate($"boolean(self::node()[{args}])"))];
            case "XPath":
                return [.. ((parents.Count > 0 ? parents[0].Document : null) ?? throw new InvalidOperationException("No document."))
                    .XPathSelectElements(args ?? string.Empty)];
            default:
                log.Add($"{PathOf(t)}: xdt:Locator=\"{locator}\" isn't supported; matched by name only.");
                return [.. parents.SelectMany(p => p.Elements(t.Name))];
        }
    }

    private static bool Missing(List<XElement> candidates, string path, string verb, List<string> log)
    {
        if (candidates.Count > 0)
        {
            return false;
        }

        log.Add($"{path}: {verb} found nothing in web.config.");
        return true;
    }

    /// <summary>A copy of a transform element without the xdt attributes, for inserting into the web.config.</summary>
    private static XElement Clean(XElement t)
    {
        var copy = new XElement(t);
        foreach (var e in copy.DescendantsAndSelf())
        {
            e.Attributes().Where(a => a.Name.Namespace == Xdt || (a.IsNamespaceDeclaration && a.Value == Xdt.NamespaceName)).Remove();
        }

        return copy;
    }

    /// <summary>Adds an element as the last child, indented like its siblings so the result stays readable.</summary>
    private static void AddChild(XElement parent, XElement child)
    {
        var sibling = parent.Elements().LastOrDefault();
        var indent = sibling is null ? null : IndentOf(sibling);
        if (indent is null && parent.LastNode is XText { Value: var closing } && string.IsNullOrWhiteSpace(closing))
        {
            indent = closing + "  ";
        }

        if (indent is not null && parent.LastNode is XText { Value: var ws } last && string.IsNullOrWhiteSpace(ws))
        {
            last.AddBeforeSelf(new XText(indent), child);
        }
        else
        {
            parent.Add(child);
        }
    }

    /// <summary>The whitespace (new line and spaces) in front of an element, or null when it shares a line.</summary>
    private static string? IndentOf(XElement e) =>
        e.PreviousNode is XText { Value: var ws } && string.IsNullOrWhiteSpace(ws) && ws.Contains('\n', StringComparison.Ordinal) ? ws : null;

    private static void RemoveWithWhitespace(XElement e)
    {
        if (e.PreviousNode is XText { Value: var ws } text && string.IsNullOrWhiteSpace(ws))
        {
            text.Remove();
        }

        e.Remove();
    }

    private static bool HasXdt(XElement e) => e.DescendantsAndSelf().Any(d => d.Attributes().Any(a => a.Name.Namespace == Xdt));

    private static bool IsPlain(XAttribute a) => a.Name.Namespace != Xdt && !a.IsNamespaceDeclaration;

    private static (string Verb, string? Args) Split(string value)
    {
        var open = value.IndexOf('(', StringComparison.Ordinal);
        return open < 0 || !value.EndsWith(')')
            ? (value, null)
            : (value[..open].Trim(), value[(open + 1)..^1].Trim());
    }

    private static HashSet<string> Names(string? args) =>
        args is null ? [] : [.. args.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static string Times(int count) => count > 1 ? $" ({count} elements)" : string.Empty;

    private static string PathOf(XElement t)
    {
        var parts = t.AncestorsAndSelf().Reverse().Skip(1).Select(e => e.Name.LocalName).ToList();
        var key = t.Attribute("key")?.Value ?? t.Attribute("name")?.Value;
        return string.Join('/', parts) + (key is null ? string.Empty : $"[{key}]");
    }

    private static string Write(XDocument doc)
    {
        var sb = new StringBuilder();
        if (doc.Declaration is { } declaration)
        {
            sb.Append(declaration).Append('\n');
        }

        sb.Append(doc.Root!.ToString(SaveOptions.DisableFormatting));
        return sb.ToString();
    }
}
