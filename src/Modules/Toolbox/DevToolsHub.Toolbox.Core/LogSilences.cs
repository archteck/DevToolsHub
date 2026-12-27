using System.Globalization;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

public enum LogSilenceKind
{
    /// <summary>Nothing for a while, and then the same app went on.</summary>
    Silent,

    /// <summary>The app started again, after saying that it was stopping or in a log that never says so.</summary>
    Restarted,

    /// <summary>The app started again and hadn't said that it was stopping.</summary>
    WentDown,

    /// <summary>The app said that it was stopping, and that is the end of its log.</summary>
    Stopped,

    /// <summary>The other logs go on, and this one doesn't.</summary>
    NothingSince,

    /// <summary>The log begins with the start of the app.</summary>
    Started,
}

/// <summary>A time in which an app wrote nothing, or when it started again.</summary>
/// <param name="App">Whose log it is, by the name of the file without its date; null in a log that is one file.</param>
/// <param name="From">The time of the last event before, in local time.</param>
/// <param name="Length">How long it was; zero when it isn't known.</param>
/// <param name="Before">The last event before; null when the log begins here.</param>
/// <param name="After">The first event after; null when there is none.</param>
/// <param name="OtherDays">How many events the app usually writes in that time on the other days; null when no other day has it.</param>
/// <param name="Alike">How many more silences of the app are about as long, or longer.</param>
public sealed record LogSilence(LogSilenceKind Kind, string? App, DateTime From, TimeSpan Length, LogEntry? Before, LogEntry? After, int? OtherDays, int Alike)
{
    // An app that wrote fewer events than this at that time may well write none (1 in 20), and one that is silent this often is like that.
    private const int FewEvents = 3;
    private const int Often = 5;

    /// <summary>Nothing to worry about: it is as quiet on the other days, or time and again.</summary>
    public bool IsUsual => Kind == LogSilenceKind.Silent && (OtherDays < FewEvents || Alike >= Often);

    public bool IsBad => Kind is LogSilenceKind.WentDown or LogSilenceKind.NothingSince;

    public bool IsWarning => Kind == LogSilenceKind.Silent && !IsUsual;

    public string KindText => Kind switch
    {
        LogSilenceKind.Silent => "Silent",
        LogSilenceKind.Restarted => "Restarted",
        LogSilenceKind.WentDown => "Went down",
        LogSilenceKind.Stopped => "Stopped",
        LogSilenceKind.NothingSince => "Nothing since",
        _ => "Started",
    };

    public string KindTip => Kind switch
    {
        LogSilenceKind.Silent => "It wrote nothing for this long and then went on, without starting again: it had nothing to do, or it was stuck",
        LogSilenceKind.Restarted => "The app started again: a deploy, someone who restarted it, or IIS",
        LogSilenceKind.WentDown => "The app started again and never said that it was stopping: it crashed or was killed, or the computer went down, more often than not",
        LogSilenceKind.Stopped => "The app said that it was stopping, and its log ends there",
        LogSilenceKind.NothingSince => "The other logs that are open go on after the last event of this one",
        _ => "The log that is open begins here: open the days before to see what came before",
    };

    public string LengthText => Length == TimeSpan.Zero ? string.Empty : LogRequests.Text(Length, onlySeconds: false);

    public string FromText { get; init; } = string.Empty;

    /// <summary>What to make of it.</summary>
    public string Note => Kind switch
    {
        LogSilenceKind.Silent when OtherDays is >= FewEvents and var events => Alike >= Often ? $"{Alike:N0} more like it" : $"Other days: about {events:N0} events",
        LogSilenceKind.Silent when OtherDays is not null => "Quiet on other days too",
        LogSilenceKind.Silent when Alike >= Often => $"{Alike:N0} more like it",
        LogSilenceKind.WentDown => Before?.Level == LogLevel.Fatal ? "After a fatal error" : "Without saying it was stopping",
        _ => string.Empty,
    };

    /// <summary>The last thing the app said, or the first when the log begins here.</summary>
    public LogEntry Edge => Before ?? After!;
}

/// <summary>When the apps of a log wrote nothing, and when they started again.</summary>
/// <param name="Items">The newest first.</param>
/// <param name="Least">The shortest silence that is here; null when each app has its own.</param>
public sealed partial record LogSilences(IReadOnlyList<LogSilence> Items, TimeSpan? Least)
{
    // With more silences than this the shortest ones say little.
    private const int MostByItself = 20;
    private const int TimesUsual = 5;
    private const int MostDays = 30;

    /// <summary>From its first line to "Application started" an app takes less than this, more often than not.</summary>
    private static readonly long s_boot = 2 * TimeSpan.TicksPerMinute;

    /// <summary>A wait longer than this isn't inside a start.</summary>
    private static readonly long s_pause = 10 * TimeSpan.TicksPerSecond;

    /// <summary>And from "Application is shutting down" to its last line.</summary>
    private static readonly long s_shutdown = TimeSpan.TicksPerMinute;

    private static readonly TimeSpan[] s_lengths = [.. ((int[])[1, 2, 5, 10, 15, 30, 60, 120, 240, 480, 1440]).Select(m => TimeSpan.FromMinutes(m))];

    public bool HasSeveralApps => Items.Any(i => i.App is not null);

    /// <summary>"2 restarts · 1 time down · 3 silences · 5 as usual".</summary>
    public string Summary
    {
        get
        {
            string[] parts =
            [
                Count(Items.Count(i => i.Kind == LogSilenceKind.WentDown), "time it went down", "times it went down"),
                Count(Items.Count(i => i.Kind == LogSilenceKind.Restarted), "restart", "restarts"),
                Count(Items.Count(i => i.Kind == LogSilenceKind.NothingSince), "log that ends before the others", "logs that end before the others"),
                Count(Items.Count(i => i is { Kind: LogSilenceKind.Silent, IsUsual: false }), "silence", "silences"),
                Count(Items.Count(i => i.IsUsual), "silence that is usual", "silences that are usual"),
            ];
            var said = string.Join(" · ", parts.Where(p => p.Length > 0));
            return said.Length > 0 ? said : "It never stopped writing for long, nor started again";

            static string Count(int n, string one, string many) => n == 0 ? string.Empty : $"{n:N0} {(n == 1 ? one : many)}";
        }
    }

    /// <param name="entries">The whole log.</param>
    /// <param name="least">The shortest silence to tell of; null to go by the pace of each app.</param>
    public static LogSilences Of(IReadOnlyList<LogEntry> entries, TimeSpan? least = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var apps = Apps(entries);
        if (apps.Count == 0)
        {
            return new([], least);
        }

        var newest = apps.Max(a => a.Keys[^1]);
        var lengths = apps.ConvertAll(a => least ?? a.UsualLeast());
        var timeOnly = entries[0].IsTimeOnly;
        return new(
            [.. apps.SelectMany((a, i) => a.Silences(lengths[i].Ticks, newest, apps.Count > 1)).OrderByDescending(s => s.From).Select(s => s with { FromText = LogTimeRange.Write(new DateTime(s.From.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond), timeOnly) })],
            lengths.TrueForAll(l => l == lengths[0]) ? lengths[0] : null);
    }

    /// <summary>The events of each app with their times, in order. Those without a time say nothing of a silence.</summary>
    private static List<App> Apps(IReadOnlyList<LogEntry> entries)
    {
        var keys = LogOrder.Keys(entries);
        var apps = new Dictionary<string, (List<long> Keys, List<LogEntry> Entries)>(StringComparer.OrdinalIgnoreCase);
        var byFile = new Dictionary<string, (List<long> Keys, List<LogEntry> Entries)>(StringComparer.Ordinal);
        for (var i = 0; i < keys.Length; i++)
        {
            if (entries[i].Timestamp is null)
            {
                continue;
            }

            var file = entries[i].File ?? string.Empty;
            if (!byFile.TryGetValue(file, out var app))
            {
                var name = LogFolder.AppInName(file);
                if (!apps.TryGetValue(name, out app))
                {
                    apps[name] = app = ([], []);
                }

                byFile[file] = app;
            }

            app.Keys.Add(keys[i]);
            app.Entries.Add(entries[i]);
        }

        return [.. apps.Select(a => new App(a.Key, [.. a.Value.Keys.Order()], LogOrder.ByTime(a.Value.Entries, a.Value.Keys)))];
    }

    /// <summary>One app: its events, oldest first, and when each was.</summary>
    private sealed record App(string Name, long[] Keys, IReadOnlyList<LogEntry> Entries)
    {
        /// <summary>From how long on a silence is more than the pace of the app, and there aren't too many.</summary>
        public TimeSpan UsualLeast()
        {
            var gaps = new long[Keys.Length - 1];
            for (var i = 0; i < gaps.Length; i++)
            {
                gaps[i] = Keys[i + 1] - Keys[i];
            }

            Array.Sort(gaps);
            var usual = gaps.Length == 0 ? 0 : gaps[(int)(0.99 * (gaps.Length - 1))] * TimesUsual;
            return s_lengths.FirstOrDefault(l => l.Ticks >= usual && gaps.Length - FirstFrom(gaps, l.Ticks) <= MostByItself, s_lengths[^1]);
        }

        public IEnumerable<LogSilence> Silences(long least, long newest, bool several)
        {
            var name = several ? Name : null;
            var (boots, tellsStops) = Boots();
            var silent = new List<int>();
            for (var i = 1; i < Keys.Length; i++)
            {
                if (Keys[i] - Keys[i - 1] >= least && !boots.ContainsKey(i))
                {
                    silent.Add(i);
                }
            }

            foreach (var i in silent)
            {
                var length = Keys[i] - Keys[i - 1];
                yield return At(i, LogSilenceKind.Silent) with
                {
                    OtherDays = OnOtherDays(Keys[i - 1], Keys[i]),
                    Alike = silent.Count(o => o != i && Keys[o] - Keys[o - 1] >= length / 3 * 2),
                };
            }

            foreach (var (i, start) in boots)
            {
                yield return i == 0 ? new(LogSilenceKind.Started, name, new DateTime(Keys[0]), TimeSpan.Zero, null, Entries[0], null, 0)
                    : At(i, tellsStops && !SaysStopBefore(i) && !IsTakingOver(start) ? LogSilenceKind.WentDown : LogSilenceKind.Restarted);
            }

            var end = Keys.Length;
            if (SaysStopBefore(end) || (several && newest - Keys[^1] >= least))
            {
                yield return new(SaysStopBefore(end) ? LogSilenceKind.Stopped : LogSilenceKind.NothingSince, name, new DateTime(Keys[^1]), TimeSpan.FromTicks(newest - Keys[^1]), Entries[^1], null, null, 0);
            }

            LogSilence At(int i, LogSilenceKind kind) => new(kind, name, new DateTime(Keys[i - 1]), TimeSpan.FromTicks(Keys[i] - Keys[i - 1]), Entries[i - 1], Entries[i], null, 0);
        }

        /// <summary>The first event of each time the app started, with the one that says it did; and whether it would say that it is stopping.</summary>
        private (SortedDictionary<int, int> Boots, bool TellsStops) Boots()
        {
            var starts = Where(e => e.IsAboutStart);
            var tellsStops = starts.Count > 0; // The host of .NET says both, at the same level.
            if (!tellsStops)
            {
                starts = Where(e => e.IsShort("tart"u8) && StartMessage().IsMatch(e.Message));
                tellsStops = starts.Count > 0 && Where(SaysStop).Count > 0;
            }

            // "Application started" is one of the last things of a start: the silence is before the first one.
            var boots = new SortedDictionary<int, int>();
            var previous = -1;
            foreach (var start in starts)
            {
                var boot = start;
                for (var i = start; i > previous; i--)
                {
                    if (i == 0)
                    {
                        // The log begins here, unless there is a wait after its first events.
                        boot = boot > 0 && Keys[boot] - Keys[boot - 1] > s_pause ? boot : 0;
                        break;
                    }

                    boot = Keys[i] - Keys[i - 1] > Keys[boot] - Keys[boot - 1] ? i : boot;
                    if (SaysStop(Entries[i - 1]) || Keys[start] - Keys[i - 1] > s_boot)
                    {
                        break;
                    }
                }

                boots[boot] = start;
                previous = start;
            }

            return (boots, tellsStops);
        }

        /// <summary>IIS and some deploys start the new app before the old one stops: that one says so after, and the log goes on.</summary>
        private bool IsTakingOver(int start)
        {
            var stop = -1;
            for (var i = start + 1; i < Keys.Length && !Entries[i].IsAboutStart; i++)
            {
                if (stop >= 0 && Keys[i] - Keys[stop] > s_shutdown)
                {
                    return true;
                }

                if (stop < 0 && Keys[i] - Keys[start] > s_boot)
                {
                    return false;
                }

                stop = stop < 0 && SaysStop(Entries[i]) ? i : stop;
            }

            return false;
        }

        private List<int> Where(Func<LogEntry, bool> fits)
        {
            var found = new List<int>();
            for (var i = 0; i < Entries.Count; i++)
            {
                if (fits(Entries[i]))
                {
                    found.Add(i);
                }
            }

            return found;
        }

        private bool SaysStopBefore(int end)
        {
            for (var i = end - 1; i >= 0 && Keys[end - 1] - Keys[i] <= s_shutdown && !Entries[i].IsAboutStart; i--)
            {
                if (SaysStop(Entries[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool SaysStop(LogEntry entry) => entry.IsAboutStop || ((entry.IsShort("topp"u8) || entry.IsShort("hutting"u8)) && StopMessage().IsMatch(entry.Message));

        /// <summary>How many events there are at the same time of the other days that the log has whole, in the middle one of them.</summary>
        private int? OnOtherDays(long from, long to)
        {
            if (to - from >= TimeSpan.TicksPerDay)
            {
                return null;
            }

            var counts = new List<int>();
            for (var day = -MostDays; day <= MostDays; day++)
            {
                var (start, end) = (from + (day * TimeSpan.TicksPerDay), to + (day * TimeSpan.TicksPerDay));
                if (day != 0 && start >= Keys[0] && end <= Keys[^1])
                {
                    counts.Add(FirstFrom(Keys, end) - FirstFrom(Keys, start + 1));
                }
            }

            counts.Sort();
            return counts.Count == 0 ? null : counts[counts.Count / 2];
        }
    }

    /// <summary>Where the numbers from this one on start, in a sorted list.</summary>
    private static int FirstFrom(long[] sorted, long value)
    {
        var (low, high) = (0, sorted.Length);
        while (low < high)
        {
            var middle = (low + high) / 2;
            (low, high) = sorted[middle] < value ? (middle + 1, high) : (low, middle);
        }

        return low;
    }

    // What services say that don't have the host of .NET: "Service started", "Orders worker is starting...", "Starting web application". All
    // of the message, so "Service started to read 12 files" isn't one.
    [GeneratedRegex(@"^\W*(?:(?:[\w.-]+ ){0,3}(?:service|application|app|host|worker|server)(?: [\w.-]+)?(?: has| was| is)? (?:started|starting)(?: up)?(?: successfully)?|starting (?:up|(?:the )?(?:[\w.-]+ ){0,2}(?:service|application|app|host|worker|server)))\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StartMessage();

    [GeneratedRegex(@"^\W*(?:(?:[\w.-]+ ){0,3}(?:service|application|app|host|worker|server)(?: [\w.-]+)?(?: has| was| is)? (?:stopped|stopping|shutting down)(?: successfully| gracefully)?|(?:stopping|shutting down)(?: (?:the )?(?:[\w.-]+ ){0,2}(?:service|application|app|host|worker|server))?)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StopMessage();
}
