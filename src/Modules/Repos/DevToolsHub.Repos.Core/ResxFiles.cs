using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace DevToolsHub.Repos.Core;

/// <summary>A text of a .resx file. Images, files and the layout of a form aren't texts.</summary>
public sealed record ResxText(string Key, string Value, string? Comment, int Line);

/// <param name="Path">Null when the project has the language and these texts have no file for it.</param>
/// <param name="Language">The culture in the file's name, as .NET writes it; null for the default file.</param>
/// <param name="Repeated">Keys that are there more than once: the build keeps the first.</param>
public sealed record ResxFile(string? Path, string? Language, IReadOnlyList<ResxText> Texts, IReadOnlyList<string> Repeated, string? Error = null);

/// <summary>The files with the same texts in several languages: Strings.resx, Strings.pt.resx, Strings.fr.resx.</summary>
/// <param name="DefaultLanguage">The language of the default file, when the project says it.</param>
/// <param name="Files">The default file first, when there is one, then the languages by name.</param>
public sealed record ResxSet(string Folder, string Name, string? DefaultLanguage, IReadOnlyList<ResxFile> Files)
{
    public bool HasDefault => Files.Count > 0 && Files[0].Language is null;

    /// <summary>The path a language of the set has, or would have.</summary>
    public string PathOf(string? language) =>
        Files.FirstOrDefault(f => f.Language == language)?.Path ?? Path.Combine(Folder, language is null ? $"{Name}.resx" : $"{Name}.{language}.resx");
}

/// <param name="Alone">How many files with texts were left out: no language to compare them with.</param>
public sealed record ResxScan(IReadOnlyList<ResxSet> Sets, int Alone);

/// <summary>Finds and reads the .resx files of a folder, and puts the languages of the same texts together.</summary>
public static partial class ResxFiles
{
    private static readonly XmlReaderSettings s_xml = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false };

    public static ResxScan Scan(string root, CancellationToken cancellationToken = default)
    {
        var files = FolderWalker.Files(root, n => n.EndsWith(".resx", StringComparison.OrdinalIgnoreCase), cancellationToken: cancellationToken)
            .Select(p => (Path: p, Name: NameOf(p)))
            .ToList();
        var projects = new Dictionary<string, (string Folder, string? Language)>(StringComparer.Ordinal);
        var sets = new List<(string Project, ResxSet Set)>();
        foreach (var group in files.GroupBy(f => (Folder: Path.GetDirectoryName(f.Path)!, Name: f.Name.Name.ToUpperInvariant())))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!projects.TryGetValue(group.Key.Folder, out var project))
            {
                projects[group.Key.Folder] = project = ProjectOf(group.Key.Folder, root);
            }

            var read = group.Select(f => Read(f.Path, f.Name.Language))
                .OrderBy(f => f.Language is not null).ThenBy(f => f.Language, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(f => f.Language).ToList();
            if (read.Exists(f => f.Texts.Count > 0 || f.Error is not null))
            {
                sets.Add((project.Folder, new ResxSet(group.Key.Folder, group.First().Name.Name, project.Language, read)));
            }
        }

        var found = new List<ResxSet>();
        var alone = 0;
        foreach (var project in sets.GroupBy(s => s.Project))
        {
            var languages = project.SelectMany(s => s.Set.Files).Select(f => f.Language).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            foreach (var (_, set) in project)
            {
                var whole = set with { Files = [.. set.Files, .. Absent(set, languages)] };
                if (whole.Files.Count > 1)
                {
                    found.Add(whole);
                }
                else
                {
                    alone++;
                }
            }
        }

        return new ResxScan([.. found.OrderBy(s => s.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)], alone);
    }

    /// <summary>The languages other files of the project have, and this set has no file for, not even of another region.</summary>
    private static IEnumerable<ResxFile> Absent(ResxSet set, List<string> languages)
    {
        var has = set.Files.Select(f => f.Language).OfType<string>().Select(BaseLanguage).ToHashSet(StringComparer.Ordinal);
        if (set.HasDefault && set.DefaultLanguage is { } own)
        {
            has.Add(BaseLanguage(own));
        }

        // pt-BR takes its texts from pt: when both are absent, one file is enough.
        return languages.Where(l => !has.Contains(BaseLanguage(l)) && !Parents(l).Any(languages.Contains)).Order(StringComparer.OrdinalIgnoreCase).Select(l => new ResxFile(null, l, [], []));
    }

    /// <summary>Strings.pt-PT.resx is Strings in pt-PT; Index.cshtml.resx has no language. The build decides it the same way.</summary>
    internal static (string Name, string? Language) NameOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var dot = name.LastIndexOf('.');
        return dot > 0 && AsLanguage(name[(dot + 1)..]) is { } language ? (name[..dot], language) : (name, null);
    }

    /// <summary>The name of a language as .NET writes it, or null when it isn't one.</summary>
    internal static string? AsLanguage(string text)
    {
        if (!LanguageName().IsMatch(text))
        {
            return null;
        }

        try
        {
            return CultureInfo.GetCultureInfo(text, predefinedOnly: true).Name;
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The languages .NET looks in when this one lacks a text, nearest first: pt for pt-PT. The default file comes after them.</summary>
    internal static IEnumerable<string> Parents(string language)
    {
        for (var culture = CultureInfo.GetCultureInfo(language).Parent; culture.Name.Length > 0; culture = culture.Parent)
        {
            yield return culture.Name;
        }
    }

    /// <summary>The language without its region: pt for pt-BR. The script stays, because zh-Hans and zh-Hant aren't read by the same people.</summary>
    internal static string BaseLanguage(string language) =>
        Parents(language).Prepend(language).Aggregate((nearest, next) => nearest.Contains('-', StringComparison.Ordinal) && nearest.Split('-')[1].Length == 4 ? nearest : next);

    // ---------------------------------------------------------------- the project

    private static (string Folder, string? Language) ProjectOf(string folder, string root)
    {
        for (var current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (Directory.EnumerateFiles(current, "*.*proj").FirstOrDefault() is { } project)
                {
                    return (current, NeutralLanguage(project) ?? AssemblyLanguage(Path.Combine(current, "Properties", "AssemblyInfo.cs")));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                break;
            }

            if (string.Equals(Path.TrimEndingDirectorySeparator(current), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }

        // No project around: the files next to each other go together.
        return (folder, null);
    }

    private static string? NeutralLanguage(string project)
    {
        try
        {
            using var reader = XmlReader.Create(project, s_xml);
            return XDocument.Load(reader).Descendants().FirstOrDefault(e => e.Name.LocalName == "NeutralLanguage") is { } element ? AsLanguage(element.Value.Trim()) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    private static string? AssemblyLanguage(string path)
    {
        try
        {
            return File.Exists(path) && AssemblyAttribute().Match(File.ReadAllText(path)) is { Success: true } match ? AsLanguage(match.Groups[1].Value) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- one file

    internal static ResxFile Read(string path, string? language)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = XmlReader.Create(stream, s_xml);
            return AsFile(path, language, Parse(reader).Items);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return new ResxFile(path, language, [], [], ex.Message);
        }
    }

    /// <summary>A file from its text, for the example and the tests.</summary>
    internal static ResxFile ReadText(string path, string? language, string text) => AsFile(path, language, ParseText(text).Items);

    private static ResxFile AsFile(string path, string? language, List<Item> items)
    {
        var texts = new List<ResxText>();
        var repeated = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.Where(i => i.IsText))
        {
            if (seen.Add(item.Key))
            {
                texts.Add(new ResxText(item.Key, item.Value, item.Comment, item.Start.Line));
            }
            else if (!repeated.Contains(item.Key))
            {
                repeated.Add(item.Key);
            }
        }

        return new ResxFile(path, language, texts, repeated);
    }

    /// <summary>A place in the file, both from 1. For an element, the first letter of its name.</summary>
    internal readonly record struct Place(int Line, int Column);

    internal sealed class Item(string key, bool isText, Place start)
    {
        public string Key { get; } = key;

        public bool IsText { get; } = isText;

        public Place Start { get; } = start;

        public string Value { get; set; } = string.Empty;

        public string? Comment { get; set; }

        /// <summary>Its value element; null when it has none.</summary>
        public Place? ValueStart { get; set; }

        /// <summary>The end tag of the value; null when the element is written without one.</summary>
        public Place? ValueEnd { get; set; }
    }

    /// <param name="End">The end tag of the file; null when it has none (an empty root).</param>
    internal sealed record Parsed(List<Item> Items, Place? End);

    internal static Parsed ParseText(string text)
    {
        using var source = new StringReader(text);
        using var reader = XmlReader.Create(source, s_xml);
        return Parse(reader);
    }

    private static Parsed Parse(XmlReader reader)
    {
        var items = new List<Item>();
        Place? end = null;
        reader.MoveToContent();
        if (reader.LocalName != "root")
        {
            throw new XmlException($"It isn't a .resx file: it starts with <{reader.LocalName}>.");
        }

        while (reader.Read())
        {
            if (reader is { Depth: 0, NodeType: XmlNodeType.EndElement })
            {
                end = At(reader);
            }
            else if (reader is { Depth: 1, NodeType: XmlNodeType.Element, LocalName: "data" } && reader.GetAttribute("name") is { } key)
            {
                // The names with >> are the designer's notes about a form.
                var isText = reader.GetAttribute("mimetype") is null && !key.StartsWith(">>", StringComparison.Ordinal)
                             && (reader.GetAttribute("type") is not { } type || type.Split(',')[0].Trim() == "System.String");
                var item = new Item(key, isText, At(reader));
                items.Add(item);
                using var inner = reader.ReadSubtree();
                ReadItem(inner, item);
            }
        }

        return new Parsed(items, end);
    }

    private static void ReadItem(XmlReader reader, Item item)
    {
        if (!item.IsText)
        {
            // An image can be most of the file, and nobody asked for it.
            return;
        }

        string? inside = null;
        var text = new StringBuilder();
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element when reader.Depth == 1 && reader.LocalName is "value" or "comment":
                    text.Clear();
                    inside = reader.IsEmptyElement ? null : reader.LocalName;
                    if (reader.LocalName == "value")
                    {
                        item.ValueStart = At(reader);
                    }

                    break;
                case XmlNodeType.EndElement when reader.Depth == 1 && inside is not null:
                    if (inside == "value")
                    {
                        item.Value = text.ToString();
                        item.ValueEnd = At(reader);
                    }
                    else if (text.ToString().Trim() is { Length: > 0 } comment)
                    {
                        item.Comment = comment;
                    }

                    inside = null;
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace when inside is not null:
                    text.Append(reader.Value);
                    break;
            }
        }
    }

    private static Place At(XmlReader reader) => reader is IXmlLineInfo info ? new Place(info.LineNumber, info.LinePosition) : default;

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")]
    private static partial Regex LanguageName();

    [GeneratedRegex(@"^\s*\[\s*assembly\s*:\s*(?:System\.Resources\.)?NeutralResourcesLanguage(?:Attribute)?\s*\(\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex AssemblyAttribute();
}
