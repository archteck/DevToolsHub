using System.Globalization;
using System.Text;

namespace DevToolsHub.Toolbox.Core;

/// <summary>
/// A cron expression: 5 fields (minute hour day month weekday), 6 with seconds first (Hangfire, NCrontab, Quartz), or
/// 7 with the year last (Quartz). Supports * , - / names (JAN, MON), ?, L, W and # for days, and the
/// @hourly/@daily/@weekly/@monthly/@yearly macros. Quartz counts the days of the week from 1 (Sunday), the others from 0.
/// </summary>
public sealed class CronExpression
{
    private static readonly string[] s_months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];
    private static readonly string[] s_days = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];
    private static readonly string[] s_dayNames = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    private static readonly string[] s_monthNames = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames;

    private const int FirstYear = 1970;
    private const int LastYear = 2099;

    private readonly Field _seconds, _minutes, _hours, _months, _years;
    private readonly DayField _days, _weekdays;

    private CronExpression(bool hasSeconds, bool isQuartz, Field seconds, Field minutes, Field hours, DayField days, Field months, DayField weekdays, Field years)
    {
        HasSeconds = hasSeconds;
        IsQuartz = isQuartz;
        (_seconds, _minutes, _hours, _days, _months, _weekdays, _years) = (seconds, minutes, hours, days, months, weekdays, years);
    }

    public bool HasSeconds { get; }

    /// <summary>Written for Quartz: it has a year, or seconds and a "?" for one of the days, which Quartz asks for.</summary>
    public bool IsQuartz { get; }

    /// <summary>The days of the week are numbers, which don't mean the same everywhere.</summary>
    public bool HasNumberedWeekdays { get; private init; }

    public static (CronExpression? Cron, string? Error) Parse(string? text)
    {
        var input = (text ?? string.Empty).Trim();
        input = input.ToLowerInvariant() switch
        {
            "@yearly" or "@annually" => "0 0 1 1 *",
            "@monthly" => "0 0 1 * *",
            "@weekly" => "0 0 * * 0",
            "@daily" or "@midnight" => "0 0 * * *",
            "@hourly" => "0 * * * *",
            _ => input,
        };

        var parts = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (5 or 6 or 7))
        {
            return (null, "A cron expression has 5 fields (minute hour day month weekday), 6 with seconds first, or 7 with the year last (Quartz).");
        }

        var hasSeconds = parts.Length > 5;
        var quartz = parts.Length == 7 || (hasSeconds && (parts[3] == "?" || parts[5] == "?"));
        var offset = hasSeconds ? 1 : 0;
        try
        {
            var seconds = hasSeconds ? Field.Parse(parts[0], 0, 59, null, "seconds") : Field.Single(0);
            var minutes = Field.Parse(parts[offset], 0, 59, null, "minute");
            var hours = Field.Parse(parts[offset + 1], 0, 23, null, "hour");
            var days = DayField.ParseDays(parts[offset + 2]);
            var months = Field.Parse(parts[offset + 3], 1, 12, s_months, "month", nameBase: 1);
            var weekdays = DayField.ParseWeekdays(parts[offset + 4], quartz);
            var years = parts.Length == 7 ? Field.Parse(parts[6], FirstYear, LastYear, null, "year") : Field.Parse("*", FirstYear, LastYear, null, "year");
            return (new CronExpression(hasSeconds, quartz, seconds, minutes, hours, days, months, weekdays, years)
            {
                HasNumberedWeekdays = parts[offset + 4].Split('/')[0].Split('#')[0].Any(char.IsDigit),
            }, null);
        }
        catch (FormatException ex)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>The next times after <paramref name="after"/>, in its time zone offset's local clock.</summary>
    public IReadOnlyList<DateTime> Next(DateTime after, int count)
    {
        var list = new List<DateTime>(count);
        var t = after.AddTicks(-(after.Ticks % TimeSpan.TicksPerSecond)).AddSeconds(1);
        var limit = _years.IsAny ? after.AddYears(5) : new DateTime(Math.Max(after.Year, _years.Values[^1]) + 1, 1, 1, 0, 0, 0, after.Kind);
        while (list.Count < count && t < limit)
        {
            if (!_years.IsAny && !_years.Values.Contains(t.Year))
            {
                t = new DateTime(t.Year + 1, 1, 1, 0, 0, 0, t.Kind);
                continue;
            }

            if (!_months.Values.Contains(t.Month))
            {
                t = new DateTime(t.Year, t.Month, 1, 0, 0, 0, t.Kind).AddMonths(1);
                continue;
            }

            if (!DayMatches(t))
            {
                t = t.Date.AddDays(1);
                continue;
            }

            if (!_hours.Values.Contains(t.Hour))
            {
                t = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind).AddHours(1);
                continue;
            }

            if (!_minutes.Values.Contains(t.Minute))
            {
                t = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Kind).AddMinutes(1);
                continue;
            }

            if (!_seconds.Values.Contains(t.Second))
            {
                t = t.AddSeconds(1);
                continue;
            }

            list.Add(t);
            t = t.AddSeconds(1);
        }

        return list;
    }

    /// <summary>How many times it runs in each hour of a day (24 numbers).</summary>
    public IReadOnlyList<int> RunsByHour(DateTime day)
    {
        var runs = new int[24];
        if ((_years.IsAny || _years.Values.Contains(day.Year)) && _months.Values.Contains(day.Month) && DayMatches(day))
        {
            foreach (var hour in _hours.Values)
            {
                runs[hour] = _minutes.Values.Count * _seconds.Values.Count;
            }
        }

        return runs;
    }

    // Like Vixie cron: when both day of month and day of week are restricted, either one matches.
    private bool DayMatches(DateTime t)
    {
        var dom = _days.Matches(t);
        var dow = _weekdays.Matches(t);
        return (_days.IsAny, _weekdays.IsAny) switch
        {
            (true, true) => true,
            (true, false) => dow,
            (false, true) => dom,
            _ => dom || dow,
        };
    }

    /// <summary>A sentence in English, e.g. "At 08:30, Monday through Friday".</summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        if (_seconds.IsSingle && _minutes.IsSingle && _hours.IsSingle)
        {
            sb.Append("At ").Append(Time(_hours.Values[0], _minutes.Values[0], _seconds.Values[0]));
        }
        else if (_seconds.IsSingle && _minutes.IsSingle && _hours.Values.Count <= 6 && !_hours.IsAny)
        {
            sb.Append("At ").Append(string.Join(", ", _hours.Values.Select(h => Time(h, _minutes.Values[0], _seconds.Values[0]))));
        }
        else
        {
            if (HasSeconds)
            {
                sb.Append(Part(_seconds, "second", "every second")).Append(", ");
            }

            sb.Append(_minutes.IsAny ? "every minute" : Part(_minutes, "minute", "every minute"));
            if (!_hours.IsAny)
            {
                sb.Append(", ").Append(_hours.Step is { } step && _hours.StepFromStart ? $"every {step} hours" : "during hour " + _hours.Text(v => v.ToString("00", CultureInfo.InvariantCulture)));
            }
        }

        if (!_days.IsAny)
        {
            sb.Append(", on ").Append(_days.Describe(f => $"day {f.Text(v => v.ToString(CultureInfo.InvariantCulture))} of the month"));
        }

        if (!_weekdays.IsAny)
        {
            sb.Append(_days.IsAny ? ", " : " or ").Append(_weekdays.Describe(f => f.Text(v => s_dayNames[v])));
        }

        if (!_months.IsAny)
        {
            sb.Append(", in ").Append(_months.Text(v => s_monthNames[v - 1]));
        }

        if (!_years.IsAny)
        {
            sb.Append(_months.IsAny ? ", in " : " of ").Append(_years.Text(v => v.ToString(CultureInfo.InvariantCulture)));
        }

        var text = sb.ToString();
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string Time(int h, int m, int s) =>
        s == 0 ? $"{h:00}:{m:00}" : $"{h:00}:{m:00}:{s:00}";

    private static string Part(Field field, string unit, string any) => field switch
    {
        { IsAny: true } => any,
        { Step: { } step, StepFromStart: true } => $"every {step} {unit}s",
        _ => $"at {unit} {field.Text(v => v.ToString(CultureInfo.InvariantCulture))}",
    };

    /// <summary>The days of the month or of the week: numbers, and the ones that depend on the month (L, 15W, 6#3).</summary>
    private sealed class DayField
    {
        private readonly Field? _field;
        private readonly List<(Func<DateTime, bool> Matches, string Text)> _special = [];
        private readonly Func<DateTime, int> _value;

        private DayField(string text, Func<DateTime, int> value, Func<string, (Func<DateTime, bool>, string)?> special, Func<string, Field> parse)
        {
            _value = value;
            var plain = new List<string>();
            foreach (var item in text.Split(','))
            {
                if (special(item.ToUpperInvariant()) is { } found)
                {
                    _special.Add(found);
                }
                else
                {
                    plain.Add(item);
                }
            }

            _field = plain.Count > 0 ? parse(string.Join(',', plain)) : null;
        }

        public bool IsAny => _field is { IsAny: true };

        public bool Matches(DateTime day) => _field?.Values.Contains(_value(day)) == true || _special.Exists(s => s.Matches(day));

        public string Describe(Func<Field, string> numbers) =>
            string.Join(" and ", (_field is null ? [] : new[] { numbers(_field) }).Concat(_special.Select(s => s.Text)));

        public static DayField ParseDays(string text) => new(text, d => d.Day, SpecialDay, t => Field.Parse(t, 1, 31, null, "day of month"));

        public static DayField ParseWeekdays(string text, bool quartz)
        {
            var first = quartz ? 1 : 0;
            return new(text, d => (int)d.DayOfWeek, SpecialWeekday, Weekdays);

            Field Weekdays(string plain)
            {
                var field = Field.Parse(plain, first, 7, s_days, "day of week", nameBase: first, wraps: quartz);
                return quartz ? field.Moved(-1) : field.Values.Contains(7) ? field.With(0) : field;
            }

            (Func<DateTime, bool>, string)? SpecialWeekday(string item)
            {
                if (item == "L" && quartz)
                {
                    return (d => d.DayOfWeek == DayOfWeek.Saturday, "Saturday");
                }

                if (item.Length > 1 && item[^1] == 'L')
                {
                    var last = Day(item[..^1]);
                    return (d => (int)d.DayOfWeek == last && d.Day > DateTime.DaysInMonth(d.Year, d.Month) - 7, $"the last {s_dayNames[last]} of the month");
                }

                if (item.IndexOf('#', StringComparison.Ordinal) is var hash and > 0)
                {
                    var day = Day(item[..hash]);
                    if (!int.TryParse(item[(hash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var nth) || nth is < 1 or > 5)
                    {
                        throw new FormatException($"'{item}' is not a valid day of week: after # goes which one of the month, from 1 to 5.");
                    }

                    return (d => (int)d.DayOfWeek == day && (d.Day - 1) / 7 == nth - 1, $"the {Ordinal(nth)} {s_dayNames[day]} of the month");
                }

                return null;
            }

            int Day(string item) => Weekdays(item) is { Values: [.., var day] } ? day % 7 : 0;
        }

        private static (Func<DateTime, bool>, string)? SpecialDay(string item)
        {
            if (item == "L")
            {
                return (d => d.Day == DateTime.DaysInMonth(d.Year, d.Month), "the last day of the month");
            }

            if (item is "LW" or "WL")
            {
                return (d => d.Day == NearestWeekday(d, DateTime.DaysInMonth(d.Year, d.Month)), "the last weekday (Monday to Friday) of the month");
            }

            if (item.StartsWith("L-", StringComparison.Ordinal))
            {
                var before = Number(item[2..], 30);
                return (d => d.Day == DateTime.DaysInMonth(d.Year, d.Month) - before, $"{before} day{(before == 1 ? string.Empty : "s")} before the last day of the month");
            }

            if (item.Length > 1 && item[^1] == 'W')
            {
                var day = Number(item[..^1], 31);
                return (d => day <= DateTime.DaysInMonth(d.Year, d.Month) && d.Day == NearestWeekday(d, day), $"the weekday (Monday to Friday) nearest to day {day} of the month");
            }

            return null;

            int Number(string text, int max) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 && value <= max ? value
                : throw new FormatException($"'{item}' is not a valid day of month.");
        }

        /// <summary>Monday to Friday nearest to a day, without leaving its month.</summary>
        private static int NearestWeekday(DateTime month, int day) => new DateTime(month.Year, month.Month, day).DayOfWeek switch
        {
            DayOfWeek.Saturday => day == 1 ? 3 : day - 1,
            DayOfWeek.Sunday => day == DateTime.DaysInMonth(month.Year, month.Month) ? day - 2 : day + 1,
            _ => day,
        };

        private static string Ordinal(int n) => n switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => $"{n}th" };
    }

    private sealed class Field
    {
        private Field(IReadOnlyList<int> values, bool isAny, string source, int? step, bool stepFromStart)
        {
            Values = values;
            IsAny = isAny;
            Source = source;
            Step = step;
            StepFromStart = stepFromStart;
        }

        public IReadOnlyList<int> Values { get; }

        public bool IsAny { get; }

        public string Source { get; }

        public int? Step { get; }

        /// <summary>True for */n: every n from the first value.</summary>
        public bool StepFromStart { get; }

        public bool IsSingle => Values.Count == 1 && !IsAny;

        public static Field Single(int value) => new([value], false, value.ToString(CultureInfo.InvariantCulture), null, false);

        public Field With(int value) =>
            new([.. Values.Where(v => v != 7).Append(value).Distinct().Order()], IsAny, Source, Step, StepFromStart);

        /// <summary>The same days counted from another number.</summary>
        public Field Moved(int by) => new([.. Values.Select(v => v + by)], IsAny, Source, Step, StepFromStart);

        /// <param name="wraps">FRI-MON is allowed: it goes through the end of the week.</param>
        public static Field Parse(string text, int min, int max, string[]? names, string what, int nameBase = 0, bool wraps = false)
        {
            if (text is "*" or "?")
            {
                return new([.. Enumerable.Range(min, max - min + 1)], true, text, null, false);
            }

            var values = new SortedSet<int>();
            int? onlyStep = null;
            var stepFromStart = false;
            foreach (var item in text.Split(','))
            {
                var rangeText = item;
                var step = 1;
                var slash = item.IndexOf('/', StringComparison.Ordinal);
                if (slash >= 0)
                {
                    step = Number(item[(slash + 1)..], 1, max, null, what, nameBase);
                    rangeText = item[..slash];
                    onlyStep = text.Split(',').Length == 1 ? step : null;
                    stepFromStart = rangeText is "*" or "0" && onlyStep is not null;
                }

                int from, to;
                if (rangeText is "*" or "?")
                {
                    (from, to) = (min, max);
                }
                else if (rangeText.IndexOf('-', StringComparison.Ordinal) is var dash and > 0)
                {
                    from = Number(rangeText[..dash], min, max, names, what, nameBase);
                    to = Number(rangeText[(dash + 1)..], min, max, names, what, nameBase);
                }
                else
                {
                    from = Number(rangeText, min, max, names, what, nameBase);
                    to = slash >= 0 ? max : from;
                }

                if (to < from && wraps)
                {
                    to += max - min + 1;
                }
                else if (to < from)
                {
                    throw new FormatException($"The {what} range {rangeText} goes backwards.");
                }

                for (var v = from; v <= to; v += step)
                {
                    values.Add(v > max ? v - (max - min + 1) : v);
                }
            }

            return new([.. values], false, text, onlyStep, stepFromStart);
        }

        private static int Number(string text, int min, int max, string[]? names, string what, int nameBase)
        {
            if (names is not null)
            {
                var index = Array.FindIndex(names, n => n.Equals(text, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    return index + nameBase;
                }
            }

            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
            {
                throw new FormatException($"'{text}' is not a valid {what} (from {min} to {max}).");
            }

            return value;
        }

        public string Text(Func<int, string> format)
        {
            if (Step is { } step && StepFromStart)
            {
                return $"every {step}";
            }

            // Compress runs: 1,2,3,4,5 → "1 through 5".
            var parts = new List<string>();
            for (var i = 0; i < Values.Count;)
            {
                var j = i;
                while (j + 1 < Values.Count && Values[j + 1] == Values[j] + 1)
                {
                    j++;
                }

                parts.Add(j - i >= 2 ? $"{format(Values[i])} through {format(Values[j])}" : format(Values[i]));
                if (j - i == 1)
                {
                    parts.Add(format(Values[j]));
                }

                i = j + 1;
            }

            return parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts[..^1]) + " and " + parts[^1];
        }
    }
}
