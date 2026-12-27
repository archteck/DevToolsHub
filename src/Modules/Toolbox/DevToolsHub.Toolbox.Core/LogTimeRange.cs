using System.Globalization;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>
/// The part of a log between two times, as typed: with a date (<c>2026-12-23 14:30</c>, <c>23/12 14:30</c>,
/// <c>yesterday 9:00</c>), counted back from the newest event (<c>-15m</c>), or only a time of day, which then is
/// that time on every day of the log. The end is part of it: until 14:30 has all of that minute.
/// </summary>
/// <param name="From">The first moment, or null.</param>
/// <param name="To">The first moment after it, or null.</param>
/// <param name="ClockFrom">The first time of day, for a range that is the same on every day.</param>
/// <param name="ClockTo">The first time of day after it; before <paramref name="ClockFrom"/> when it goes past midnight.</param>
/// <param name="Text">What was understood, in words.</param>
public sealed partial record LogTimeRange(DateTimeOffset? From, DateTimeOffset? To, TimeSpan? ClockFrom, TimeSpan? ClockTo, string Text)
{
    private static readonly TimeSpan s_day = TimeSpan.FromDays(1);

    /// <summary>The same time on every day, and not one stretch of time.</summary>
    public bool IsDaily => ClockFrom is not null || ClockTo is not null;

    public bool Contains(DateTimeOffset time)
    {
        if ((From is { } from && time < from) || (To is { } to && time >= to))
        {
            return false;
        }

        if (!IsDaily)
        {
            return true;
        }

        var clock = time.ToLocalTime().TimeOfDay;
        return (ClockFrom, ClockTo) switch
        {
            ({ } start, { } end) when start >= end => clock >= start || clock < end,
            var (start, end) => (start is null || clock >= start) && (end is null || clock < end),
        };
    }

    /// <summary>Reads what was typed; no range and no error when both are empty.</summary>
    /// <param name="from">The first moment to show.</param>
    /// <param name="to">The last one.</param>
    /// <param name="newest">The newest event: "-15m" counts back from it, and a date without a year is in its year.</param>
    /// <param name="timeOnly">The log has times and no dates.</param>
    /// <param name="now">For "today" and "yesterday".</param>
    public static (LogTimeRange? Range, string? Error) Parse(string from, string to, DateTimeOffset? newest, bool timeOnly, DateTimeOffset now)
    {
        var last = (newest ?? now).ToLocalTime().DateTime;
        var today = now.ToLocalTime().Date;
        if (!TryPoint(from, last, today, out var start))
        {
            return (null, $"Can't read \"{from.Trim()}\" as a time.");
        }

        if (!TryPoint(to, last, today, out var end))
        {
            return (null, $"Can't read \"{to.Trim()}\" as a time.");
        }

        if (start is null && end is null)
        {
            return (null, null);
        }

        if (timeOnly)
        {
            if (start is { Date: not null, IsRelative: false } || end is { Date: not null, IsRelative: false })
            {
                return (null, "This log has times and no dates: type only the time.");
            }

            end ??= start is { IsRelative: true } ? new Point(null, last.TimeOfDay, TimeSpan.FromTicks(1), true) : null;
            start = start is null ? null : start with { Date = null };
            end = end is null ? null : end with { Date = null };
        }

        if (start?.Date is null && end?.Date is null)
        {
            var until = end?.Clock + end?.Precision;
            var words = Words(start is null ? null : Show(start), end is null ? null : Show(end));
            return (new(null, null, start?.Clock, until >= s_day ? null : until, timeOnly ? words : "every day " + words), null);
        }

        // A time next to a date is on that day, or on the next one when it goes past midnight.
        if (start is { Date: null } && end is { } dated)
        {
            var day = dated.Date!.Value;
            start = start with { Date = start.Clock > (dated.Clock ?? s_day) ? day.AddDays(-1) : day };
        }
        else if (end is { Date: null } && start is { } begun)
        {
            var day = begun.Date!.Value;
            end = end with { Date = end.Clock + end.Precision <= (begun.Clock ?? TimeSpan.Zero) ? day.AddDays(1) : day };
        }

        var first = start is null ? (DateTime?)null : start.Date!.Value + (start.Clock ?? TimeSpan.Zero);
        var after = end is null ? (DateTime?)null : end.Date!.Value + (end.Clock ?? TimeSpan.Zero) + end.Precision;
        if (first >= after)
        {
            return (null, "The start is after the end.");
        }

        return (new(Local(first), Local(after), null, null, Words(start is null ? null : Show(start), end is null ? null : Show(end))), null);
    }

    /// <summary>
    /// Reads one moment, written like the start of a range. Only a time of day is the last time it was that time in the
    /// log, and only a date is where that day starts. No moment and no error when it is empty.
    /// </summary>
    /// <param name="text">What was typed.</param>
    /// <param name="newest">The newest event, in local time.</param>
    /// <param name="timeOnly">The log has times and no dates.</param>
    /// <param name="now">For "today" and "yesterday".</param>
    public static (DateTime? Moment, string? Error) ParseMoment(string text, DateTime newest, bool timeOnly, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryPoint(text, newest, now.ToLocalTime().Date, out var point))
        {
            return (null, $"Can't read \"{text.Trim()}\" as a time.");
        }

        if (point is null)
        {
            return (null, null);
        }

        if (timeOnly && point is { Date: not null, IsRelative: false })
        {
            return (null, "This log has times and no dates: type only the time.");
        }

        var clock = point.Clock ?? TimeSpan.Zero;
        return (point.Date is { } date ? date + clock : clock > newest.TimeOfDay ? newest.Date.AddDays(-1) + clock : newest.Date + clock, null);
    }

    /// <summary>A moment as <see cref="Parse"/> reads it back; without the date for a log that has none.</summary>
    public static string Write(DateTime local, bool timeOnly) =>
        local.ToString((timeOnly ? string.Empty : "yyyy-MM-dd ") + (local.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.fff"), CultureInfo.InvariantCulture);

    private static DateTimeOffset? Local(DateTime? time) => time is { } t ? new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Local)) : null;

    private static string Words(string? from, string? to) => (from, to) switch
    {
        (not null, not null) => $"{from} to {to}",
        (not null, null) => $"from {from}",
        _ => $"until {to}",
    };

    private static string Show(Point point)
    {
        var date = point.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var clock = point.Clock?.ToString(point.Precision >= TimeSpan.FromMinutes(1) ? @"hh\:mm" : @"hh\:mm\:ss", CultureInfo.InvariantCulture);
        return string.Join(' ', new[] { date, clock }.Where(t => t is not null));
    }

    /// <summary>False when the text is no time; true and no point when it is empty.</summary>
    private static bool TryPoint(string text, DateTime newest, DateTime today, out Point? point)
    {
        point = null;
        text = text.Trim();
        if (text.Length == 0)
        {
            return true;
        }

        if (Relative().Match(text) is { Success: true } relative)
        {
            if (!int.TryParse(relative.Groups["n"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n > 100_000)
            {
                return false;
            }

            var moment = newest - (char.ToLowerInvariant(relative.Groups["unit"].Value[0]) switch
            {
                's' => TimeSpan.FromSeconds(n),
                'm' => TimeSpan.FromMinutes(n),
                'h' => TimeSpan.FromHours(n),
                _ => TimeSpan.FromDays(n),
            });
            point = new(moment.Date, moment.TimeOfDay, TimeSpan.FromTicks(1), true);
            return true;
        }

        var match = Moment().Match(text);
        if (!match.Success)
        {
            return false;
        }

        DateTime? date = null;
        if (match.Groups["word"].Success)
        {
            date = match.Groups["word"].Value.StartsWith("t", StringComparison.OrdinalIgnoreCase) ? today : today.AddDays(-1);
        }
        else if (match.Groups["day"].Success)
        {
            var (day, month) = (Number("day"), Number("month"));
            var year = match.Groups["year"].Success ? Number("year") : newest.Year;
            if (!match.Groups["year"].Success && (month, day).CompareTo((newest.Month, newest.Day)) > 0)
            {
                year--; // 30/12 in a log that ends in January.
            }

            if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
            {
                return false;
            }

            date = new DateTime(year, month, day);
        }

        if (!match.Groups["hour"].Success)
        {
            point = new(date, null, s_day, false);
            return true;
        }

        var (hour, minute, second) = (Number("hour"), Number("minute"), Number("second"));
        if (hour > 23 || minute > 59 || second > 59)
        {
            return false;
        }

        var clock = new TimeSpan(hour, minute, second);
        var precision = match.Groups["second"].Success ? TimeSpan.FromSeconds(1) : match.Groups["minute"].Success ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(1);
        if (match.Groups["fraction"] is { Success: true } fraction)
        {
            clock += TimeSpan.FromTicks(long.Parse(fraction.Value.PadRight(7, '0'), CultureInfo.InvariantCulture));
            precision = TimeSpan.FromTicks((long)Math.Pow(10, 7 - fraction.Length));
        }

        point = new(date, clock, precision, false);
        return true;

        int Number(string group) => match.Groups[group] is { Success: true } g ? int.Parse(g.ValueSpan, CultureInfo.InvariantCulture) : 0;
    }

    [GeneratedRegex(@"^-\s*(?<n>\d{1,9})\s*(?<unit>s|sec|m|min|h|d)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Relative();

    [GeneratedRegex(@"^(?=.)(?:(?<word>today|yesterday)|(?<year>\d{4})[-/.](?<month>\d{1,2})[-/.](?<day>\d{1,2})|(?<day>\d{1,2})[-/.](?<month>\d{1,2})(?:[-/.](?<year>\d{4}))?)?(?:(?:^|[ T,]+)(?<hour>\d{1,2})(?:h(?<minute>\d{2})?|:(?<minute>\d{2})(?::(?<second>\d{2})(?:[.,](?<fraction>\d{1,7}))?)?))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Moment();

    /// <param name="Precision">How long what was typed lasts: 14:30 is a minute, a date a day.</param>
    private sealed record Point(DateTime? Date, TimeSpan? Clock, TimeSpan Precision, bool IsRelative);
}
