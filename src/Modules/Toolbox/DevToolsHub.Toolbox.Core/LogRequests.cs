using System.Collections.Frozen;
using System.Globalization;

namespace DevToolsHub.Toolbox.Core;

/// <summary>One event of a request, and how long it came after the one before it.</summary>
/// <param name="At">Since the first event.</param>
/// <param name="Wait">Since the event before.</param>
/// <param name="From">Where its wait starts in the whole request, 0 to 1.</param>
/// <param name="Share">How much of the whole request its wait is, 0 to 1.</param>
/// <param name="IsLongest">No other wait of the request is longer.</param>
public sealed record LogStep(LogEntry Entry, TimeSpan At, TimeSpan Wait, double From, double Share, bool IsLongest, string AtText, string WaitText);

/// <summary>Everything that a log has of one request, or of one job of a service, oldest first, with the time between the events.</summary>
/// <param name="Title">"GET /orders/42 → 500", or the id its events have in common when they say nothing of HTTP.</param>
/// <param name="Requests">More than one when the same trace went through several, in one app or in more.</param>
public sealed record LogRequest(string Title, IReadOnlyList<LogStep> Steps, TimeSpan Total, int Requests)
{
    private static readonly FrozenSet<string> s_verbs = FrozenSet.ToFrozenSet(["GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "QUERY"], StringComparer.OrdinalIgnoreCase);

    public LogStep? Longest => Steps.FirstOrDefault(s => s.IsLongest);

    /// <summary>"14 events in 1.32 s · 3 requests · 1 error".</summary>
    public string Summary
    {
        get
        {
            var errors = Steps.Count(s => s.Entry.IsBad);
            return $"{Steps.Count:N0} event{(Steps.Count == 1 ? string.Empty : "s")} in {LogRequests.Text(Total, HasOnlySeconds)}"
                + (Requests > 1 ? $" · {Requests:N0} requests" : string.Empty)
                + (errors > 0 ? $" · {errors:N0} error{(errors == 1 ? string.Empty : "s")}" : string.Empty)
                + (Longest is { } longest ? $" · longest wait {longest.WaitText}" : string.Empty);
        }
    }

    /// <summary>The log writes whole seconds: two events in the same one may be almost a second apart.</summary>
    private bool HasOnlySeconds { get; init; }

    /// <summary>The events that have one of the ids (see <see cref="LogRequests.IdsOf"/>); null when none does.</summary>
    public static LogRequest? Of(IReadOnlyCollection<LogEntry> entries, IReadOnlySet<string> ids)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(ids);
        return Of(entries, e => e.IsOfRequest(ids), found => TitleOf(found) ?? found[0].RequestIds().Where(p => ids.Contains(p.Value)).Select(p => $"{p.Key} = {p.Value}").First());
    }

    /// <summary>The events with this value in a property, such as the JobId of a Windows service; null when none has it.</summary>
    public static LogRequest? Of(IReadOnlyCollection<LogEntry> entries, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return Of(entries, e => e.HasProperty(name, value, whole: true), _ => $"{name} = {value}");
    }

    private static LogRequest? Of(IReadOnlyCollection<LogEntry> entries, Func<LogEntry, bool> isOf, Func<IReadOnlyList<LogEntry>, string> title)
    {
        List<LogEntry> found = entries.Count < 20_000
            ? [.. entries.Where(isOf)]
            : [.. entries.AsParallel().AsOrdered().Where(isOf)];
        if (found.Count == 0)
        {
            return null;
        }

        // An event without a time goes with the one before it; the first ones, with the first that has it.
        var keys = LogOrder.Keys(found);
        var first = found.FindIndex(e => e.Timestamp is not null);
        for (var i = 0; i < first; i++)
        {
            keys[i] = keys[first];
        }

        var sorted = LogOrder.ByTime(found, keys);
        Array.Sort(keys);
        var total = keys[^1] - keys[0];
        var seconds = first >= 0 && found.TrueForAll(e => e.Timestamp is null || e.Timestamp.Value.Ticks % TimeSpan.TicksPerSecond == 0);
        var longest = 0;
        for (var i = 1; i < keys.Length; i++)
        {
            longest = Wait(i) > Wait(longest) ? i : longest;
        }

        var steps = new LogStep[keys.Length];
        for (var i = 0; i < steps.Length; i++)
        {
            var (at, wait) = (TimeSpan.FromTicks(keys[i] - keys[0]), TimeSpan.FromTicks(Wait(i)));
            steps[i] = new(sorted[i], at, wait, total == 0 ? 0 : (double)(keys[i] - keys[0] - Wait(i)) / total, total == 0 ? 0 : (double)Wait(i) / total,
                steps.Length > 2 && longest > 0 && i == longest, i == 0 ? "start" : "+" + LogRequests.Text(at, seconds), i == 0 ? string.Empty : LogRequests.Text(wait, seconds));
        }

        return new(title(sorted), steps, TimeSpan.FromTicks(total),
            sorted.Select(e => e.Property("RequestId")).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).Count())
        {
            HasOnlySeconds = seconds,
        };

        long Wait(int i) => i == 0 ? 0 : keys[i] - keys[i - 1];
    }

    /// <summary>What the logging of ASP.NET Core and of Serilog say of a request: its method, its path and how it ended.</summary>
    private static string? TitleOf(IReadOnlyList<LogEntry> entries)
    {
        var method = First(["RequestMethod", "Method", "HttpMethod"], s_verbs.Contains);
        var path = First(["RequestPath", "Path"], p => p.StartsWith('/'));
        var status = entries.Reverse().Select(e => e.Property("StatusCode")).FirstOrDefault(s => s is { Length: 3 } && s.All(char.IsAsciiDigit));
        var title = $"{method?.ToUpperInvariant()} {path}".Trim();
        return title.Length == 0 ? null : status is null ? title : $"{title} → {status}";

        string? First(string[] names, Func<string, bool> fits) =>
            entries.SelectMany(e => names.Select(e.Property)).FirstOrDefault(v => v is not null && fits(v));
    }
}

/// <summary>Tells which request an event is of, by the ids that logs have for it.</summary>
public static class LogRequests
{
    private const int TraceParentLength = 55;

    /// <summary>The first that an event has is the one that says it best. "@tr" is the trace id of Serilog's compact JSON.</summary>
    private static readonly string[] s_names = ["RequestId", "TraceId", "@tr", "trace_id", "TraceIdentifier", "CorrelationId", "request_id", "correlation_id"];
    private static readonly FrozenSet<string> s_all = s_names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The ids of the request that the event is of; none for one that isn't of any.</summary>
    public static IReadOnlyList<string> IdsOf(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return [.. entry.RequestIds().OrderBy(p => Array.FindIndex(s_names, n => n.Equals(p.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Value).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The id that says best which request the event is of; null when none does.</summary>
    public static string? IdOf(LogEntry entry) => IdsOf(entry) is [var id, ..] ? id : null;

    /// <summary>The other properties that name one thing, by how they end: JobId, OrderId, batch_id.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> OtherIdsOf(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return [.. entry.Properties.Where(p => !IsName(p.Key) && (p.Key.EndsWith("Id", StringComparison.Ordinal) || p.Key.EndsWith("ID", StringComparison.Ordinal) || p.Key.EndsWith("_id", StringComparison.Ordinal))
            && p.Value.Length <= 200 && IsId(p.Value)).DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase)];
    }

    public static bool HasId(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.RequestIds().Any();
    }

    /// <summary>"RequestId" and the like.</summary>
    internal static bool IsName(string name) => s_all.Contains(name);

    /// <summary>Some write "null", or a trace id of zeros, when there is no request.</summary>
    internal static bool IsId(ReadOnlySpan<char> value) => value.ContainsAnyExcept("0-") && value is not "null" && !value.IsWhiteSpace();

    /// <summary>The trace id in "00-trace-span-01", which is how it goes from one app to the next; anything else as it is.</summary>
    internal static ReadOnlySpan<char> IdIn(ReadOnlySpan<char> value) =>
        value.Length == TraceParentLength && value[2] == '-' && value[35] == '-' && value[52] == '-' ? value[3..35] : value;

    /// <summary>"85 ms", "1.32 s", "2 min 05 s".</summary>
    public static string Text(TimeSpan time, bool onlySeconds)
    {
        var text = time.TotalHours >= 1 ? $"{Math.Floor(time.TotalHours):N0} h {time.Minutes:00} min"
            : time.TotalMinutes >= 1 ? $"{time.Minutes} min {time.Seconds:00} s"
            : onlySeconds ? (time == TimeSpan.Zero ? "< 1 s" : $"{time.Seconds} s")
            : time.TotalSeconds >= 10 ? time.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
            : time.TotalSeconds >= 1 ? time.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s"
            : time.TotalMilliseconds is > 0 and < 1 ? "< 1 ms"
            : $"{Math.Floor(time.TotalMilliseconds):0} ms";
        return text;
    }
}
