using System.Globalization;

namespace DevToolsHub.Toolbox.Core;

public sealed record TimestampView(string Label, string Value);

/// <summary>Reads a moment typed as Unix time (seconds, milliseconds...) or as a date, and shows it in every common form.</summary>
public static class Timestamps
{
    private static readonly string[] s_dateFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "dd/MM/yyyy", "dd/MM/yyyy HH:mm:ss",
    ];

    /// <summary>
    /// Numbers: up to 11 digits are seconds, 12-14 milliseconds, 15-17 microseconds, more are .NET ticks.
    /// Text: ISO 8601 or RFC 1123; without an offset it is read as local time.
    /// </summary>
    public static (DateTimeOffset? Value, string Unit) Parse(string? input)
    {
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return (null, string.Empty);
        }

        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
        {
            var digits = Math.Abs(number).ToString(CultureInfo.InvariantCulture).Length;
            try
            {
                return digits switch
                {
                    <= 11 => (DateTimeOffset.FromUnixTimeSeconds(number), "Unix seconds"),
                    <= 14 => (DateTimeOffset.FromUnixTimeMilliseconds(number), "Unix milliseconds"),
                    <= 17 => (DateTimeOffset.UnixEpoch.AddTicks(number * 10), "Unix microseconds"),
                    _ => (new DateTimeOffset(number, TimeSpan.Zero), ".NET ticks"),
                };
            }
            catch (ArgumentOutOfRangeException)
            {
                return (null, string.Empty);
            }
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out var parsed)
            || DateTimeOffset.TryParseExact(text, s_dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed))
        {
            return (parsed, "Date");
        }

        return (null, string.Empty);
    }

    public static IReadOnlyList<TimestampView> Describe(DateTimeOffset value, DateTimeOffset now)
    {
        var inv = CultureInfo.InvariantCulture;
        var utc = value.ToUniversalTime();
        var local = value.ToLocalTime();
        return
        [
            new("Unix seconds", utc.ToUnixTimeSeconds().ToString(inv)),
            new("Unix milliseconds", utc.ToUnixTimeMilliseconds().ToString(inv)),
            new("ISO 8601 (UTC)", utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", inv)),
            new("ISO 8601 (local)", local.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", inv)),
            new("RFC 1123 (HTTP)", utc.ToString("R", inv)),
            new("Local", local.ToString("dddd, d MMMM yyyy HH:mm:ss", inv)),
            new(".NET ticks", utc.UtcTicks.ToString(inv)),
            new("Relative", Relative(value - now)),
        ];
    }

    public static string Relative(TimeSpan delta)
    {
        var past = delta < TimeSpan.Zero;
        var d = past ? -delta : delta;
        var text = d.TotalSeconds switch
        {
            < 1 => "now",
            < 60 => Count(d.TotalSeconds, "second"),
            < 3600 => Count(d.TotalMinutes, "minute"),
            < 86400 => Count(d.TotalHours, "hour"),
            < 86400 * 365 => Count(d.TotalDays, "day"),
            _ => Math.Round(d.TotalDays / 365.25, 1) is var years && years == 1 ? "1 year" : years.ToString("0.#", CultureInfo.InvariantCulture) + " years",
        };
        return text == "now" ? text : past ? text + " ago" : "in " + text;

        static string Count(double value, string unit) => (int)value == 1 ? $"1 {unit}" : $"{(int)value} {unit}s";
    }
}
