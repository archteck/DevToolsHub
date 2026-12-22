using System.Globalization;

namespace DevToolsHub.Abstractions;

public enum HubLogLevel
{
    Debug,
    Information,
    Warning,
    Error,
}

/// <summary>
/// The hub's log: one text file a day in the app data folder (DevToolsHub/logs), kept for 14 days.
/// For what a tool does in the background (builds, test runs), to look at when something goes wrong.
/// Never write secret values here; what looks like one in a program's output is hidden (<see cref="LogRedactor"/>).
/// </summary>
public static class HubLog
{
    private const int KeepDays = 14;
    private static readonly Lock s_gate = new();
    private static bool s_cleaned;

    /// <summary>The folder of the log files. Tests can point it somewhere else.</summary>
    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevToolsHub", "logs");

    public static void Write(HubLogLevel level, string source, string message)
    {
        var now = DateTime.Now;
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{now:yyyy-MM-dd HH:mm:ss.fff} [{LevelText(level)}] {source}: {LogRedactor.Redact(message)}{Environment.NewLine}");
        lock (s_gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, $"hub-{now:yyyyMMdd}.log"), line);
                if (!s_cleaned)
                {
                    s_cleaned = true;
                    DeleteOldFiles(now);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The log is a help, never a reason to fail.
            }
        }
    }

    private static string LevelText(HubLogLevel level) => level switch
    {
        HubLogLevel.Debug => "DBG",
        HubLogLevel.Information => "INF",
        HubLogLevel.Warning => "WRN",
        _ => "ERR",
    };

    private static void DeleteOldFiles(DateTime now)
    {
        foreach (var file in Directory.EnumerateFiles(Folder, "hub-*.log"))
        {
            if (File.GetLastWriteTime(file) < now.AddDays(-KeepDays))
            {
                File.Delete(file);
            }
        }
    }
}
