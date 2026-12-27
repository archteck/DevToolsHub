using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>A request that a log says an app answered.</summary>
/// <param name="Endpoint">"GET /api/orders/{id}"; see <see cref="LogEndpoints.ShapeOf"/>.</param>
/// <param name="Status">What it was answered with; null when the log doesn't say.</param>
/// <param name="Milliseconds">How long it took; null when the log doesn't say, or for a WebSocket, which is open for as long as the page is.</param>
/// <param name="IsFromHost">Said by ASP.NET Core itself, and not by the request logging of the app.</param>
public sealed record LoggedRequest(string Endpoint, int? Status, double? Milliseconds, bool IsFromHost);

/// <summary>The requests of one endpoint.</summary>
/// <param name="Failed">How many were answered with 500 or another 5xx.</param>
/// <param name="Average">In milliseconds, of the ones that say how long they took; null when none does.</param>
/// <param name="Slowest">In milliseconds.</param>
/// <param name="SlowestEntry">The event of the one that took the longest.</param>
/// <param name="Statuses">"200: 40, 404: 2, 500: 1".</param>
public sealed record EndpointGroup(string Endpoint, int Count, int Failed, double? Average, double? Slowest, LogEntry SlowestEntry, string Statuses)
{
    public string CountText => Count.ToString("N0", CultureInfo.InvariantCulture);

    public string FailedText => Failed.ToString("N0", CultureInfo.InvariantCulture);

    public bool HasFailed => Failed > 0;

    public string AverageText => Text(Average);

    public string SlowestText => Text(Slowest);

    private static string Text(double? milliseconds) => milliseconds is { } ms ? ms.ToString(ms < 10 ? "0.#" : "N0", CultureInfo.InvariantCulture) + " ms" : string.Empty;
}

public enum EndpointSort
{
    Average,
    Slowest,
    Count,
    Failed,
}

/// <summary>Finds the requests in a log and how long they took: what ASP.NET Core and Serilog's request logging write when each one ends.</summary>
public static partial class LogEndpoints
{
    private const int SwitchingProtocols = 101;

    /// <summary>The digits from which a part of a path is an id: "v2" and "oauth2" aren't.</summary>
    private const int IdDigits = 3;

    /// <summary>The endpoints of the events, the ones that take the longest first.</summary>
    public static IReadOnlyList<EndpointGroup> Of(IReadOnlyList<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var groups = new Dictionary<string, List<(LogEntry Entry, LoggedRequest Request)>>(StringComparer.OrdinalIgnoreCase);
        var open = new Dictionary<(string?, string, int?, string?), Queue<(bool IsFromHost, long Time)>>();
        var keys = LogOrder.Keys(entries);
        for (var i = 0; i < keys.Length; i++)
        {
            var entry = entries[i];
            if (Read(entry) is not { } request || IsSaidTwice(entry, request, keys[i]))
            {
                continue;
            }

            if (!groups.TryGetValue(request.Endpoint, out var found))
            {
                groups[request.Endpoint] = found = [];
            }

            found.Add((entry, request));
        }

        return Sort(groups.Select(g => Group(g.Value)), EndpointSort.Average);

        // An app with Serilog's request logging may have the event of ASP.NET Core too: the same request, right after.
        bool IsSaidTwice(LogEntry entry, LoggedRequest request, long time)
        {
            var key = (entry.File, request.Endpoint.ToUpperInvariant(), request.Status, entry.Property("RequestId"));
            if (!open.TryGetValue(key, out var others))
            {
                open[key] = others = [];
            }

            while (others.TryPeek(out var old) && Math.Abs(time - old.Time) > TimeSpan.TicksPerSecond)
            {
                others.Dequeue();
            }

            if (others.TryPeek(out var other) && other.IsFromHost != request.IsFromHost)
            {
                others.Dequeue();
                return true;
            }

            others.Enqueue((request.IsFromHost, time));
            return false;
        }
    }

    /// <summary>The highest first.</summary>
    public static IReadOnlyList<EndpointGroup> Sort(IEnumerable<EndpointGroup> groups, EndpointSort by) =>
    [
        .. groups.OrderByDescending(g => by switch
        {
            EndpointSort.Slowest => g.Slowest ?? -1,
            EndpointSort.Count => g.Count,
            EndpointSort.Failed => g.Failed,
            _ => g.Average ?? -1,
        }).ThenByDescending(g => g.Count).ThenBy(g => g.Endpoint, StringComparer.OrdinalIgnoreCase),
    ];

    private static EndpointGroup Group(List<(LogEntry Entry, LoggedRequest Request)> found)
    {
        var slowest = found.MaxBy(f => f.Request.Milliseconds ?? -1);
        return new(found[0].Request.Endpoint, found.Count, found.Count(f => f.Request.Status is >= 500 and < 600), found.Average(f => f.Request.Milliseconds), slowest.Request.Milliseconds,
            slowest.Entry, string.Join(", ", found.Where(f => f.Request.Status is not null).CountBy(f => f.Request.Status!.Value).OrderBy(s => s.Key).Select(s => $"{s.Key}: {s.Value:N0}")));
    }

    /// <summary>The request that this event says ended; null for any other event.</summary>
    public static LoggedRequest? Read(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // Asked of every event of a log that may have a million.
        if (!entry.MayEndRequest)
        {
            return null;
        }

        // What an app asks of others looks the same, and is inside a request of its own.
        if (entry.Category?.StartsWith("System.Net.Http.", StringComparison.Ordinal) == true)
        {
            return null;
        }

        var message = entry.Message;
        var isFromHost = message.StartsWith("Request finished", StringComparison.Ordinal);
        var match = isFromHost ? HostMessage().Match(message) : SerilogMessage().Match(message);
        var method = First("RequestMethod", "Method", "HttpMethod") ?? Said("method");
        var path = isFromHost && entry.Property("Path") is { Length: > 0 } own ? entry.Property("PathBase") + own : First("RequestPath", "Path") ?? PathOf(Said("path"));
        var status = int.TryParse(First("StatusCode") ?? Said("status"), NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : (int?)null;
        var time = Milliseconds(First("ElapsedMilliseconds", "Elapsed") ?? Said("ms"));

        // An event of the app's own has to say it all to be a request that ended.
        return path is null || !path.StartsWith('/') || (!match.Success && !isFromHost && (status is null || time is null)) ? null
            : new($"{method?.ToUpperInvariant()} {ShapeOf(path)}".TrimStart(), status, status == SwitchingProtocols ? null : time, isFromHost);

        string? First(params ReadOnlySpan<string> names)
        {
            foreach (var name in names)
            {
                if (entry.Property(name) is { Length: > 0 } value && value != "null")
                {
                    return value;
                }
            }

            return null;
        }

        string? Said(string name) => match.Groups[name] is { Success: true } group ? group.Value : null;
    }

    /// <summary>The path without its ids and its query: "/api/orders/1017/lines?page=2" is "/api/orders/{id}/lines".</summary>
    public static string ShapeOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var end = path.IndexOfAny(['?', '#']);
        var parts = (end < 0 ? path : path[..end]).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var shape = new StringBuilder();
        foreach (var part in parts)
        {
            var digits = part.Count(char.IsAsciiDigit);
            shape.Append('/').Append(digits == part.Length || digits >= IdDigits || Guid.TryParse(part, out _) ? "{id}" : part);
        }

        return shape.Length == 0 ? "/" : shape.ToString();
    }

    /// <summary>ASP.NET Core writes the whole address.</summary>
    private static string? PathOf(string? address)
    {
        if (address is null || address.StartsWith('/'))
        {
            return address;
        }

        var host = address.IndexOf("://", StringComparison.Ordinal);
        var path = host < 0 ? -1 : address.IndexOf('/', host + 3);
        return host < 0 ? null : path < 0 ? "/" : address[path..];
    }

    /// <summary>A number with a point or a comma, as the culture of the app wants.</summary>
    private static double? Milliseconds(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var last = text.LastIndexOfAny(['.', ',']);
        var number = last < 0 ? text : string.Concat(text[..last].Where(char.IsAsciiDigit)) + "." + text[(last + 1)..];
        return double.TryParse(number, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var ms) ? ms : null;
    }

    // "Request finished HTTP/2 GET https://localhost/api/orders/42 - 200 - application/json 12.3456ms", with the type and the length of
    // what was sent before the status until .NET 7; and "Request finished in 12.3456ms 200 application/json" until .NET Core 3.1.
    [GeneratedRegex(@"^Request finished (?:in (?<ms>[\d.,]+)ms (?<status>\d{3})\b|HTTP/\S+ (?<method>[A-Za-z]+) (?<path>\S+)(?:.* - (?<status>\d{3}) )?(?:.* )?(?<ms>[\d.,]+)ms)")]
    private static partial Regex HostMessage();

    // "HTTP GET /api/orders/42 responded 200 in 12.3456 ms"; the values are in quotes without :lj in the template.
    [GeneratedRegex(@"\bHTTP ""?(?<method>[A-Za-z]+)""? ""?(?<path>/[^""\r\n]*?)""? responded (?<status>\d{3}) in (?<ms>[\d.,]+)")]
    private static partial Regex SerilogMessage();
}
