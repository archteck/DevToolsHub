using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DevToolsHub.Toolbox.Core;

namespace DevToolsHub.Repos.Core;

/// <summary>One time Dependabot looks for updates. <see cref="At"/> is null when GitHub picks the time of that day.</summary>
public sealed record DependabotRun(DateOnly Day, DateTimeOffset? At);

/// <summary>The <c>schedule</c> of an entry of dependabot.yml, in words and as dates.</summary>
public sealed record DependabotSchedule(string? Interval, string? Day = null, string? Time = null, string? TimeZone = null, string? Cron = null)
{
    public static IReadOnlyList<string> Intervals { get; } = ["daily", "weekly", "monthly", "quarterly", "semiannually", "yearly", "cron"];

    public static IReadOnlyList<string> Days { get; } = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    public static DependabotSchedule From(JsonNode? node)
    {
        string? Text(string key) => (node as JsonObject)?[key] is JsonValue v ? (v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString()) : null;
        return new(Text("interval")?.ToLowerInvariant(), Text("day")?.ToLowerInvariant(), Text("time"), Text("timezone"), Text("cronjob"));
    }

    /// <summary>Why the dates can't be worked out, in one sentence; null when they can.</summary>
    public string? Problem
    {
        get
        {
            if (Interval is null)
            {
                return "It has no schedule: choose how often it runs.";
            }

            if (!Intervals.Contains(Interval))
            {
                return $"\"{Interval}\" isn't an interval Dependabot knows ({string.Join(", ", Intervals)}).";
            }

            if (Interval == "weekly" && Day is not null && !Days.Contains(Day))
            {
                return $"\"{Day}\" isn't a day of the week in English (monday to sunday).";
            }

            if (Interval == "cron")
            {
                return string.IsNullOrWhiteSpace(Cron) ? "The cron interval needs a cronjob, such as 0 9 * * 1."
                    : ParseCron() is null ? $"The dates of \"{Cron}\" can't be shown here. Five fields work: minute hour day month weekday." : null;
            }

            if (Time is not null && ParseTime() is null)
            {
                return $"\"{Time}\" isn't a time: write it as \"09:00\", in quotes.";
            }

            return Zone() is null ? $"\"{TimeZone}\" isn't a time zone name (such as Europe/Lisbon)." : null;
        }
    }

    /// <summary>"Every Monday at 09:00 (Europe/Lisbon)".</summary>
    public string Describe()
    {
        if (Problem is { } problem)
        {
            return problem;
        }

        var when = Interval switch
        {
            "daily" => "Every weekday, Monday to Friday",
            "weekly" => "Every " + Title(Day ?? "monday"),
            "monthly" => "On the 1st of every month",
            "quarterly" => "Every 3 months, on the 1st of January, April, July and October",
            "semiannually" => "Every 6 months, on the 1st of January and July",
            "yearly" => "Once a year, on the 1st of January",
            _ => ParseCron()!.Describe(),
        };
        return Interval == "cron" ? $"{when} ({TimeZone ?? "UTC"})"
            : ParseTime() is { } time ? string.Create(CultureInfo.InvariantCulture, $"{when} at {time:HH\\:mm} ({TimeZone ?? "UTC"})")
            : when + ", at a time GitHub picks";
    }

    /// <summary>The runs after <paramref name="from"/> and before <paramref name="to"/>, in order; days are those of <paramref name="zone"/>.</summary>
    public IReadOnlyList<DependabotRun> Between(DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (Problem is not null)
        {
            return [];
        }

        var own = Zone()!;
        var runs = new List<DependabotRun>();
        var start = TimeZoneInfo.ConvertTime(from, own).DateTime;
        if (Interval == "cron")
        {
            var cron = ParseCron()!;
            while (runs.Count < 2000 && cron.Next(start, 50) is { Count: > 0 } next)
            {
                foreach (var local in next)
                {
                    if (!Add(local))
                    {
                        return runs;
                    }
                }

                start = next[^1];
            }

            return runs;
        }

        var time = ParseTime();
        if (time is null)
        {
            // No time to convert: the day is the one written in the file.
            var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to, zone).DateTime);
            for (var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime); day < last; day = day.AddDays(1))
            {
                if (Matches(day))
                {
                    runs.Add(new DependabotRun(day, null));
                }
            }

            return runs;
        }

        for (var day = DateOnly.FromDateTime(start); ; day = day.AddDays(1))
        {
            var local = day.ToDateTime(time.Value);
            if (new DateTimeOffset(local, TimeSpan.Zero) > to.AddDays(2) || (Matches(day) && !Add(local)))
            {
                return runs;
            }
        }

        bool Add(DateTime local)
        {
            // The hour that daylight saving skips runs an hour later.
            var valid = own.IsInvalidTime(local) ? local.AddHours(1) : local;
            var at = TimeZoneInfo.ConvertTime(new DateTimeOffset(valid, own.GetUtcOffset(valid)), zone);
            if (at >= to)
            {
                return false;
            }

            if (at > from)
            {
                runs.Add(new DependabotRun(DateOnly.FromDateTime(at.DateTime), at));
            }

            return true;
        }
    }

    private bool Matches(DateOnly day) => Interval switch
    {
        "daily" => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        "weekly" => string.Equals(day.DayOfWeek.ToString(), Day ?? "monday", StringComparison.OrdinalIgnoreCase),
        "monthly" => day.Day == 1,
        "quarterly" => day.Day == 1 && day.Month % 3 == 1,
        "semiannually" => day.Day == 1 && day.Month % 6 == 1,
        "yearly" => day is { Day: 1, Month: 1 },
        _ => false,
    };

    private TimeOnly? ParseTime() =>
        TimeOnly.TryParseExact(Time, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    private CronExpression? ParseCron() => CronExpression.Parse(Cron).Cron is { HasSeconds: false } cron && Zone() is not null ? cron : null;

    private TimeZoneInfo? Zone() =>
        string.IsNullOrEmpty(TimeZone) ? TimeZoneInfo.Utc : TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone, out var zone) ? zone : null;

    private static string Title(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}
