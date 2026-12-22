using System.Globalization;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using DevToolsHub.Repos.Core;

namespace DevToolsHub.Repos.UI.ViewModels;

/// <summary>An option of a list: what the file gets and what the user reads.</summary>
public sealed record DependabotChoice(string Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// One thing Dependabot can check in the repository, on or off, with its options. Each option changed goes
/// to the text of the file through <c>edit</c>; nothing here is the file's state.
/// </summary>
public sealed partial class DependabotUpdateViewModel : ObservableObject
{
    private static readonly IReadOnlyList<DependabotChoice> s_intervals =
    [
        new("daily", "Every weekday"), new("weekly", "Every week"), new("monthly", "Every month"), new("quarterly", "Every 3 months"),
        new("semiannually", "Every 6 months"), new("yearly", "Every year"), new("cron", "Custom (cron)"),
    ];

    private static readonly IReadOnlyList<DependabotChoice> s_days =
        [.. DependabotSchedule.Days.Select(d => new DependabotChoice(d, CultureInfo.InvariantCulture.TextInfo.ToTitleCase(d)))];

    private static readonly DependabotChoice s_anyTime = new(string.Empty, "Any time (GitHub picks)");

    private static readonly IReadOnlyList<DependabotChoice> s_groupings =
    [
        new(nameof(DependabotGrouping.Together), "One with everything"),
        new(nameof(DependabotGrouping.MajorsApart), "Majors apart, the rest in one"),
        new(nameof(DependabotGrouping.Separate), "One for each package"),
    ];

    private static readonly DependabotChoice s_customGrouping = new(nameof(DependabotGrouping.Custom), "Your own groups (kept as they are)");

    private readonly Action<Func<string, string>> _edit;
    private bool _loading;

    public DependabotUpdateViewModel(DependabotSource source, DependabotUpdate? update, string localZone, Action<Func<string, string>> edit)
    {
        ArgumentNullException.ThrowIfNull(source);
        _edit = edit;
        _loading = true;
        Source = source;
        Update = update;
        var schedule = update?.Schedule ?? new DependabotSchedule("weekly");
        Intervals = With(s_intervals, schedule.Interval ?? string.Empty, schedule.Interval ?? "Choose...");
        Days = With(s_days, schedule.Day ?? "monday", schedule.Day ?? "monday");
        Times = With([s_anyTime, .. Enumerable.Range(0, 48).Select(i => $"{i / 2:00}:{i % 2 * 30:00}").Select(t => new DependabotChoice(t, t))],
            schedule.Time ?? string.Empty, schedule.Time ?? string.Empty);
        TimeZones = [.. new[] { schedule.TimeZone, localZone, "UTC" }.OfType<string>().Concat(AllZones).Distinct(StringComparer.Ordinal)];
        Groupings = update?.Grouping == DependabotGrouping.Custom ? [s_customGrouping, .. s_groupings] : s_groupings;
        Limits = Numbers("5 (the default)", update?.Limit, [0, 1, 2, 3, 10, 20], n => n == 0 ? "0 (paused: no version updates)" : $"{n}");
        Cooldowns = Numbers("3 days (the default)", update?.CooldownDays, [5, 7, 14, 30], n => n == 1 ? "1 day" : $"{n} days");
        Interval = Intervals.First(c => c.Value == (schedule.Interval ?? string.Empty));
        Day = Days.First(c => c.Value == (schedule.Day ?? "monday"));
        Time = Times.First(c => c.Value == (schedule.Time ?? string.Empty));
        TimeZone = schedule.TimeZone ?? "UTC";
        Cron = schedule.Cron ?? string.Empty;
        Grouping = Groupings.First(c => c.Value == (update?.Grouping ?? DependabotGrouping.Together).ToString());
        Limit = Limits.First(c => c.Value == Invariant(update?.Limit));
        Cooldown = Cooldowns.First(c => c.Value == Invariant(update?.CooldownDays));
        SkipMajors = update?.SkipsMajors ?? false;
        Folders = string.Join(", ", (update?.Directories ?? source.Directories));
        Ignored = string.Join(", ", update?.IgnoredPackages ?? []);
        Labels = string.Join(", ", update?.Labels ?? []);
        Assignees = string.Join(", ", update?.Assignees ?? []);
        TargetBranch = update?.TargetBranch ?? string.Empty;
        CommitPrefix = update?.CommitPrefix ?? string.Empty;
        _loading = false;
    }

    /// <summary>The IANA names, which are the ones the file takes (Windows has its own).</summary>
    private static IReadOnlyList<string> AllZones { get; } =
        [.. TimeZoneInfo.GetSystemTimeZones().Select(IanaName).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    public DependabotSource Source { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOn), nameof(ScheduleText), nameof(HasOwnSchedule), nameof(GroupScheduleText))]
    private DependabotUpdate? _update;

    public bool IsOn => Update is not null;

    /// <summary>Same ecosystem and folders: the same thing, on or off.</summary>
    public string Key => Source.Ecosystem + "|" + string.Join('|', Source.Directories);

    public string Title => Dependabot.TitleOf(Source.Ecosystem);

    public string FoldersText => Source.Directories.Count == 1 && Source.Directories[0] == "/" ? "Whole repository" : string.Join(", ", Source.Directories);

    public string ScheduleText => Update?.Schedule.Describe() ?? "Not checked";

    /// <summary>False when the schedule is the one of a multi-ecosystem group.</summary>
    public bool HasOwnSchedule => Update?.MultiGroup is null;

    public string GroupScheduleText => $"The schedule and the pull request are those of the group \"{Update?.MultiGroup}\": change it in the text of the file.";

    public IReadOnlyList<DependabotChoice> Intervals { get; }

    public IReadOnlyList<DependabotChoice> Days { get; }

    public IReadOnlyList<DependabotChoice> Times { get; }

    public IReadOnlyList<string> TimeZones { get; }

    public IReadOnlyList<DependabotChoice> Groupings { get; }

    public IReadOnlyList<DependabotChoice> Limits { get; }

    public IReadOnlyList<DependabotChoice> Cooldowns { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsWeekly), nameof(IsCron), nameof(HasTime))]
    private DependabotChoice? _interval;

    [ObservableProperty]
    private DependabotChoice? _day;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(UsesZone))]
    private DependabotChoice? _time;

    [ObservableProperty]
    private string? _timeZone;

    [ObservableProperty]
    private string _cron = string.Empty;

    [ObservableProperty]
    private DependabotChoice? _grouping;

    [ObservableProperty]
    private DependabotChoice? _limit;

    [ObservableProperty]
    private DependabotChoice? _cooldown;

    [ObservableProperty]
    private bool _skipMajors;

    [ObservableProperty]
    private string _folders = string.Empty;

    [ObservableProperty]
    private string _ignored = string.Empty;

    [ObservableProperty]
    private string _labels = string.Empty;

    [ObservableProperty]
    private string _assignees = string.Empty;

    [ObservableProperty]
    private string _targetBranch = string.Empty;

    [ObservableProperty]
    private string _commitPrefix = string.Empty;

    public bool IsWeekly => Interval?.Value == "weekly";

    public bool IsCron => Interval?.Value == "cron";

    public bool HasTime => !IsCron;

    public bool UsesZone => IsCron || Time?.Value.Length > 0;

    /// <summary>Actions are tagged v4, v5...: without majors almost nothing would be left.</summary>
    public bool WarnsAboutMajors => SkipMajors && Source.Ecosystem == "github-actions";

    partial void OnIntervalChanged(DependabotChoice? value)
    {
        OnPropertyChanged(nameof(UsesZone));
        if (_loading || value is null)
        {
            return;
        }

        Edit(i => t => Dependabot.SetInterval(t, i, value.Value));

        // The other fields show what the new interval left in the file.
        _loading = true;
        Cron = Update?.Schedule.Cron ?? string.Empty;
        Day = Days.FirstOrDefault(d => d.Value == (Update?.Schedule.Day ?? "monday")) ?? Day;
        Time = Times.FirstOrDefault(d => d.Value == (Update?.Schedule.Time ?? string.Empty)) ?? Time;
        _loading = false;
    }

    // A list that leaves the screen can write null: that isn't a choice.
    partial void OnDayChanged(DependabotChoice? value)
    {
        if (value is not null)
        {
            Option(["schedule", "day"], value.Value);
        }
    }

    partial void OnTimeChanged(DependabotChoice? value)
    {
        if (_loading || value is null)
        {
            return;
        }

        Option(["schedule", "time"], value.Value);
        if (value.Value.Length > 0 && Update?.Schedule.TimeZone is null && TimeZone is { } zone and not "UTC")
        {
            Option(["schedule", "timezone"], zone);
        }
    }

    partial void OnTimeZoneChanged(string? value)
    {
        if (value is not null)
        {
            Option(["schedule", "timezone"], value);
        }
    }

    partial void OnCronChanged(string value)
    {
        if (value.Trim().Length > 0)
        {
            Option(["schedule", "cronjob"], value.Trim());
        }
    }

    partial void OnGroupingChanged(DependabotChoice? value)
    {
        if (value is not null)
        {
            Edit(i => t => Dependabot.SetGrouping(t, i, Enum.Parse<DependabotGrouping>(value.Value)));
        }
    }

    partial void OnLimitChanged(DependabotChoice? value) => Number(["open-pull-requests-limit"], value);

    partial void OnCooldownChanged(DependabotChoice? value) => Number(["cooldown", "default-days"], value);

    partial void OnSkipMajorsChanged(bool value)
    {
        OnPropertyChanged(nameof(WarnsAboutMajors));
        Edit(i => t => Dependabot.SetSkipMajors(t, i, value));
    }

    partial void OnFoldersChanged(string value) => Edit(i => t => Dependabot.SetDirectories(t, i, [.. Split(value).Select(f => f.StartsWith('/') ? f : "/" + f)]));

    partial void OnIgnoredChanged(string value) => Edit(i => t => Dependabot.SetIgnoredPackages(t, i, Split(value)));

    partial void OnLabelsChanged(string value) => Edit(i => t => Dependabot.SetList(t, i, "labels", Split(value)));

    partial void OnAssigneesChanged(string value) => Edit(i => t => Dependabot.SetList(t, i, "assignees", Split(value)));

    partial void OnTargetBranchChanged(string value) => Option(["target-branch"], value.Trim());

    partial void OnCommitPrefixChanged(string value) => Option(["commit-message", "prefix"], value.Trim());

    /// <summary>The IANA name of a time zone, or null when it has none.</summary>
    public static string? IanaName(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : null;
    }

    internal static IReadOnlyList<string> Split(string text) =>
        [.. text.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    private void Edit(Func<int, Func<string, string>> change)
    {
        if (!_loading && Update is { } update)
        {
            _edit(change(update.Index));
        }
    }

    private void Option(IReadOnlyList<object> path, string? value) =>
        Edit(i => t => Dependabot.SetOption(t, i, path, string.IsNullOrEmpty(value) ? null : JsonValue.Create(value)));

    private void Number(IReadOnlyList<object> path, DependabotChoice? choice)
    {
        if (choice is not null)
        {
            Edit(i => t => Dependabot.SetOption(t, i, path, choice.Value.Length == 0 ? null : JsonValue.Create(int.Parse(choice.Value, CultureInfo.InvariantCulture))));
        }
    }

    private static string Invariant(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static IReadOnlyList<DependabotChoice> With(IReadOnlyList<DependabotChoice> choices, string value, string text) =>
        choices.Any(c => c.Value == value) ? choices : [new(value, text), .. choices];

    private static IReadOnlyList<DependabotChoice> Numbers(string standard, int? current, IEnumerable<int> values, Func<int, string> text) =>
        [new(string.Empty, standard), .. values.Concat(current is { } c ? [c] : []).Distinct().Order().Select(n => new DependabotChoice(Invariant(n), text(n)))];
}
