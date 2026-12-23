using System.Globalization;

namespace DevToolsHub.Toolbox.Core;

/// <summary>An hour of a day; <see cref="Strength"/> is how many errors it had next to the worst hour, 0 to 1.</summary>
public sealed record LogHour(DateTime Start, int Events, int Errors, double Strength, bool HasDate)
{
    public string Tip
    {
        get
        {
            var day = HasDate ? Start.ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture) : string.Empty;
            var count = Events == 0 ? "no events" : $"{Errors:N0} error{(Errors == 1 ? string.Empty : "s")} in {Events:N0} event{(Events == 1 ? string.Empty : "s")}";
            return $"{day}{Start:HH}:00 to {Start:HH}:59: {count}";
        }
    }

    public bool IsEmpty => Events == 0;

    /// <summary>How dark its square is: a single error still shows next to an hour with thousands.</summary>
    public double Shade => Errors == 0 ? 0 : 0.2 + (0.8 * Strength);
}

public sealed record LogDay(DateTime Day, string Name, int Events, int Errors, int Warnings, IReadOnlyList<LogHour> Hours);

/// <summary>An error that is in the log, once or many times.</summary>
/// <param name="Group">Its events.</param>
/// <param name="Days">On how many days it happened.</param>
/// <param name="IsNew">Only on the last day, in a log that has more days.</param>
public sealed record LogProblem(LogGroup Group, int Days, bool IsNew)
{
    public string When => (Group.First.Time, Group.Last.Time) is var (first, last) && first == last ? first : $"{first} → {last}";
}

/// <summary>What a log says at a glance: how each day went, hour by hour, and which errors it has.</summary>
public sealed record LogOverview(IReadOnlyList<LogDay> Days, IReadOnlyList<LogProblem> Problems)
{
    public int NewProblems => Problems.Count(p => p.IsNew);

    public static LogOverview Of(IReadOnlyList<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var keys = LogOrder.Keys(entries);
        var days = new SortedDictionary<long, (int[] Events, int[] Errors, int Warnings)>();
        var problemDays = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        var bad = new List<LogEntry>();
        for (var i = 0; i < keys.Length; i++)
        {
            var entry = entries[i];
            if (entry.IsBad)
            {
                bad.Add(entry);
            }

            if (entry.Timestamp is null)
            {
                continue;
            }

            var day = keys[i] / TimeSpan.TicksPerDay;
            var hour = (int)(keys[i] % TimeSpan.TicksPerDay / TimeSpan.TicksPerHour);
            var counts = days.TryGetValue(day, out var found) ? found : (new int[24], new int[24], 0);
            counts.Item1[hour]++;
            if (entry.IsBad)
            {
                counts.Item2[hour]++;
                var key = LogGroups.KeyOf(entry);
                if (!problemDays.TryGetValue(key, out var on))
                {
                    problemDays[key] = on = [];
                }

                on.Add(day);
            }

            counts.Item3 += entry.IsWarning ? 1 : 0;
            days[day] = counts;
        }

        var worst = days.Values.SelectMany(d => d.Errors).DefaultIfEmpty().Max();
        var timeOnly = entries.Count > 0 && entries[0].IsTimeOnly;
        var last = days.Count > 1 ? days.Keys.Last() : -1;
        var firstDay = days.Count > 0 ? days.Keys.First() : 0;
        return new(
            [.. days.Reverse().Select(d => Day(d.Key, d.Value))],
            [.. LogGroups.Of(bad).Select(g => problemDays.TryGetValue(g.Key, out var on) ? new LogProblem(g, on.Count, on.Count == 1 && on.Contains(last)) : new LogProblem(g, 0, false))
                .OrderByDescending(p => p.IsNew)]);

        LogDay Day(long number, (int[] Events, int[] Errors, int Warnings) counts)
        {
            var start = new DateTime(number * TimeSpan.TicksPerDay);
            return new(start, timeOnly ? $"Day {number - firstDay + 1}" : start.ToString("ddd yyyy-MM-dd", CultureInfo.InvariantCulture),
                counts.Events.Sum(), counts.Errors.Sum(), counts.Warnings,
                [.. counts.Events.Select((n, h) => new LogHour(start.AddHours(h), n, counts.Errors[h], worst == 0 ? 0 : (double)counts.Errors[h] / worst, !timeOnly))]);
        }
    }
}
