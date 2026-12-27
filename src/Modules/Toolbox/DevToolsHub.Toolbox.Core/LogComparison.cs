using System.Globalization;

namespace DevToolsHub.Toolbox.Core;

/// <summary>What became of an error after a moment, the worst first.</summary>
public enum LogChangeKind
{
    /// <summary>Not once before.</summary>
    New,

    /// <summary>Clearly more often than before.</summary>
    More,

    /// <summary>Before and after, and no clear difference.</summary>
    Same,

    /// <summary>Clearly less often than before.</summary>
    Fewer,

    /// <summary>Not seen after, but it was too rare before for that to say much.</summary>
    MaybeGone,

    /// <summary>Not seen after, and by now it would have been.</summary>
    Gone,
}

/// <summary>The log on one side of the moment.</summary>
public sealed record LogSide(TimeSpan Length, int Events, int Errors)
{
    public string Text => Events == 0 ? "nothing in the log"
        : $"{LogRequests.Text(Length, true)} · {Events:N0} event{(Events == 1 ? string.Empty : "s")} · {(Errors == 0 ? "no" : Errors.ToString("N0", CultureInfo.InvariantCulture))} error{(Errors == 1 ? string.Empty : "s")}";

    /// <summary>A minute at least: what happened once in the only second there is isn't 3,600 times an hour.</summary>
    internal double Hours => Math.Max(Length.TotalHours, 1.0 / 60);
}

/// <summary>An error before and after the moment.</summary>
public sealed record LogChange(LogGroup Group, int Before, int After, double BeforePerHour, double AfterPerHour, LogChangeKind Kind)
{
    public string KindText => Kind switch
    {
        LogChangeKind.New => "New",
        LogChangeKind.More => "More often",
        LogChangeKind.Same => "The same",
        LogChangeKind.Fewer => "Less often",
        LogChangeKind.MaybeGone => "Maybe gone",
        _ => "Gone",
    };

    public string KindTip => Kind switch
    {
        LogChangeKind.New => "Not once in the log before the deploy",
        LogChangeKind.More => "At least twice as often as before, by the hour and next to how much the app was used",
        LogChangeKind.Same => "It happened before and after, and the difference is too small to say more",
        LogChangeKind.Fewer => "Half as often as before or less, by the hour and next to how much the app was used",
        LogChangeKind.MaybeGone => "Not seen after the deploy, but before it was so rare that it may still come: look again with more of the log",
        _ => "Not seen after the deploy, and at the pace it had it would have been by now",
    };

    public bool IsBad => Kind is LogChangeKind.New or LogChangeKind.More;

    public bool IsGood => Kind is LogChangeKind.Gone or LogChangeKind.Fewer;

    public string BeforeText => Before.ToString("N0", CultureInfo.InvariantCulture);

    public string AfterText => After.ToString("N0", CultureInfo.InvariantCulture);

    public string When => Group.When;

    public string PerHourText => $"{Rate(Before, BeforePerHour)} → {Rate(After, AfterPerHour)}";

    private static string Rate(int count, double rate) => count == 0 ? "0" : rate < 0.1 ? "< 0.1" : rate.ToString(rate < 10 ? "0.#" : "N0", CultureInfo.InvariantCulture);
}

/// <summary>The errors of a log before and after a moment, such as a deploy.</summary>
public sealed record LogComparison(DateTime At, LogSide Before, LogSide After, IReadOnlyList<LogChange> Changes)
{
    // Fewer than this say nothing of how much the app was used.
    private const int EnoughEvents = 100;

    // An error expected this many times that doesn't come once is no chance (1 in 20). Nor does one that came once
    // or twice before have a pace to expect anything of.
    private const double Expected = 3;

    /// <summary>"2 new · 1 more often · 3 gone".</summary>
    public string Summary => Changes.Count == 0 ? "No errors, before or after"
        : string.Join(" · ", Changes.CountBy(c => c.Kind).OrderBy(k => k.Key).Select(k => $"{k.Value:N0} {Changes.First(c => c.Kind == k.Key).KindText.ToLowerInvariant()}"));

    /// <summary>What to know before trusting "new"; empty when there is enough log before.</summary>
    public string Caution => Before.Length < After.Length && Changes.Any(c => c.Kind == LogChangeKind.New)
        ? "There is less log before the deploy than after it: what looks new may be old. Open more days before it to be sure." : string.Empty;

    /// <param name="entries">The whole log.</param>
    /// <param name="at">The moment, in local time: what is from it on is after. See <see cref="LogOrder.Keys"/>.</param>
    public static LogComparison Of(IReadOnlyList<LogEntry> entries, DateTime at)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var keys = LogOrder.Keys(entries);
        var (first, last) = (long.MaxValue, long.MinValue);
        Span<int> events = stackalloc int[2];
        var bad = new List<LogEntry>();
        var counts = new Dictionary<string, (int Before, int After)>(StringComparer.Ordinal);
        for (var i = 0; i < keys.Length; i++)
        {
            var entry = entries[i];
            if (entry.Timestamp is not null)
            {
                (first, last) = (Math.Min(first, keys[i]), Math.Max(last, keys[i]));
            }

            var after = keys[i] >= at.Ticks;
            events[after ? 1 : 0]++;
            if (entry.IsBad)
            {
                bad.Add(entry);
                var key = LogGroups.KeyOf(entry);
                var count = counts.GetValueOrDefault(key);
                counts[key] = after ? (count.Before, count.After + 1) : (count.Before + 1, count.After);
            }
        }

        var before = new LogSide(TimeSpan.FromTicks(Math.Max(0, Math.Min(at.Ticks, last) - first)), events[0], counts.Values.Sum(c => c.Before));
        var since = new LogSide(TimeSpan.FromTicks(Math.Max(0, last - Math.Max(at.Ticks, first))), events[1], counts.Values.Sum(c => c.After));

        // How much more log there is after, by its time and by what the app did in it. A quiet night or a busy
        // morning changes the one, and a deploy that logs more changes the other: a difference has to show in both.
        var byTime = since.Hours / before.Hours;
        var (calmBefore, calmAfter) = (before.Events - before.Errors, since.Events - since.Errors);
        var byUse = calmBefore >= EnoughEvents && calmAfter >= EnoughEvents ? (double)calmAfter / calmBefore : byTime;
        var (least, most) = (Math.Min(byTime, byUse), Math.Max(byTime, byUse));
        return new(at, before, since,
        [
            .. LogGroups.Of(bad).Select(g => Change(g, counts[g.Key]))
                .OrderBy(c => c.Kind).ThenByDescending(c => c.After).ThenByDescending(c => c.Before),
        ]);

        LogChange Change(LogGroup group, (int Before, int After) count) => new(group, count.Before, count.After, count.Before / before.Hours, count.After / since.Hours,
            KindOf(count.Before, count.After, count.Before * least, count.Before * most));
    }

    /// <param name="before">How many there were before.</param>
    /// <param name="after">How many there were after.</param>
    /// <param name="least">The fewest there would be after if nothing had changed.</param>
    /// <param name="most">The most there would be.</param>
    private static LogChangeKind KindOf(int before, int after, double least, double most) =>
        before == 0 ? LogChangeKind.New
        : after == 0 ? (before >= Expected && least >= Expected ? LogChangeKind.Gone : LogChangeKind.MaybeGone)
        : after >= 2 * most && after >= most + (2 * Math.Sqrt(most)) + 2 ? LogChangeKind.More
        : before >= Expected && after <= least / 2 && least - after >= 2 * Math.Sqrt(least) ? LogChangeKind.Fewer
        : LogChangeKind.Same;

    /// <summary>When the apps of the log started, newest first, as ASP.NET Core and the .NET host say it: a deploy starts them again.</summary>
    public static IReadOnlyList<DateTime> Starts(IReadOnlyList<LogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        List<long>? found = null;
        long[]? keys = null;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].IsAboutStart && entries[i].Timestamp is not null)
            {
                keys ??= LogOrder.Keys(entries);
                (found ??= []).Add(keys[i] / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond);
            }
        }

        if (found is null)
        {
            return [];
        }

        // The apps of one deploy start one after the other: the first says when it was.
        found.Sort();
        var starts = new List<DateTime>();
        var previous = long.MinValue;
        foreach (var start in found)
        {
            if (previous == long.MinValue || start - previous > TimeSpan.TicksPerMinute)
            {
                starts.Add(new DateTime(start));
            }

            previous = start;
        }

        starts.Reverse();
        return starts;
    }
}
