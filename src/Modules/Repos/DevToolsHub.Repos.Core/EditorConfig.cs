using System.Text;

namespace DevToolsHub.Repos.Core;

/// <summary>A <c>[glob]</c> section of an .editorconfig (index 0 is the preamble before the first section).</summary>
public sealed record EditorConfigSection(int Index, string Glob, int LineNumber)
{
    public bool IsPreamble => Index == 0;

    /// <summary>True when the glob can match C# files: <c>*</c>, <c>*.cs</c>, <c>src/**.cs</c>, <c>*.{cs,vb}</c>...</summary>
    public bool CoversCSharp
    {
        get
        {
            if (IsPreamble)
            {
                return false;
            }

            var name = Glob[(Glob.LastIndexOf('/') + 1)..];
            if (name is "*" or "**")
            {
                return true;
            }

            var open = name.IndexOf('{', StringComparison.Ordinal);
            var close = name.LastIndexOf('}');
            if (open >= 0 && close > open && name[..open].EndsWith('.') && name[(close + 1)..].Length == 0)
            {
                return name[(open + 1)..close].Split(',').Any(e => string.Equals(e.Trim(), "cs", StringComparison.OrdinalIgnoreCase));
            }

            return name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        }
    }
}

/// <summary>A <c>key = value</c> line of a section. Keys are compared lower case, as editors do.</summary>
public sealed record EditorConfigProperty(string Key, string Value, int LineNumber)
{
    /// <summary>The key as the file writes it (Key is lower case for lookups), e.g. <c>dotnet_diagnostic.CA1000.severity</c>.</summary>
    public string Written { get; init; } = Key;
}

/// <summary>
/// An .editorconfig kept line by line, so that what this app doesn't know (comments, blank lines, other tools' keys,
/// the order and the line endings) comes out exactly as it went in. Changes only touch the lines of the keys they set.
/// </summary>
public sealed class EditorConfigDocument
{
    public const string FileName = ".editorconfig";

    private readonly List<string> _lines;
    private readonly string _newLine;
    private readonly bool _finalNewLine;

    private EditorConfigDocument(List<string> lines, string newLine, bool finalNewLine)
    {
        _lines = lines;
        _newLine = newLine;
        _finalNewLine = finalNewLine;
    }

    public static EditorConfigDocument Parse(string? text)
    {
        text ??= string.Empty;
        var newLine = GitIgnore.NewLineOf(text);
        var finalNewLine = text.Length == 0 || text.EndsWith('\n');
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return new EditorConfigDocument(lines, newLine, finalNewLine);
    }

    public override string ToString()
    {
        if (_lines.Count == 0)
        {
            return string.Empty;
        }

        var text = string.Join(_newLine, _lines);
        return _finalNewLine ? text + _newLine : text;
    }

    public int LineCount => _lines.Count;

    // ---------------------------------------------------------------- reading

    /// <summary>The section header's glob ("*.cs" for "[*.cs]"), or null when the line isn't a header.</summary>
    public static string? HeaderOf(string line)
    {
        var t = line.Trim();
        return t.Length >= 2 && t[0] == '[' && t[^1] == ']' ? t[1..^1].Trim() : null;
    }

    /// <summary>The key and value of a <c>key = value</c> line, or null for a comment, a blank line, a header or anything else.</summary>
    public static (string Key, string Value)? PropertyOf(string line)
    {
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] is '#' or ';' or '[')
        {
            return null;
        }

        var eq = t.IndexOf('=', StringComparison.Ordinal);
        if (eq <= 0)
        {
            return null;
        }

        var key = t[..eq].Trim().ToLowerInvariant();
        return key.Length == 0 ? null : (key, t[(eq + 1)..].Trim());
    }

    public IReadOnlyList<EditorConfigSection> Sections
    {
        get
        {
            var sections = new List<EditorConfigSection> { new(0, string.Empty, 1) };
            for (var i = 0; i < _lines.Count; i++)
            {
                if (HeaderOf(_lines[i]) is { } glob)
                {
                    sections.Add(new EditorConfigSection(sections.Count, glob, i + 1));
                }
            }

            return sections;
        }
    }

    /// <summary>The line range [start, end) of a section's body (after its header).</summary>
    private (int Start, int End) Range(int section)
    {
        var current = 0;
        var start = section == 0 ? 0 : -1;
        for (var i = 0; i < _lines.Count; i++)
        {
            if (HeaderOf(_lines[i]) is null)
            {
                continue;
            }

            if (current == section)
            {
                return (start, i);
            }

            current++;
            if (current == section)
            {
                start = i + 1;
            }
        }

        return start < 0 ? throw new ArgumentOutOfRangeException(nameof(section), section, "There is no such section.") : (start, _lines.Count);
    }

    public IReadOnlyList<EditorConfigProperty> Properties(int section)
    {
        var (start, end) = Range(section);
        var list = new List<EditorConfigProperty>();
        for (var i = start; i < end; i++)
        {
            if (PropertyOf(_lines[i]) is { } p)
            {
                var t = _lines[i].TrimStart();
                list.Add(new EditorConfigProperty(p.Key, p.Value, i + 1) { Written = t[..t.IndexOf('=', StringComparison.Ordinal)].Trim() });
            }
        }

        return list;
    }

    /// <summary>The value a section gives a key (the last line wins, as in editors), or null.</summary>
    public string? Get(int section, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        key = key.Trim().ToLowerInvariant();
        return Properties(section).LastOrDefault(p => p.Key == key)?.Value;
    }

    /// <summary>True when the preamble says <c>root = true</c>: editors stop looking in parent folders.</summary>
    public bool IsRoot => string.Equals(Get(0, "root"), "true", StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- changing

    /// <summary>
    /// Sets a key in a section: its line keeps its place and its spacing around <c>=</c>; a new key goes after the
    /// section's last key, under the given comments. A null or empty value takes the key's lines out.
    /// </summary>
    public void Set(int section, string key, string? value, IReadOnlyList<string>? comments = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        key = key.Trim();
        var lower = key.ToLowerInvariant();
        var (start, end) = Range(section);
        var matches = Enumerable.Range(start, end - start).Where(i => PropertyOf(_lines[i])?.Key == lower).ToList();
        if (string.IsNullOrWhiteSpace(value))
        {
            for (var i = matches.Count - 1; i >= 0; i--)
            {
                _lines.RemoveAt(matches[i]);
            }

            return;
        }

        value = value.Trim();
        if (matches.Count > 0)
        {
            // Keep the last one (the one that counts) and drop the repeats before it.
            var last = matches[^1];
            var line = _lines[last];
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            var after = line[(eq + 1)..];
            var gap = after.Length - after.TrimStart().Length;
            _lines[last] = line[..(eq + 1)] + (gap > 0 ? after[..gap] : string.Empty) + value;
            for (var i = matches.Count - 2; i >= 0; i--)
            {
                _lines.RemoveAt(matches[i]);
            }

            return;
        }

        var at = start;
        for (var i = start; i < end; i++)
        {
            if (PropertyOf(_lines[i]) is not null)
            {
                at = i + 1;
            }
        }

        if (at == start && section > 0)
        {
            // An empty section: right under its comments, before the blank lines (and the next section's comments) that end it.
            at = end;
            if (end < _lines.Count)
            {
                while (at > start && IsComment(_lines[at - 1]))
                {
                    at--;
                }
            }

            while (at > start && _lines[at - 1].Trim().Length == 0)
            {
                at--;
            }
        }

        _lines.InsertRange(at, [.. comments ?? [], $"{key} = {value}"]);
    }

    /// <summary>
    /// Takes out a <c>key = value</c> line (1-based) and the comment that described it: the whole comment run right
    /// above when nothing of the run's own follows (a blank line, a header or the end), only its last line when another
    /// commented key follows, nothing when a key follows directly (the comment may be about that one too).
    /// </summary>
    public void RemoveLine(int lineNumber)
    {
        var at = lineNumber - 1;
        if (at < 0 || at >= _lines.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(lineNumber), lineNumber, "There is no such line.");
        }

        _lines.RemoveAt(at);
        var next = at < _lines.Count ? _lines[at] : null;
        if (next is not null && PropertyOf(next) is not null)
        {
            return;
        }

        var first = at;
        while (first > 0 && IsComment(_lines[first - 1]))
        {
            first--;
        }

        if (first == at)
        {
            return;
        }

        if (next is not null && IsComment(next))
        {
            _lines.RemoveAt(at - 1);
        }
        else
        {
            _lines.RemoveRange(first, at - first);
        }
    }

    /// <summary>Takes out a whole section: the comments above its header, the header and its body.</summary>
    public void RemoveSection(int section)
    {
        if (section <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(section), section, "The top of the file isn't a section.");
        }

        var (start, end) = Range(section);
        var first = start - 1;
        while (first > 0 && IsComment(_lines[first - 1]))
        {
            first--;
        }

        var last = end;
        if (end < _lines.Count)
        {
            while (last > start && IsComment(_lines[last - 1]))
            {
                last--;
            }
        }

        _lines.RemoveRange(first, last - first);
    }

    /// <summary>No blank lines at the top, never two in a row, none at the end.</summary>
    public void TidyBlankLines()
    {
        for (var i = _lines.Count - 1; i >= 0; i--)
        {
            var blank = _lines[i].Trim().Length == 0;
            if (blank && (i == 0 || i == _lines.Count - 1 || _lines[i - 1].Trim().Length == 0))
            {
                _lines.RemoveAt(i);
            }
        }
    }

    /// <summary>The comment lines right above a line (1-based), with no blank line between.</summary>
    public IReadOnlyList<string> CommentsAbove(int lineNumber)
    {
        var at = lineNumber - 1;
        var first = at;
        while (first > 0 && IsComment(_lines[first - 1]))
        {
            first--;
        }

        return _lines.GetRange(first, at - first);
    }

    /// <summary>Adds a <c>[glob]</c> section at the end and returns its index; an existing one is returned as is.</summary>
    public int AddSection(string glob, string? comment = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(glob);
        glob = glob.Trim().Trim('[', ']').Trim();
        if (Sections.LastOrDefault(s => !s.IsPreamble && s.Glob == glob) is { } existing)
        {
            return existing.Index;
        }

        while (_lines.Count > 0 && _lines[^1].Trim().Length == 0)
        {
            _lines.RemoveAt(_lines.Count - 1);
        }

        if (_lines.Count > 0)
        {
            _lines.Add(string.Empty);
        }

        if (!string.IsNullOrWhiteSpace(comment))
        {
            _lines.Add("# " + comment.Trim());
        }

        _lines.Add($"[{glob}]");
        return Sections.Count - 1;
    }

    /// <summary>
    /// The lines of a section as written: the comment lines right above its header, the header and its body,
    /// without the blank lines and the next section's comments at its end.
    /// </summary>
    public IReadOnlyList<string> Block(int section)
    {
        if (section <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(section), section, "The top of the file has no block.");
        }

        var (start, end) = Range(section);
        var first = start - 1;
        while (first > 0 && IsComment(_lines[first - 1]))
        {
            first--;
        }

        // The comments that open the next section belong to it.
        var last = end;
        if (end < _lines.Count)
        {
            while (last > start && IsComment(_lines[last - 1]))
            {
                last--;
            }
        }

        while (last > start && _lines[last - 1].Trim().Length == 0)
        {
            last--;
        }

        return _lines.GetRange(first, last - first);
    }

    private static bool IsComment(string line)
    {
        var t = line.TrimStart();
        return t.StartsWith('#') || t.StartsWith(';');
    }

    /// <summary>Adds lines (a section's block) at the end of the file, after one blank line.</summary>
    public void AppendBlock(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        while (_lines.Count > 0 && _lines[^1].Trim().Length == 0)
        {
            _lines.RemoveAt(_lines.Count - 1);
        }

        if (_lines.Count > 0)
        {
            _lines.Add(string.Empty);
        }

        _lines.AddRange(lines);
    }

    /// <summary>Sets <c>root = true</c> (or takes it out) at the top of the file.</summary>
    public void SetRoot(bool root)
    {
        if (root)
        {
            if (Properties(0).Any(p => p.Key == "root"))
            {
                Set(0, "root", "true");
            }
            else
            {
                _lines.Insert(0, "root = true");
                if (_lines.Count > 1 && _lines[1].Trim().Length > 0)
                {
                    _lines.Insert(1, string.Empty);
                }
            }
        }
        else
        {
            Set(0, "root", null);
        }
    }

    // ---------------------------------------------------------------- files

    public static string PathIn(string folder) => Path.Combine(folder, FileName);

    public static string Read(string folder)
    {
        var path = PathIn(folder);
        return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
    }

    /// <summary>Writes as UTF-8 without a BOM, ending with a new line.</summary>
    public static void Write(string folder, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > 0 && !text.EndsWith('\n'))
        {
            text += GitIgnore.NewLineOf(text);
        }

        File.WriteAllText(PathIn(folder), text.TrimStart('\uFEFF'), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}

/// <summary>
/// Splits the old <c>value:severity</c> form of the code-style options ("true:warning") into its two parts.
/// Only Visual Studio reads that suffix; <c>dotnet_diagnostic.IDExxxx.severity</c> works in the build as well.
/// </summary>
public static class EditorConfigValue
{
    public static readonly IReadOnlyList<string> Severities = ["none", "silent", "suggestion", "warning", "error"];

    public static (string Value, string? Severity) Split(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return (string.Empty, null);
        }

        // "true:warning", and "public,private,...,async:suggestion" for csharp_preferred_modifier_order.
        var colon = raw.LastIndexOf(':');
        if (colon > 0 && Severities.Contains(raw[(colon + 1)..].Trim().ToLowerInvariant()))
        {
            return (raw[..colon].Trim(), raw[(colon + 1)..].Trim().ToLowerInvariant());
        }

        return (raw.Trim(), null);
    }

    public static string Join(string value, string? severity) => string.IsNullOrEmpty(severity) ? value : $"{value}:{severity}";
}
