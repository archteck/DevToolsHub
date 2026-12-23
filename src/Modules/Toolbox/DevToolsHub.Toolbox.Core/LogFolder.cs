using System.Globalization;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>A log file and the day it is of: the one in its name, or the one it was last written.</summary>
public sealed record LogFile(string Path, DateOnly Day, long Size, bool IsDayInName);

/// <summary>The files of a folder that an app writes a new log to every day.</summary>
public static partial class LogFolder
{
    /// <summary>More days than this are never read at once.</summary>
    public const int MaxDays = 30;

    private static readonly HashSet<string> s_extensions = new(StringComparer.OrdinalIgnoreCase) { ".log", ".txt", ".json", ".clef", ".ndjson", ".jsonl" };

    /// <summary>The log files of the folder itself (not of the ones in it), the newest day first.</summary>
    public static IReadOnlyList<LogFile> List(string folder) =>
        [.. new DirectoryInfo(folder).EnumerateFiles()
            .Where(f => s_extensions.Contains(f.Extension) && f.Length > 0)
            .Select(Of)
            .OrderByDescending(f => f.Day).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)];

    public static LogFile Of(string path) => Of(new FileInfo(path));

    private static LogFile Of(FileInfo file) => DayInName(file.Name) is { } day
        ? new(file.FullName, day, file.Length, true)
        : new(file.FullName, DateOnly.FromDateTime(file.LastWriteTime), file.Length, false);

    /// <summary>The day in app-20261223.log, app-2026-12-23_001.log or app2026122314.log (by the hour).</summary>
    public static DateOnly? DayInName(string name)
    {
        foreach (Match match in Day().Matches(name))
        {
            if (DateOnly.TryParseExact(match.Groups["y"].Value + match.Groups["m"].Value + match.Groups["d"].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return day;
            }
        }

        return null;
    }

    [GeneratedRegex(@"(?<!\d)(?<y>20\d{2})(?<s>[-_.]?)(?<m>\d{2})\k<s>(?<d>\d{2})(?:\d{2}){0,3}(?!\d)")]
    private static partial Regex Day();
}

/// <summary>Several log files as one.</summary>
/// <param name="Entries">Their events, oldest first; each has the name of its <see cref="LogEntry.File"/>.</param>
/// <param name="Skipped">Lines that belong to no event.</param>
/// <param name="Format">How the first text log was read; null when all are JSON.</param>
/// <param name="Files">The files with events.</param>
/// <param name="LeftOut">Files, or the start of one, that didn't fit in the size asked for.</param>
/// <param name="Failed">What went wrong with the files that couldn't be read.</param>
public sealed record LogSet(IReadOnlyList<LogEntry> Entries, int Skipped, TextLogFormat? Format, IReadOnlyList<LogFile> Files, int LeftOut, IReadOnlyList<string> Failed)
{
    /// <summary>
    /// Reads the files, those of the newest days first until <paramref name="maxBytes"/> are read. Each is opened
    /// without locking its writer out, and read in the format it has.
    /// </summary>
    public static LogSet Read(IReadOnlyList<LogFile> files, TextLogFormat? template, long maxBytes, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        var chosen = new List<(LogFile File, long Bytes)>();
        var left = maxBytes;
        var leftOut = 0;
        foreach (var file in files.OrderByDescending(f => f.Day))
        {
            if (file.Size > left)
            {
                leftOut++;
            }

            if (left > 0)
            {
                chosen.Add((file, Math.Min(left, file.Size)));
                left -= Math.Min(left, file.Size);
            }
        }

        var names = Names([.. chosen.Select(c => c.File.Path)]);
        var read = new Part[chosen.Count];
        Parallel.For(0, chosen.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), CancellationToken = cancel },
            i => read[i] = ReadOne(chosen[i].File, chosen[i].Bytes, names[i], template));

        // By day first, so events that have no time at all stay with the ones of their file.
        var parts = read.Select((p, i) => (Part: p, chosen[i].File)).OrderBy(p => p.File.Day).ToList();
        List<LogEntry> all = [.. parts.SelectMany(p => p.Part.Entries)];
        long[] keys = [.. parts.SelectMany(p => LogOrder.Keys(p.Part.Entries))];
        return new(LogOrder.ByTime(all, keys), read.Sum(p => p.Skipped), parts.Select(p => p.Part.Format).FirstOrDefault(f => f is not null),
            [.. parts.Where(p => p.Part.Entries.Count > 0).Select(p => p.File)], leftOut, [.. read.Select(p => p.Error).OfType<string>()]);
    }

    private static Part ReadOne(LogFile file, long bytes, string name, TextLogFormat? template)
    {
        try
        {
            var tail = new LogTail(file.Path);
            var read = bytes < file.Size ? tail.ReadLast(bytes) : tail.ReadFromStart();
            var text = read.Partial.Length == 0 ? read.Text : read.Text + read.Partial;
            var format = TextLogFormat.Choose(text, template);
            var (entries, skipped, _) = JsonLogs.Parse(text, format);
            if (!entries.Any(e => e.Timestamp is not null || e.Level != LogLevel.Unknown))
            {
                return new([], 0, null, null); // Not a log: a settings file or a readme next to them.
            }

            // A log with only the time of day, in a file with the day in its name, has whole dates after all.
            var keys = file.IsDayInName && entries.Any(e => e.IsTimeOnly) ? LogOrder.Keys(entries) : null;
            var first = keys is null ? default : new DateTime(entries.First(e => e.IsTimeOnly).Timestamp!.Value.ToLocalTime().Ticks).Date;
            return new([.. entries.Select((e, i) => keys is not null && e.IsTimeOnly
                ? e with
                {
                    File = name,
                    IsTimeOnly = false,
                    Timestamp = new DateTimeOffset(DateTime.SpecifyKind(file.Day.ToDateTime(TimeOnly.MinValue) + (new DateTime(keys[i]) - first), DateTimeKind.Local)),
                }
                : e with { File = name })], skipped, format, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new([], 0, null, ex.Message);
        }
    }

    /// <summary>The names of the files, with their folder where two are the same.</summary>
    private static string[] Names(string[] paths)
    {
        var twice = paths.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. paths.Select(p => twice.Contains(Path.GetFileName(p)) ? Path.Combine(Path.GetFileName(Path.GetDirectoryName(p)) ?? string.Empty, Path.GetFileName(p)) : Path.GetFileName(p))];
    }

    private sealed record Part(IReadOnlyList<LogEntry> Entries, int Skipped, TextLogFormat? Format, string? Error);
}
