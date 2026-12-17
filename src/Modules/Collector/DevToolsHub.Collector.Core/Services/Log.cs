using System.Globalization;
using System.Text.RegularExpressions;
using DevToolsHub.Abstractions;

namespace DevToolsHub.Collector.Core.Services;

/// <summary>
/// The tool's log, written to the hub's log file. Keeps the "{Name}" message templates the CollectorUI app had with
/// Serilog: each placeholder takes the next argument.
/// </summary>
internal static partial class Log
{
    private const string Source = "collector";

    public static void Debug(string template, params object?[] args) => Write(HubLogLevel.Debug, template, args);

    public static void Information(string template, params object?[] args) => Write(HubLogLevel.Information, template, args);

    public static void Warning(string template, params object?[] args) => Write(HubLogLevel.Warning, template, args);

    public static void Error(string template, params object?[] args) => Write(HubLogLevel.Error, template, args);

    public static void Error(Exception exception, string template, params object?[] args) =>
        Write(HubLogLevel.Error, template + Environment.NewLine + exception, args);

    internal static string Format(string template, object?[] args)
    {
        var next = 0;
        return Placeholder().Replace(template, m => next < args.Length
            ? Convert.ToString(args[next++], CultureInfo.InvariantCulture) ?? string.Empty
            : m.Value);
    }

    private static void Write(HubLogLevel level, string template, object?[] args) => HubLog.Write(level, Source, Format(template, args));

    [GeneratedRegex(@"\{[A-Za-z0-9_@$]+(:[^}]*)?\}")]
    private static partial Regex Placeholder();
}
