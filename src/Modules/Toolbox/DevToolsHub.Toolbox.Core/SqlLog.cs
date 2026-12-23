using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>A query that a log says ran.</summary>
/// <param name="Text">What the log says of it, parameters and all, for <see cref="SqlFormatter"/>.</param>
/// <param name="Sql">The query alone.</param>
/// <param name="Time">When, as the log writes it; empty when it doesn't say.</param>
/// <param name="Milliseconds">How long it took; null when the log doesn't say.</param>
public sealed record LoggedQuery(string Text, string Sql, string Time, long? Milliseconds, bool Failed)
{
    public string DurationText => Milliseconds is { } ms ? $"{ms.ToString("N0", CultureInfo.InvariantCulture)} ms" : string.Empty;

    /// <summary>The query in one line, for a list.</summary>
    public string Summary { get; } = SqlLog.OneLine(Sql);
}

/// <summary>Finds the queries in a log: what EF Core writes for each command, and the sp_executesql calls of a SQL Server trace.</summary>
public static partial class SqlLog
{
    private const int MaxSummary = 300;

    /// <summary>The queries of a piece of log, in its order. Empty when there are none, or the text isn't a log.</summary>
    public static IReadOnlyList<LoggedQuery> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var entries = EfEntry().Matches(text);
        if (entries.Count > 0)
        {
            var found = new List<LoggedQuery>();
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var start = entry.Index + entry.Length;
                var end = i + 1 < entries.Count ? entries[i + 1].Index : text.Length;
                var sql = text[start..end];

                // The query goes on until the log has something else to say.
                if (NextEntry().Match(sql) is { Success: true } next)
                {
                    sql = sql[..next.Index];
                }

                var lineStart = entry.Index == 0 ? 0 : text.LastIndexOf('\n', entry.Index - 1) + 1;
                var time = Time().Match(text, lineStart, entry.Index - lineStart);
                if (!time.Success && lineStart > 1)
                {
                    // The console logger has a line of its own for the level, and maybe the time.
                    var before = text.LastIndexOf('\n', lineStart - 2) + 1;
                    time = Time().Match(text, before, lineStart - before);
                }

                sql = Dedent(sql);
                found.Add(new(entry.Value + "\n" + sql, sql, time.Value, Duration(entry.Groups["ms"].Value), entry.Groups["failed"].Success));
            }

            return found;
        }

        var calls = ExecuteCall().Matches(text);
        return [.. calls.Select((call, i) => BatchEnd().Replace(text[call.Index..(i + 1 < calls.Count ? calls[i + 1].Index : text.Length)], string.Empty).Trim())
            .Select(call => new LoggedQuery(call, ExecutedSql().Match(call) is { Success: true } sql ? sql.Groups["sql"].Value.Replace("''", "'", StringComparison.Ordinal) : call, string.Empty, null, false))];
    }

    /// <summary>The query that EF Core ran in this event; null for any other event.</summary>
    public static LoggedQuery? Of(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Asked of every event of a log that may have a million.
        if (!entry.Message.Contains("DbCommand", StringComparison.Ordinal))
        {
            return null;
        }

        // A JSON log has the pieces, written as they were; its message may have them in quotes.
        if (Property("commandText") is { Length: > 0 } sql)
        {
            var failed = entry.Message.StartsWith("Failed", StringComparison.Ordinal);
            return new($"{(failed ? "Failed executing" : "Executed")} DbCommand ({Property("elapsed")}ms) [Parameters=[{Property("parameters")}], CommandType='{Property("commandType") ?? "Text"}', CommandTimeout='{Property("commandTimeout") ?? "30"}']\n{sql}",
                sql, entry.Time, Duration(Property("elapsed") ?? string.Empty), failed);
        }

        return EfEntry().Match(entry.Message) is { Success: true } match && Dedent(entry.Message[(match.Index + match.Length)..]) is { Length: > 0 } text
            ? new(match.Value + "\n" + text, text, entry.Time, Duration(match.Groups["ms"].Value), match.Groups["failed"].Success)
            : null;

        string? Property(string name) => entry.Properties.FirstOrDefault(p => p.Key == name).Value;
    }

    /// <summary>The query without what changes from one run to the next: its values, how many there are in a list, and the spaces.</summary>
    public static string ShapeOf(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var shape = Literal().Replace(sql, m => m.Groups["name"].Success ? m.Value : "?");
        shape = ParameterNumber().Replace(shape, "@p");
        return Spaces().Replace(ValueList().Replace(shape, "(?)"), " ").Trim();
    }

    internal static string OneLine(string sql)
    {
        var line = Spaces().Replace(sql.Length > MaxSummary * 4 ? sql[..(MaxSummary * 4)] : sql, " ").Trim();
        return line.Length > MaxSummary ? line[..MaxSummary] + "…" : line;
    }

    /// <summary>EF Core writes whole milliseconds, with the thousands apart as the culture of the app wants.</summary>
    private static long? Duration(string text) =>
        long.TryParse(string.Concat(text.Where(char.IsAsciiDigit)), NumberStyles.None, CultureInfo.InvariantCulture, out var ms) ? ms : null;

    /// <summary>The console logger puts spaces before every line.</summary>
    private static string Dedent(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Trim('\n').TrimEnd().Split('\n');
        var indent = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart(' ').Length).DefaultIfEmpty().Min();
        return string.Join('\n', lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart()));
    }

    [GeneratedRegex(@"(?:Executed|(?<failed>Failed executing)|Executing) DbCommand (?:\((?<ms>[^()\r\n]*?)\s?ms\) )?\[Parameters=\[.*?\], CommandType='[^'\r\n]*', CommandTimeout='[^'\r\n]*'\]", RegexOptions.Singleline)]
    private static partial Regex EfEntry();

    // A line that starts with a date, a time or a level: "2026-12-23 14:30", "[14:30:02 INF]", "info: Microsoft...", "{"@t":...".
    [GeneratedRegex(@"^[ \t]*(?:[\[(]?\d{4}-\d\d-\d\d[T ]|[\[(]?\d{1,2}[/.]\d{1,2}[/.]\d{2,4} \d|[\[(]?\d{1,2}:\d\d:\d\d|(?:trce|dbug|info|warn|fail|crit): |[\[(](?:VRB|DBG|INF|WRN|ERR|FTL)\b|\{""@?[A-Za-z]+"":)", RegexOptions.Multiline)]
    private static partial Regex NextEntry();

    [GeneratedRegex(@"(?:\d{4}-\d\d-\d\d[T ])?\d{1,2}:\d\d:\d\d(?:[.,]\d+)?")]
    private static partial Regex Time();

    [GeneratedRegex(@"^[ \t]*exec(?:ute)?\s+(?:sys\.)?sp_executesql\s+N'", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex ExecuteCall();

    [GeneratedRegex(@"sp_executesql\s+N'(?<sql>(?:[^']|'')*)'", RegexOptions.IgnoreCase)]
    private static partial Regex ExecutedSql();

    [GeneratedRegex(@"^[ \t]*go[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex BatchEnd();

    // Names in [brackets] or "quotes", and words with a digit in them, stay as they are.
    [GeneratedRegex(@"(?<name>\[[^\]]*\]|""[^""]*"")|N?'(?:[^']|'')*'|(?<name>@?[A-Za-z_][\w$#@]*)|\b\d+(?:\.\d+)?\b")]
    private static partial Regex Literal();

    // @__id_0, @p12
    [GeneratedRegex(@"@p\d+\b")]
    private static partial Regex ParameterNumber();

    [GeneratedRegex(@"\(\s*(?:\?|@\w+)(?:\s*,\s*(?:\?|@\w+))*\s*\)")]
    private static partial Regex ValueList();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>The runs of one query in a log.</summary>
/// <param name="Slowest">The event of the run that took the longest.</param>
/// <param name="Burst">The most times it ran in one request, or in one second when the log doesn't say which request.</param>
/// <param name="IsByRequest">What <paramref name="Burst"/> counted.</param>
public sealed record QueryGroup(string Key, string Summary, int Count, int Failed, long TotalMilliseconds, long SlowestMilliseconds, LogEntry Slowest, int Burst, bool IsByRequest)
{
    /// <summary>From here on, the same query again and again is a query in a loop more often than not.</summary>
    public const int BurstFrom = 10;

    public string CountText => Count.ToString("N0", CultureInfo.InvariantCulture);

    public string TotalText => $"{TotalMilliseconds.ToString("N0", CultureInfo.InvariantCulture)} ms";

    public string SlowestText => $"{SlowestMilliseconds.ToString("N0", CultureInfo.InvariantCulture)} ms";

    public bool IsRepeated => Burst >= BurstFrom;

    public string BurstText => $"{Burst:N0}× in 1 {(IsByRequest ? "request" : "s")}";

    public string BurstTip => $"It ran {Burst:N0} times in {(IsByRequest ? "a single request" : "the same second")}. That is often a query inside a loop (N+1): Include, or one query for all the ids, usually does it in one go.";

    public bool HasFailed => Failed > 0;

    public string FailedText => $"{Failed:N0} failed";
}

public static class LogQueries
{
    private static readonly string[] s_requestKeys = ["RequestId", "TraceId", "@tr", "TraceIdentifier", "CorrelationId", "trace_id"];

    /// <summary>The queries of the events, the ones that took the most time in all first.</summary>
    public static IReadOnlyList<QueryGroup> Of(IReadOnlyList<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var keys = LogOrder.Keys(entries);
        var groups = new Dictionary<string, List<(LogEntry Entry, LoggedQuery Query, long Time)>>(StringComparer.Ordinal);
        for (var i = 0; i < entries.Count; i++)
        {
            if (SqlLog.Of(entries[i]) is not { } query)
            {
                continue;
            }

            var key = SqlLog.ShapeOf(query.Sql);
            if (!groups.TryGetValue(key, out var runs))
            {
                groups[key] = runs = [];
            }

            runs.Add((entries[i], query, keys[i]));
        }

        return [.. groups.Select(g =>
            {
                var slowest = g.Value.MaxBy(r => r.Query.Milliseconds ?? 0);
                var (burst, byRequest) = Burst(g.Value);
                return new QueryGroup(g.Key, slowest.Query.Summary, g.Value.Count, g.Value.Count(r => r.Query.Failed), g.Value.Sum(r => r.Query.Milliseconds ?? 0),
                    slowest.Query.Milliseconds ?? 0, slowest.Entry, burst, byRequest);
            })
            .OrderByDescending(g => g.TotalMilliseconds).ThenByDescending(g => g.Count)];
    }

    private static (int Count, bool ByRequest) Burst(List<(LogEntry Entry, LoggedQuery Query, long Time)> runs)
    {
        var requests = runs.Select(r => RequestOf(r.Entry)).ToList();
        if (requests.TrueForAll(r => r is not null))
        {
            return (requests.CountBy(r => r!).Max(r => r.Value), true);
        }

        var times = runs.Where(r => r.Entry.Timestamp is not null).Select(r => r.Time).Order().ToList();
        var most = 0;
        for (int first = 0, last = 0; last < times.Count; last++)
        {
            while (times[last] - times[first] >= TimeSpan.TicksPerSecond)
            {
                first++;
            }

            most = Math.Max(most, last - first + 1);
        }

        return (most, false);
    }

    private static string? RequestOf(LogEntry entry) =>
        s_requestKeys.Select(k => entry.Properties.FirstOrDefault(p => p.Key == k).Value).FirstOrDefault(v => !string.IsNullOrEmpty(v));
}
