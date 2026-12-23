using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public enum LogLevel
{
    Trace,
    Debug,
    Information,
    Warning,
    Error,
    Fatal,
    Unknown,
}

/// <summary>One log event: a JSON line, or a line of a text log and the ones that go with it.</summary>
public sealed record LogEntry(
    int Line,
    DateTimeOffset? Timestamp,
    LogLevel Level,
    string Message,
    string? Exception,
    string? Category,
    IReadOnlyList<KeyValuePair<string, string>> Properties,
    string Raw)
{
    // A month of logs is over a million events, and this is only read for the picked one or to export: as UTF-8 it takes half.
    private readonly byte[] _raw = Encoding.UTF8.GetBytes(Raw);

    /// <summary>The event as the log has it.</summary>
    public string Raw
    {
        get => Encoding.UTF8.GetString(_raw);
        init => _raw = Encoding.UTF8.GetBytes(value);
    }

    /// <summary>Read from a plain text log: <see cref="Raw"/> is its lines, not JSON.</summary>
    public bool IsText { get; init; }

    /// <summary>The log has the time of day and no date (Serilog's console format).</summary>
    public bool IsTimeOnly { get; init; }

    /// <summary>The name of its file, when several are read together.</summary>
    public string? File { get; init; }

    public string Time => Timestamp?.ToLocalTime().ToString(IsTimeOnly ? "HH:mm:ss.fff" : "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? string.Empty;

    public string LevelText => Level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Fatal => "FTL",
        _ => "???",
    };

    public string ShortCategory => Category is null ? string.Empty : Category[(Category.LastIndexOf('.') + 1)..];

    public bool HasException => !string.IsNullOrEmpty(Exception);

    public bool IsBad => Level is LogLevel.Error or LogLevel.Fatal;

    public bool IsWarning => Level == LogLevel.Warning;

    /// <summary>The first line of the message, for the list.</summary>
    public string Summary
    {
        get
        {
            var newLine = Message.IndexOf('\n', StringComparison.Ordinal);
            return newLine < 0 ? Message : Message[..newLine].TrimEnd('\r') + " …";
        }
    }
}

public sealed record JsonLogResult(IReadOnlyList<LogEntry> Entries, int SkippedLines, string Format);

/// <summary>A filter on log entries: levels, time, text anywhere, and "Property=value" terms ("Property==value" for all of it).</summary>
public sealed record LogFilter(IReadOnlySet<LogLevel> Levels, string Text = "", bool OnlyExceptions = false)
{
    /// <summary>The words of <see cref="Text"/>, split once and not again for every event.</summary>
    public IReadOnlyList<string> Terms { get; } = [.. JsonLogs.SplitTerms(Text)];

    /// <summary>Only the events of this time; those without one are left out.</summary>
    public LogTimeRange? When { get; init; }

    /// <summary>Has to be found in the message, the exception, the source or a "Property=value".</summary>
    public Regex? Pattern { get; init; }

    /// <summary>Only the events of this group (see <see cref="LogGroups.KeyOf"/>).</summary>
    public string? Group { get; init; }
}

/// <summary>
/// Reads structured logs written as JSON: one object per line (Serilog compact/CLEF, Serilog JSON, the
/// Microsoft.Extensions.Logging JSON console, NLog/log4net JSON layouts, Seq exports) or a JSON array. Plain text
/// logs go through <see cref="TextLogs"/>.
/// </summary>
public static partial class JsonLogs
{
    private static readonly JsonDocumentOptions s_json = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly string[] s_timeKeys = ["@t", "Timestamp", "timestamp", "time", "@timestamp", "date", "ts", "Time", "TimeStamp", "datetime", "eventTime"];
    private static readonly string[] s_levelKeys = ["@l", "Level", "level", "LogLevel", "logLevel", "severity", "Severity", "lvl", "loglevel"];
    private static readonly string[] s_messageKeys = ["@m", "RenderedMessage", "Message", "message", "msg", "@mt", "MessageTemplate", "messageTemplate"];
    private static readonly string[] s_templateKeys = ["@mt", "MessageTemplate", "messageTemplate"];
    private static readonly string[] s_exceptionKeys = ["@x", "Exception", "exception", "error", "Error", "stack_trace", "stackTrace", "exceptionDetail"];
    private static readonly string[] s_categoryKeys = ["SourceContext", "Category", "category", "logger", "Logger", "loggerName", "logger_name", "@c"];
    private static readonly string[] s_nestedKeys = ["Properties", "properties", "State", "state", "Scopes", "fields", "@p"];

    /// <param name="text">The log.</param>
    /// <param name="format">The format of a plain text log (see <see cref="TextLogFormat.Choose"/>); null for JSON.</param>
    public static JsonLogResult Parse(string text, TextLogFormat? format = null)
    {
        var entries = new List<LogEntry>();
        var skipped = 0;
        if (format is not null)
        {
            skipped = TextLogs.ParseLines(text, 1, entries, format);
            return new(entries, skipped, Describe(entries));
        }

        var t = text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (t.StartsWith('['))
        {
            try
            {
                if (JsonNode.Parse(t, documentOptions: s_json) is JsonArray array)
                {
                    var n = 0;
                    foreach (var item in array)
                    {
                        n++;
                        if (item is JsonObject obj)
                        {
                            entries.Add(Read(obj, n));
                        }
                        else
                        {
                            skipped++;
                        }
                    }

                    return new(entries, skipped, "JSON array");
                }
            }
            catch (JsonException)
            {
                // Maybe one array per line; read line by line below.
            }
        }

        skipped += ParseLines(text, 1, entries);
        return new(entries, skipped, Describe(entries));
    }

    /// <summary>
    /// Reads JSON lines into <paramref name="entries"/>, numbering them from <paramref name="firstLine"/>: what a
    /// log that is still being written adds goes after what was read before. A line that is no JSON (a stack
    /// trace printed after the event) goes with the event before it, also one read earlier. Returns the lines skipped.
    /// </summary>
    public static int ParseLines(string text, int firstLine, List<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(entries);
        var skipped = 0;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] != '{')
            {
                if (entries.Count > 0)
                {
                    var last = entries[^1];
                    entries[^1] = last with { Exception = (last.Exception is null ? string.Empty : last.Exception + "\n") + lines[i].TrimEnd('\r') };
                }
                else
                {
                    skipped++;
                }

                continue;
            }

            try
            {
                if (JsonNode.Parse(line, documentOptions: s_json) is JsonObject obj)
                {
                    entries.Add(Read(obj, firstLine + i));
                }
                else
                {
                    skipped++;
                }
            }
            catch (JsonException)
            {
                skipped++;
            }
        }

        return skipped;
    }

    public static string Describe(IReadOnlyList<LogEntry> entries)
    {
        if (entries.Count == 0)
        {
            return "no events";
        }

        if (entries[0].IsText)
        {
            return "text log";
        }

        var raw = entries[0].Raw;
        return raw.Contains("\"@t\"", StringComparison.Ordinal) ? "Serilog compact (CLEF)"
            : raw.Contains("\"MessageTemplate\"", StringComparison.Ordinal) ? "Serilog JSON"
            : raw.Contains("\"EventId\"", StringComparison.Ordinal) && raw.Contains("\"LogLevel\"", StringComparison.Ordinal) ? "Microsoft JSON console"
            : "JSON lines";
    }

    /// <summary>Is the text JSON log lines (at least two objects with a time or a level)?</summary>
    public static bool Looks(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(5).ToList();
        if (lines.Count < 2 || !lines.All(l => l.StartsWith('{') && l.EndsWith('}')))
        {
            return false;
        }

        return lines.Take(2).All(IsEvent);
    }

    /// <summary>Is the line one JSON object with a time or a level?</summary>
    internal static bool IsEvent(string line)
    {
        if (!line.StartsWith('{'))
        {
            return false;
        }

        try
        {
            return JsonNode.Parse(line, documentOptions: s_json) is JsonObject o && (s_timeKeys.Any(o.ContainsKey) || s_levelKeys.Any(o.ContainsKey));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static LogEntry Read(JsonObject obj, int line)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var timeText = Take(obj, s_timeKeys, used);
        DateTimeOffset? time = null;
        if (timeText is not null)
        {
            if (DateTimeOffset.TryParse(timeText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            {
                time = parsed;
            }
            else if (long.TryParse(timeText, NumberStyles.None, CultureInfo.InvariantCulture, out var unix))
            {
                time = unix > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(unix) : DateTimeOffset.FromUnixTimeSeconds(unix);
            }
        }

        var levelText = Take(obj, s_levelKeys, used);
        var template = s_templateKeys.Select(k => obj[k] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null).FirstOrDefault(v => v is not null);
        var message = Take(obj, s_messageKeys, used) ?? string.Empty;
        foreach (var k in s_templateKeys)
        {
            used.Add(k);
        }

        var exception = Take(obj, s_exceptionKeys, used);
        var category = Take(obj, s_categoryKeys, used);

        // Everything else is a property; nested "Properties" / "State" objects are flattened into it.
        var props = new List<KeyValuePair<string, string>>();
        foreach (var (key, value) in obj)
        {
            if (used.Contains(key) || key == "@i" || key == "@r")
            {
                continue;
            }

            if (s_nestedKeys.Contains(key) && value is JsonObject nested)
            {
                foreach (var (k, v) in nested)
                {
                    if (k == "{OriginalFormat}")
                    {
                        template ??= ValueText(v);
                        continue;
                    }

                    if (category is null && s_categoryKeys.Contains(k))
                    {
                        category = ValueText(v);
                        continue;
                    }

                    props.Add(new(k, ValueText(v)));
                }

                continue;
            }

            props.Add(new(key, ValueText(value)));
        }

        // CLEF without @m: render @mt with the properties.
        if (template is not null && (message.Length == 0 || message == template) && template.Contains('{', StringComparison.Ordinal))
        {
            message = Render(template, obj, props);
        }

        return new LogEntry(line, time, LevelOf(levelText, obj.ContainsKey("@t")), message, exception, category, props, obj.ToJsonString(JsonPath.Compact));
    }

    private static string? Take(JsonObject obj, string[] keys, HashSet<string> used)
    {
        foreach (var key in keys)
        {
            if (obj.TryGetPropertyValue(key, out var value) && value is not null && value is not JsonObject && value is not JsonArray)
            {
                used.Add(key);
                return ValueText(value);
            }

            if (value is JsonObject or JsonArray && key is "Exception" or "exception" or "error" or "Error" or "exceptionDetail")
            {
                used.Add(key);
                return value.ToJsonString(s_indented);
            }
        }

        return null;
    }

    internal static string ValueText(JsonNode? node) => node switch
    {
        null => "null",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => node.ToJsonString(JsonPath.Compact),
    };

    internal static LogLevel LevelOf(string? text, bool clef)
    {
        if (text is null)
        {
            return clef ? LogLevel.Information : LogLevel.Unknown; // CLEF leaves out @l for Information.
        }

        return text.Trim().ToUpperInvariant() switch
        {
            "VERBOSE" or "TRACE" or "TRC" or "VRB" or "VERB" or "TRCE" or "V" or "VB" or "0" or "FINEST" or "FINER" => LogLevel.Trace,
            "DEBUG" or "DBG" or "DBUG" or "D" or "DE" or "1" or "FINE" => LogLevel.Debug,
            "INFORMATION" or "INFO" or "INF" or "I" or "IN" or "2" or "NOTICE" => LogLevel.Information,
            "WARNING" or "WARN" or "WRN" or "W" or "WN" or "3" => LogLevel.Warning,
            "ERROR" or "ERR" or "EROR" or "FAIL" or "E" or "ER" or "4" or "SEVERE" => LogLevel.Error,
            "FATAL" or "CRITICAL" or "FTL" or "FATL" or "CRIT" or "CRT" or "F" or "FA" or "5" or "EMERGENCY" or "ALERT" => LogLevel.Fatal,
            _ => LogLevel.Unknown,
        };
    }

    /// <summary>Fills a message template ("User {UserId} paid {Amount:N2}") with the event's properties.</summary>
    public static string Render(string template, JsonObject obj, IReadOnlyList<KeyValuePair<string, string>> props) =>
        Hole().Replace(template, m =>
        {
            if (m.Value.StartsWith("{{", StringComparison.Ordinal))
            {
                return "{";
            }

            if (m.Value.StartsWith("}}", StringComparison.Ordinal))
            {
                return "}";
            }

            var name = m.Groups["name"].Value;
            foreach (var p in props)
            {
                if (p.Key == name)
                {
                    return p.Value;
                }
            }

            return obj[name] is { } direct ? ValueText(direct) : m.Value;
        });

    [GeneratedRegex(@"\{\{|\}\}|\{[@$]?(?<name>[A-Za-z0-9_\.]+)(,[^}:]*)?(:[^}]*)?\}")]
    private static partial Regex Hole();

    /// <summary>The events that fit the filter, in the order they are in.</summary>
    public static List<LogEntry> Filter(IReadOnlyCollection<LogEntry> entries, LogFilter filter)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.Count < 20_000
            ? [.. entries.Where(e => Matches(e, filter))]
            : [.. entries.AsParallel().AsOrdered().Where(e => Matches(e, filter))];
    }

    public static bool Matches(LogEntry entry, LogFilter filter)
    {
        if (!filter.Levels.Contains(entry.Level) || (filter.OnlyExceptions && !entry.HasException))
        {
            return false;
        }

        if (filter.When is { } when && (entry.Timestamp is not { } time || !when.Contains(time)))
        {
            return false;
        }

        if (filter.Pattern is { } pattern && !Fits(entry, pattern))
        {
            return false;
        }

        foreach (var term in filter.Terms)
        {
            var negate = term.StartsWith('-') && term.Length > 1;
            var t = negate ? term[1..] : term;
            var equals = t.IndexOf('=', StringComparison.Ordinal);
            bool hit;
            if (equals > 0)
            {
                // Property=value (value may be partial); also Category=... and Level=...
                // Property==value has to be all of it: OrderId=1 is also 1017, OrderId==1 isn't.
                var key = t[..equals];
                var whole = equals + 1 < t.Length && t[equals + 1] == '=';
                var value = t[(equals + (whole ? 2 : 1))..];
                hit = key.Equals("Category", StringComparison.OrdinalIgnoreCase) || key.Equals("SourceContext", StringComparison.OrdinalIgnoreCase)
                    ? Same(entry.Category)
                    : (key.Equals("File", StringComparison.OrdinalIgnoreCase) && Same(entry.File))
                      || entry.Properties.Any(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && Same(p.Value));

                bool Same(string? text) => whole
                    ? value.Equals(text, StringComparison.OrdinalIgnoreCase)
                    : text?.Contains(value, StringComparison.OrdinalIgnoreCase) == true;
            }
            else
            {
                hit = entry.Message.Contains(t, StringComparison.OrdinalIgnoreCase)
                      || entry.Exception?.Contains(t, StringComparison.OrdinalIgnoreCase) == true
                      || entry.Category?.Contains(t, StringComparison.OrdinalIgnoreCase) == true
                      || entry.Properties.Any(p => p.Value.Contains(t, StringComparison.OrdinalIgnoreCase))
                      || (IsTime(t) && entry.Time.Contains(t, StringComparison.Ordinal));
            }

            if (hit == negate)
            {
                return false;
            }
        }

        return filter.Group is null || filter.Group == LogGroups.KeyOf(entry);
    }

    /// <summary>Could the word be part of a time, such as 14:30 or 2026-12-23? Only then are the times written out to look.</summary>
    private static bool IsTime(string term) => term.Length >= 4 && char.IsDigit(term[0]) && term.AsSpan().ContainsAny(':', '-') && term.All(c => char.IsDigit(c) || c is ':' or '-' or '.');

    private static bool Fits(LogEntry entry, Regex pattern) =>
        pattern.IsMatch(entry.Message)
        || (entry.Exception is not null && pattern.IsMatch(entry.Exception))
        || (entry.Category is not null && pattern.IsMatch(entry.Category))
        || entry.Properties.Any(p => pattern.IsMatch(p.Key + "=" + p.Value));

    /// <summary>Words of a search, where "quoted text" stays one term.</summary>
    public static IEnumerable<string> SplitTerms(string text)
    {
        var sb = new StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (sb.Length > 0)
                {
                    yield return sb.ToString();
                    sb.Clear();
                }

                continue;
            }

            sb.Append(c);
        }

        if (sb.Length > 0)
        {
            yield return sb.ToString();
        }
    }

    /// <summary>All of an event, for the details pane: message, exception, properties and the JSON.</summary>
    public static string Details(LogEntry entry)
    {
        var sb = new StringBuilder();
        sb.Append(entry.Time).Append("  ").Append(entry.Level).AppendLine();
        if (entry.Category is not null)
        {
            sb.AppendLine(entry.Category);
        }

        if (entry.File is not null)
        {
            sb.AppendLine(entry.File);
        }

        sb.AppendLine().AppendLine(entry.Message);
        if (entry.HasException)
        {
            sb.AppendLine().AppendLine(entry.Exception);
        }

        if (entry.Properties.Count > 0)
        {
            sb.AppendLine();
            var width = Math.Min(30, entry.Properties.Max(p => p.Key.Length));
            foreach (var (key, value) in entry.Properties)
            {
                sb.Append(key.PadRight(width)).Append("  ").AppendLine(value);
            }
        }

        if (entry.IsText)
        {
            return sb.ToString().TrimEnd(); // Its lines say nothing that isn't above.
        }

        try
        {
            sb.AppendLine().Append(JsonNode.Parse(entry.Raw)!.ToJsonString(s_indented));
        }
        catch (JsonException)
        {
            sb.AppendLine().Append(entry.Raw);
        }

        return sb.ToString();
    }
}
