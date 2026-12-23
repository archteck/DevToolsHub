using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>
/// How the events of a plain text log are laid out: worked out from its lines (<see cref="Detect"/>), or from the
/// <c>outputTemplate</c> Serilog wrote it with (<see cref="FromTemplate"/>).
/// </summary>
public sealed partial class TextLogFormat
{
    private const int SampleLines = 400;

    private const string LevelNames =
        "(?i:verbose|verb|vrb|trace|trce|trc|debug|dbug|dbg|information|info|inf|notice|warning|warn|wrn|error|eror|err|fatal|fatl|ftl|fail|critical|crit|crt)";

    private const string Clock = @"\d{1,2}:\d{2}(?::\d{2}(?:[.,]\d{1,7})?)?(?: [AP]M)?";
    private const string Offset = @"(?: ?(?:Z|[+-]\d{2}:?\d{2}))?";

    private const string Time =
        @"(?:(?<iso>\d{4}[-/.]\d{2}[-/.]\d{2}[T ]" + Clock + Offset + @")"
        + @"|(?<dmy>\d{1,2}[-/.]\d{1,2}[-/.]\d{4},? " + Clock + Offset + @")"
        + @"|(?<clock>\d{1,2}:\d{2}:\d{2}(?:[.,]\d{1,7})?))";

    private const string Level = @"(?:\[(?<level>[VDIWEF])\]|[\[(<]?(?<level>" + LevelNames + @")\b\s*[\])>]?)";

    private readonly Regex? _template;
    private readonly string? _timeFormat;
    private readonly IReadOnlyList<string> _names = [];
    private readonly bool _hasLevel;
    private readonly bool _monthFirst;
    private readonly Dictionary<string, string> _categories = new(StringComparer.Ordinal);

    private TextLogFormat(bool hasLevel, bool monthFirst)
    {
        _hasLevel = hasLevel;
        _monthFirst = monthFirst;
    }

    private TextLogFormat(Regex template, string? timeFormat, IReadOnlyList<string> names)
    {
        _template = template;
        _timeFormat = timeFormat;
        _names = names;
    }

    public bool IsTemplate => _template is not null;

    /// <summary>
    /// The format to read a log with: null when it is JSON (or no log at all), <paramref name="template"/> when it
    /// fits at least one line, otherwise what the lines themselves show.
    /// </summary>
    public static TextLogFormat? Choose(string text, TextLogFormat? template = null)
    {
        var lines = Sample(text);
        var json = lines.Count(JsonLogs.IsEvent);
        var detected = Detect(lines, out var events);
        if (json > 0 && json >= events)
        {
            return null;
        }

        return template is not null && lines.Exists(l => template.Read(l, 1) is not null) ? template : detected;
    }

    /// <summary>Is the text a plain text log (two or more lines that start with a time and a level)?</summary>
    public static bool Looks(string text)
    {
        var lines = Sample(text);
        return Detect(lines, out var events) is { _hasLevel: true } && events >= 2;
    }

    private static List<string> Sample(string text)
    {
        var lines = new List<string>();
        foreach (var range in text.AsSpan().Split('\n'))
        {
            var line = text.AsSpan(range).TrimEnd('\r');
            if (!line.IsWhiteSpace())
            {
                lines.Add(line.TrimStart('\uFEFF').ToString());
            }

            if (lines.Count == SampleLines)
            {
                break;
            }
        }

        return lines;
    }

    private static TextLogFormat? Detect(List<string> lines, out int events)
    {
        var withLevel = 0;
        var withDate = 0;
        var monthFirst = false;
        foreach (var line in lines)
        {
            var match = TimeLevel().Match(line);
            if (!match.Success)
            {
                match = LevelTime().Match(line);
            }

            if (match.Success)
            {
                withLevel++;
            }
            else
            {
                match = TimeOnly().Match(line);
                if (!match.Success || match.Groups["clock"].Success)
                {
                    continue; // A line that only starts with 10:20:30 says too little to be an event.
                }

                withDate++;
            }

            // 12/20/2026 can only be month first, and then so is the rest of the file.
            monthFirst |= match.Groups["dmy"] is { Success: true } date && DatePart(date.Value, 1) > 12;
        }

        // "2026-12-20 10:00:00 Error while..." now and then is a message, not a level: most lines must have one.
        var hasLevel = withLevel > 0 && withLevel >= withDate;
        events = hasLevel ? withLevel : withLevel + withDate;
        return events == 0 ? null : new TextLogFormat(hasLevel, monthFirst);
    }

    /// <summary>
    /// Reads a Serilog <c>outputTemplate</c>, such as
    /// <c>{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}</c>.
    /// The line of C# or appsettings.json that sets it is fine too.
    /// </summary>
    public static (TextLogFormat? Format, string? Error) FromTemplate(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var text = Setting().Match(template) is { Success: true } setting ? setting.Groups["value"].Value : template.Trim().Trim('"');
        text = text.Replace("\\r", string.Empty, StringComparison.Ordinal).Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\t", "\t", StringComparison.Ordinal);

        var pattern = new StringBuilder("^");
        var names = new List<string>();
        string? timeFormat = null;
        var start = 0;
        var hasStart = false;
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match hole in Hole().Matches(text))
        {
            var literal = text[start..hole.Index];
            start = hole.Index + hole.Length;
            var name = hole.Groups["name"].Value;
            var cut = literal.IndexOf('\n', StringComparison.Ordinal);
            if (cut >= 0 || name == "NewLine")
            {
                pattern.Append(Regex.Escape(cut >= 0 ? literal[..cut] : literal));
                if (names.Count > 0 || hasStart)
                {
                    start = text.Length; // An event is recognised by its first line; the others follow it.
                    break;
                }

                pattern.Clear().Append('^');
                if (name == "NewLine")
                {
                    continue;
                }

                literal = literal[(cut + 1)..];
            }

            // An event may have no properties, and spaces at the end of a line get lost when logs are copied around.
            pattern.Append(name is "Properties" or "Exception" && literal.EndsWith(' ')
                ? Regex.Escape(literal.TrimEnd(' ')) + " *"
                : Regex.Escape(literal));
            if (name.Length == 0)
            {
                pattern.Append(Regex.Escape(hole.Value[..1])); // {{ or }}
                continue;
            }

            if (!used.Add(name))
            {
                return (null, $"{{{name}}} is in the template twice.");
            }

            var format = hole.Groups["format"].Value;
            var padding = hole.Groups["align"].Success ? " *" : string.Empty;
            pattern.Append(padding);
            switch (name)
            {
                case "Timestamp" or "UtcTimestamp":
                    timeFormat = format;
                    hasStart = true;
                    pattern.Append("(?<time>").Append(TimePattern(format)).Append(')');
                    break;
                case "Level":
                    hasStart = true;
                    pattern.Append("(?<level>[A-Za-z]+)");
                    break;
                case "Message":
                    pattern.Append("(?<rest>.*?)");
                    break;
                case "Exception":
                    pattern.Append(@"(?<exception>(?:[\w.+`]*Exception\b.*)?)");
                    break;
                case "Properties":
                    pattern.Append(@"(?<properties>(?:\{.*\})?)");
                    break;
                default:
                    pattern.Append(CultureInfo.InvariantCulture, $"(?<p{names.Count}>.*?)");
                    names.Add(name);
                    break;
            }

            pattern.Append(padding);
        }

        if (!hasStart)
        {
            return (null, "The template needs {Timestamp} or {Level}: that is how the start of each event is found.");
        }

        if (start < text.Length)
        {
            pattern.Append(Regex.Escape(text[start..].Split('\n')[0]));
        }

        var ending = pattern.ToString();
        while (ending.EndsWith("\\ ", StringComparison.Ordinal))
        {
            ending = ending[..^2];
        }

        try
        {
            // Never backtracks: whatever the template, a strange line in a big file can't hang the app.
            return (new TextLogFormat(new Regex(ending + @"\s*$", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture), timeFormat, names), null);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return (null, "Couldn't read the template: " + ex.Message);
        }
    }

    /// <summary>What a .NET date format writes, as a pattern.</summary>
    private static string TimePattern(string format)
    {
        if (format.Length <= 1)
        {
            return format is "o" or "O" or "s" ? @"\S+" : ".+?";
        }

        var sb = new StringBuilder();
        for (var i = 0; i < format.Length;)
        {
            var c = format[i];
            if (c is '\'' or '"')
            {
                var end = format.IndexOf(c, i + 1);
                end = end < 0 ? format.Length : end;
                sb.Append(Regex.Escape(format[(i + 1)..end]));
                i = end + 1;
                continue;
            }

            if (c == '\\' && i + 1 < format.Length)
            {
                sb.Append(Regex.Escape(format[(i + 1)..(i + 2)]));
                i += 2;
                continue;
            }

            var n = 1;
            while (i + n < format.Length && format[i + n] == c)
            {
                n++;
            }

            sb.Append(c switch
            {
                'd' or 'M' when n >= 3 => @"[\p{L}.]+",
                'y' => @"\d{" + Math.Max(n, 2).ToString(CultureInfo.InvariantCulture) + "}",
                'd' or 'M' or 'H' or 'h' or 'm' or 's' => n == 1 ? @"\d{1,2}" : @"\d{2}",
                'f' => @"\d{" + n.ToString(CultureInfo.InvariantCulture) + "}",
                'F' => @"\d{0," + n.ToString(CultureInfo.InvariantCulture) + "}",
                't' => @"[\p{L}.]{0,4}",
                'z' => n >= 3 ? @"[+-]\d{2}:\d{2}" : @"[+-]\d{1,2}",
                'K' => @"(?:Z|[+-]\d{2}:\d{2})?",
                '/' => "[/.-]",
                _ => Regex.Escape(new string(c, n)),
            });
            i += n;
        }

        return sb.ToString();
    }

    /// <summary>The event that starts on a line; null when the line belongs to the event before it.</summary>
    internal LogEntry? Read(string line, int number) => _template is null ? ReadDetected(line, number) : ReadTemplate(_template, line, number);

    private LogEntry? ReadDetected(string line, int number)
    {
        Match match;
        if (_hasLevel)
        {
            match = TimeLevel().Match(line);
            if (!match.Success)
            {
                match = LevelTime().Match(line);
            }
        }
        else
        {
            match = TimeOnly().Match(line);
            if (match.Groups["clock"].Success)
            {
                return null;
            }
        }

        if (!match.Success)
        {
            return null;
        }

        var clock = match.Groups["clock"].Success;
        var time = clock ? ParseClock(match.Groups["clock"].Value)
            : match.Groups["iso"].Success ? ParseIso(match.Groups["iso"].Value)
            : ParseDayMonth(match.Groups["dmy"].Value, _monthFirst);
        if (time is null)
        {
            return null; // Looked like a date and isn't one (99/99/2026).
        }

        var message = match.Groups["rest"].Value.TrimEnd();
        string? category = null;
        var source = BracketedSource().Match(message);
        source = source.Success ? source : PlainSource().Match(message);
        if (source.Success)
        {
            category = Once(source.Groups["name"].Value);
            message = source.Groups["rest"].Value;
        }

        // {Properties:j} at the end of the line. The message may end with JSON of its own, so it stays whole.
        List<KeyValuePair<string, string>>? properties = null;
        var brace = message.EndsWith('}') ? message.IndexOf("{\"", StringComparison.Ordinal) : -1;
        if (brace >= 0)
        {
            properties = [];
            AddProperties(message[brace..], properties, ref category);
        }

        return new LogEntry(number, time, match.Groups["level"] is { Success: true } level ? JsonLogs.LevelOf(level.Value, false) : LogLevel.Unknown,
            message, null, category, properties ?? [], line)
        {
            IsText = true,
            IsTimeOnly = clock,
        };
    }

    private LogEntry? ReadTemplate(Regex template, string line, int number)
    {
        var match = template.Match(line);
        if (!match.Success)
        {
            return null;
        }

        DateTimeOffset? time = null;
        var clock = false;
        if (match.Groups["time"] is { Success: true } stamp)
        {
            var text = stamp.Value.Trim();
            var exact = string.IsNullOrEmpty(_timeFormat) ? null : _timeFormat;
            time = ParseTime(text, exact, CultureInfo.InvariantCulture) ?? ParseTime(text, exact, CultureInfo.CurrentCulture);
            if (time is null)
            {
                return null;
            }

            clock = exact is { Length: > 1 } && !exact.Contains('d', StringComparison.Ordinal) && !exact.Contains('y', StringComparison.Ordinal);
        }

        string? category = null;
        var properties = new List<KeyValuePair<string, string>>();
        for (var i = 0; i < _names.Count; i++)
        {
            var value = match.Groups["p" + i.ToString(CultureInfo.InvariantCulture)].Value.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            if (_names[i] == "SourceContext")
            {
                category = Once(value);
            }
            else
            {
                properties.Add(new(_names[i], value));
            }
        }

        if (match.Groups["properties"] is { Success: true, Length: > 0 } all && !AddProperties(all.Value, properties, ref category) && all.Value != "{}")
        {
            properties.Add(new("Properties", all.Value));
        }

        var exception = match.Groups["exception"].Value;
        return new LogEntry(number, time, match.Groups["level"] is { Success: true } level ? JsonLogs.LevelOf(level.Value, false) : LogLevel.Unknown,
            match.Groups["rest"].Value.TrimEnd(), exception.Length > 0 ? exception : null, category, properties, line)
        {
            IsText = true,
            IsTimeOnly = clock,
        };
    }

    /// <summary>The same text for every event of a source, and not a copy in each.</summary>
    private string Once(string category)
    {
        // A template is shared by files that are read at the same time.
        lock (_categories)
        {
            if (_categories.TryGetValue(category, out var same))
            {
                return same;
            }

            if (_categories.Count < 10_000)
            {
                _categories.Add(category, category);
            }

            return category;
        }
    }

    private static bool AddProperties(string json, List<KeyValuePair<string, string>> properties, ref string? category)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject obj)
            {
                return false;
            }

            foreach (var (key, value) in obj)
            {
                if (key == "SourceContext" && category is null)
                {
                    category = JsonLogs.ValueText(value);
                }
                else
                {
                    properties.Add(new(key, JsonLogs.ValueText(value)));
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return false; // Not JSON, or the same name twice.
        }
    }

    private static DateTimeOffset? ParseTime(string text, string? format, CultureInfo culture)
    {
        // Serilog writes the machine's own time when the format has no offset.
        const DateTimeStyles Styles = DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces;
        return format is null
            ? DateTimeOffset.TryParse(text, culture, Styles, out var any) ? any : null
            : DateTimeOffset.TryParseExact(text, format, culture, Styles, out var exact) ? exact : null;
    }

    private static DateTimeOffset? ParseClock(string text) => ParseTime("2000-01-01 " + text.Replace(',', '.'), null, CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseIso(string text) =>
        ParseTime(text[..4] + "-" + text[5..7] + "-" + text[8..10] + text[10..].Replace(',', '.'), null, CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseDayMonth(string text, bool monthFirst)
    {
        var (first, second) = (DatePart(text, 0), DatePart(text, 1));
        var (day, month) = monthFirst ? (second, first) : (first, second);
        var rest = text[(text.IndexOf(' ', StringComparison.Ordinal) + 1)..].Replace(',', '.');
        return ParseTime(string.Create(CultureInfo.InvariantCulture, $"{DatePart(text, 2):0000}-{month:00}-{day:00} {rest}"), null, CultureInfo.InvariantCulture);
    }

    private static int DatePart(string date, int index) =>
        int.Parse(date.Split(' ')[0].TrimEnd(',').Split('/', '-', '.')[index], NumberStyles.None, CultureInfo.InvariantCulture);

    // Time first; what may come between it and the level: thread ids, [anything in brackets], separators. Each of
    // those starts with a character of its own, so a line is never tried in many ways.
    [GeneratedRegex(@"^[\[(]?" + Time + @"[\])]?(?:[\s|,;-]|\[[^\[\]]{0,80}\]|\([^()]{0,80}\)|\d)*?[\s|\[(<]" + Level + @"(?:[\s|:,-]+(?<rest>.*))?$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant)]
    private static partial Regex TimeLevel();

    [GeneratedRegex("^" + Level + @"[\s|:,-]*[\[(]?" + Time + @"[\])]?(?:[\s|:,-]+(?<rest>.*))?$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant)]
    private static partial Regex LevelTime();

    [GeneratedRegex(@"^[\[(]?" + Time + @"[\])]?(?:[\s|:,-]+(?<rest>.*))?$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant)]
    private static partial Regex TimeOnly();

    [GeneratedRegex(@"\{\{|\}\}|\{(?<name>\w+)(?:,(?<align>-?\d+))?(?::(?<format>[^}]*))?\}")]
    private static partial Regex Hole();

    [GeneratedRegex(@"outputTemplate""?\s*[:=]\s*@?""(?<value>[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex Setting();

    // [Shop.Api.Orders] or <Shop.Api.Orders>
    [GeneratedRegex(@"^[\[(<](?<name>[A-Za-z_]\w*(?:[.+][A-Za-z_][\w`]*)+)[\])>][\s:|-]*(?<rest>.*)$")]
    private static partial Regex BracketedSource();

    // Shop.Api.Orders: ..., Shop.Api.Orders - ..., Shop.Api.Orders | ...
    [GeneratedRegex(@"^(?<name>[A-Za-z_]\w*(?:[.+][A-Za-z_][\w`]*)+)(?:\s*[:|]\s+|\s+-\s+)(?<rest>.*)$")]
    private static partial Regex PlainSource();
}

/// <summary>Reads plain text logs: a line that starts an event, then its message's other lines and its exception.</summary>
public static partial class TextLogs
{
    /// <summary>
    /// Reads lines into <paramref name="entries"/> like <see cref="JsonLogs.ParseLines"/>: lines that start no event go
    /// with the event before them, also one read earlier. Returns the lines skipped (the ones before any event).
    /// </summary>
    public static int ParseLines(string text, int firstLine, List<LogEntry> entries, TextLogFormat format)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(format);
        var skipped = 0;
        var number = firstLine - 1;
        Continued? open = null;
        foreach (var range in text.AsSpan().Split('\n'))
        {
            number++;
            var span = text.AsSpan(range).TrimEnd('\r');
            span = number == 1 ? span.TrimStart('\uFEFF') : span;
            if (span.IsWhiteSpace())
            {
                open?.AddBlank();
                continue;
            }

            var line = span.ToString();
            if (format.Read(line, number) is { } entry)
            {
                Close(entries, open);
                open = null;
                entries.Add(entry);
            }
            else if (entries.Count > 0)
            {
                open ??= new Continued(entries[^1]);
                open.Add(line);
            }
            else
            {
                skipped++;
            }
        }

        Close(entries, open);
        return skipped;
    }

    private static void Close(List<LogEntry> entries, Continued? open)
    {
        if (open is not null)
        {
            entries[^1] = open.ToEntry();
        }
    }

    [GeneratedRegex(@"^\s*(?:---> )?[\w.+`]*Exception\b|^\s+at \S|^--- End of ")]
    private static partial Regex ExceptionStart();

    /// <summary>An event that goes on over more lines.</summary>
    private sealed class Continued(LogEntry entry)
    {
        private readonly StringBuilder _message = new(entry.Message);
        private readonly StringBuilder _exception = new(entry.Exception);
        private readonly StringBuilder _raw = new(entry.Raw);
        private int _blank;

        public void AddBlank() => _blank++;

        public void Add(string line)
        {
            var part = _exception.Length > 0 || ExceptionStart().IsMatch(line) ? _exception : _message;
            Append(part, line);
            Append(_raw, line);
            _blank = 0;
        }

        private void Append(StringBuilder to, string line)
        {
            if (to.Length > 0)
            {
                to.Append('\n', _blank + 1);
            }

            to.Append(line);
        }

        public LogEntry ToEntry() => entry with
        {
            Message = _message.ToString(),
            Exception = _exception.Length > 0 ? _exception.ToString() : null,
            Raw = _raw.ToString(),
        };
    }
}
