using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevToolsHub.Toolbox.Core;

/// <summary>An exception of the trace: the outer one first, then what caused it.</summary>
public sealed record TraceError(string Type, string Message, IReadOnlyList<TraceFrame> Frames)
{
    public string ShortType => Type[(Type.LastIndexOf('.') + 1)..];
}

/// <summary>One call: the method as it is in the source, not as the compiler named it.</summary>
public sealed record TraceFrame(string Type, string Method, string? File, int? Line, bool IsFramework, string Raw)
{
    /// <summary>The class without its namespace.</summary>
    public string ShortType => Type[(Type.LastIndexOf('.') + 1)..];

    public string Call => Type.Length == 0 ? Method : $"{ShortType}.{Method}";
}

/// <summary>
/// Reads a .NET stack trace, also from inside a log or a JSON string: undoes the names the compiler gives to async
/// methods, lambdas and local functions, and leaves out the frames async adds.
/// </summary>
public static partial class StackTraceParser
{
    private static readonly string[] s_framework =
    [
        "System.", "Microsoft.", "Interop.", "MS.", "Newtonsoft.", "Serilog.", "NLog.", "log4net.", "Autofac.", "Castle.", "MediatR.", "Dapper.",
        "Polly.", "AutoMapper.", "FluentValidation.", "Swashbuckle.", "Quartz.", "Hangfire.", "MassTransit.", "Xunit.", "NUnit.", "Moq.", "NSubstitute.",
        "Npgsql.", "Avalonia.", "lambda_method",
    ];

    // Frames that async and rethrowing add: they say nothing about the call.
    private static readonly string[] s_noise =
    [
        "System.Runtime.CompilerServices.TaskAwaiter", "System.Runtime.CompilerServices.ConfiguredTaskAwaitable",
        "System.Runtime.CompilerServices.ValueTaskAwaiter", "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable",
        "System.Runtime.CompilerServices.AsyncMethodBuilderCore", "System.Runtime.CompilerServices.AsyncTaskMethodBuilder",
        "System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder", "System.Runtime.ExceptionServices.ExceptionDispatchInfo",
        "System.Threading.ExecutionContext", "System.Threading.Tasks.Task.ExecuteWithThreadLocal",
    ];

    public static bool Looks(string? text) => !string.IsNullOrWhiteSpace(text) && FrameRegex().Matches(Unescape(text))
        .Any(m => m.Groups["member"].Value is var member && member.Contains('.', StringComparison.Ordinal) && !member.Contains(' ', StringComparison.Ordinal));

    /// <summary>The first exception of the text and what caused it; see <see cref="ParseAll"/> for a text with several.</summary>
    public static IReadOnlyList<TraceError> Parse(string text) => ParseAll(text) is [var first, ..] ? first : [];

    /// <summary>
    /// Every exception of the text, each with what caused it: a piece of a log can have several that have nothing to do
    /// with each other.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<TraceError>> ParseAll(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var traces = new List<List<TraceError>>();
        var part = new List<string>();
        var hasFrames = false;
        var isInner = false;
        foreach (var raw in Unescape(text).Split('\n'))
        {
            var line = raw.TrimEnd('\r').TrimEnd();
            var closes = line.EndsWith("<---", StringComparison.Ordinal);
            line = closes ? line[..^4] : line;
            var isFrame = FrameRegex().IsMatch(line);

            // After its calls, an exception is over: the next one is either another inner one of an AggregateException,
            // or one that has nothing to do with it.
            if (hasFrames && !isFrame && (OtherInnerRegex().IsMatch(line) || IsHeader(line)))
            {
                End();
                isInner = OtherInnerRegex().IsMatch(line);
            }

            part.Add(line);
            hasFrames |= isFrame;
        }

        End();

        // A line that only names an exception, between two that have calls, says nothing.
        if (traces.Exists(t => t.Exists(e => e.Frames.Count > 0)))
        {
            traces.RemoveAll(t => t.TrueForAll(e => e.Frames.Count == 0));
        }

        return traces;

        void End()
        {
            var errors = ParseOne(part);
            if (isInner && traces.Count > 0)
            {
                // .NET Framework writes the first inner exception twice.
                var known = traces[^1];
                known.AddRange(errors.Where(e => !known.Exists(k => k.Type == e.Type && k.Message == e.Message && k.Frames.SequenceEqual(e.Frames))));
            }
            else if (errors.Count > 0)
            {
                traces.Add(errors);
            }

            part.Clear();
            hasFrames = false;
        }

        static bool IsHeader(string line) => !line.Contains("--->", StringComparison.Ordinal) && HeaderRegex().IsMatch(line);
    }

    private static List<TraceError> ParseOne(List<string> lines)
    {
        // The headers come outermost first (---> inner), the frames innermost first, each group closed by "End of inner exception".
        var headers = new List<(string Type, string Message)>();
        var groups = new List<List<TraceFrame>> { new() };
        var isMention = false;
        foreach (var line in lines)
        {
            if (FrameRegex().Match(line) is { Success: true } match)
            {
                if (Frame(match) is { } frame)
                {
                    groups[^1].Add(frame);
                }

                continue;
            }

            var trimmed = line.Trim();
            if (InnerEndRegex().IsMatch(trimmed))
            {
                groups.Add([]);
                continue;
            }

            if (trimmed.StartsWith("---", StringComparison.Ordinal) && !trimmed.StartsWith("--->", StringComparison.Ordinal))
            {
                continue;
            }

            // "Outer: message ---> Inner: message" can be on one line (.NET Framework) or on several (.NET).
            var parts = line.Split("---> ");
            for (var i = 0; i < parts.Length; i++)
            {
                if (HeaderRegex().Match(parts[i]) is { Success: true } header)
                {
                    // The line of the log that comes before an exception often names it: that isn't another one.
                    var starts = parts[i][..header.Index].Trim().Length == 0;
                    if (isMention && starts && parts.Length == 1)
                    {
                        headers.Clear();
                    }

                    isMention = !starts && headers.Count == 0 && parts.Length == 1;
                    headers.Add((header.Groups["type"].Value, header.Groups["message"].Value.Trim()));
                }
                else if (headers.Count > 0 && groups[^1].Count == 0 && groups.Count == 1 && parts[i].Trim().Length > 0)
                {
                    headers[^1] = (headers[^1].Type, (headers[^1].Message + "\n" + parts[i].Trim()).Trim());
                }
            }
        }

        if (groups[^1].Count == 0 && groups.Count > headers.Count)
        {
            groups.RemoveAt(groups.Count - 1);
        }

        var result = new List<TraceError>();
        var count = Math.Max(headers.Count, groups.Count(g => g.Count > 0));
        for (var i = 0; i < count; i++)
        {
            var (type, message) = i < headers.Count ? headers[i] : (string.Empty, string.Empty);
            var group = groups.Count - 1 - i;
            result.Add(new TraceError(type, message, group >= 0 ? groups[group] : []));
        }

        return result;
    }

    /// <summary>The trace again, clean: short enough for a ticket.</summary>
    public static string ToText(IEnumerable<TraceError> exceptions, bool onlyMine)
    {
        ArgumentNullException.ThrowIfNull(exceptions);
        var sb = new StringBuilder();
        foreach (var exception in exceptions)
        {
            if (exception.Type.Length > 0)
            {
                sb.Append(sb.Length > 0 ? "Caused by " : string.Empty).Append(exception.Type).Append(": ").AppendLine(exception.Message);
            }

            foreach (var frame in exception.Frames.Where(f => !onlyMine || !f.IsFramework))
            {
                sb.Append("   at ").Append(frame.Type).Append(frame.Type.Length > 0 ? "." : string.Empty).Append(frame.Method);
                if (frame.File is not null)
                {
                    sb.Append(CultureInfo.InvariantCulture, $" in {FileName(frame.File)}:line {frame.Line}");
                }

                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    /// <summary>The file name of a path from any system.</summary>
    public static string FileName(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    /// <summary>
    /// The file of the workspace a path from the trace means: the machine that built it had its own folders, so the
    /// one whose last folders agree the most. Null when none has the name, or two fit as well as each other.
    /// </summary>
    public static string? Match(string tracePath, IEnumerable<string> candidates)
    {
        ArgumentNullException.ThrowIfNull(tracePath);
        ArgumentNullException.ThrowIfNull(candidates);
        var wanted = tracePath.Split('/', '\\');
        string? best = null;
        var bestScore = 0;
        var tie = false;
        foreach (var candidate in candidates)
        {
            var parts = candidate.Split('/', '\\');
            var score = 0;
            while (score < parts.Length && score < wanted.Length
                   && parts[^(score + 1)].Equals(wanted[^(score + 1)], StringComparison.OrdinalIgnoreCase))
            {
                score++;
            }

            if (score > bestScore)
            {
                (best, bestScore, tie) = (candidate, score, false);
            }
            else if (score == bestScore && score > 0)
            {
                tie = true;
            }
        }

        return tie ? null : best;
    }

    // A trace copied out of a JSON log has its line breaks written as \n, and its backslashes doubled.
    private static string Unescape(string text)
    {
        if (!EscapedBreakRegex().IsMatch(text))
        {
            return text;
        }

        return text.Replace("\\r\\n", "\n", StringComparison.Ordinal).Replace("\\n   ", "\n   ", StringComparison.Ordinal)
            .Replace("\\n ---", "\n ---", StringComparison.Ordinal).Replace("\\n---", "\n---", StringComparison.Ordinal)
            .Replace("\\u003C", "<", StringComparison.OrdinalIgnoreCase).Replace("\\u003E", ">", StringComparison.OrdinalIgnoreCase)
            .Replace("\\u0060", "`", StringComparison.Ordinal).Replace("\\u002B", "+", StringComparison.OrdinalIgnoreCase)
            .Replace("\\\\", "\\", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal);
    }

    private static TraceFrame? Frame(Match match)
    {
        var member = match.Groups["member"].Value;
        if (s_noise.Any(n => member.StartsWith(n, StringComparison.Ordinal)))
        {
            return null;
        }

        var parameters = match.Groups["parameters"].Value;
        var file = match.Groups["file"].Success ? match.Groups["file"].Value.Trim() : null;
        int? line = int.TryParse(match.Groups["line"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var l) ? l : null;
        var (type, method) = Names(member, ShortParameters(parameters));

        // The .NET sources are built as /_/src/...: a frame with a file is the user's only when it isn't one of those.
        var framework = file is null
            ? s_framework.Any(f => member.StartsWith(f, StringComparison.Ordinal))
            : file.StartsWith("/_/", StringComparison.Ordinal) || member.StartsWith("System.", StringComparison.Ordinal);
        return new TraceFrame(type, method, file, line, framework, match.Value.Trim());
    }

    private static (string Type, string Method) Names(string member, string parameters)
    {
        member = GenericArityRegex().Replace(member, string.Empty).Replace('+', '.');
        if (StateMachineRegex().Match(member) is { Success: true } machine)
        {
            // Type.<Method>d__5.MoveNext(): the method the user wrote, whose parameters the trace lost. Of a lambda or a
            // local function (<<Method>b__0>d), the inner name still has to be read.
            var name = machine.Groups["name"].Value;
            var owner = CleanType(machine.Groups["type"].Value);
            return (owner, (name.Contains('<', StringComparison.Ordinal) ? Generated(name, "(...)") : name + "(...)") ?? name);
        }

        var dot = member.EndsWith(".ctor", StringComparison.Ordinal) || member.EndsWith(".cctor", StringComparison.Ordinal)
            ? member.LastIndexOf("..", StringComparison.Ordinal)
            : MethodDot(member);
        var type = dot < 0 ? string.Empty : member[..dot];
        var method = dot < 0 ? member : member[(dot + 1)..];
        type = CleanType(type);
        method = method switch
        {
            ".ctor" => "new " + type[(type.LastIndexOf('.') + 1)..] + parameters,
            ".cctor" => "static constructor",
            _ => Generated(method, parameters) ?? TypeArgumentsRegex().Replace(method, string.Empty) + parameters,
        };
        return (type, method);
    }

    /// <summary>The dot before the method, not one inside the angle or square brackets of its name.</summary>
    private static int MethodDot(string member)
    {
        var depth = 0;
        for (var i = member.Length - 1; i >= 0; i--)
        {
            switch (member[i])
            {
                case '>' or ']':
                    depth++;
                    break;
                case '<' or '[':
                    depth--;
                    break;
                case '.' when depth == 0:
                    return i;
            }
        }

        return -1;
    }

    /// <summary>&lt;Main&gt;b__0 is a lambda in Main; &lt;Main&gt;g__Local|0 is its local function Local.</summary>
    private static string? Generated(string method, string parameters)
    {
        if (LocalFunctionRegex().Match(method) is { Success: true } local)
        {
            return $"{Top(local.Groups["outer"].Value)}.{local.Groups["name"].Value}{parameters}";
        }

        return LambdaRegex().Match(method) is { Success: true } lambda ? $"{Top(lambda.Groups["outer"].Value)}, lambda" : null;
    }

    private static string Top(string name) => name is "<Main>$" ? "Main" : name.Trim('<', '>', '$');

    private static string CleanType(string type) => ClosureRegex().Replace(TypeArgumentsRegex().Replace(type, string.Empty), string.Empty).TrimEnd('.');

    /// <summary>"(System.String id, System.Threading.CancellationToken ct)" to "(String id, CancellationToken ct)".</summary>
    private static string ShortParameters(string parameters) =>
        NamespaceRegex().Replace(GenericArityRegex().Replace(parameters, string.Empty), string.Empty);

    [GeneratedRegex("""^[ \t]*(?:at|em|en|à|bei|в)[ ](?<member>[^\s(][^(\r\n]*?)(?<parameters>\([^\r\n]*?\))(?:[ ](?:in|em|en|dans|в)[ ](?<file>[^\r\n]+?):\D{0,12}(?<line>\d+))?["\s.]*?$""", RegexOptions.Multiline)]
    private static partial Regex FrameRegex();

    [GeneratedRegex(@"(?<type>(?:[A-Za-z_]\w*\.)*[A-Za-z_]\w*(?:Exception|Error|Fault)(?:`\d+(?:\[[^\]]*\])?)?)(?:\s*\([^)]*\))?(?:\s*:\s?(?<message>.*)|\s*$)")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^---.*(?:inner exception|exce(?:ç|p)(?:ão|ción).*intern|exception interne|inneren Ausnahme).*---$", RegexOptions.IgnoreCase)]
    private static partial Regex InnerEndRegex();

    [GeneratedRegex(@"^\s*---> \(Inner Exception #\d+\)")]
    private static partial Regex OtherInnerRegex();

    [GeneratedRegex(@"\\n\s+(?:at|em|en|à|bei|в) ")]
    private static partial Regex EscapedBreakRegex();

    [GeneratedRegex(@"^(?<type>.*?)\.<(?<name>.+)>d(?:__\d+)?(?:\[[^\]]*\])?\.MoveNext$")]
    private static partial Regex StateMachineRegex();

    [GeneratedRegex(@"^<(?<outer>.+?)>g__(?<name>\w+)\|")]
    private static partial Regex LocalFunctionRegex();

    [GeneratedRegex(@"^<(?<outer>.*?)>b__")]
    private static partial Regex LambdaRegex();

    [GeneratedRegex(@"\.<>c(?:__DisplayClass\w+)?(?=\.|$)")]
    private static partial Regex ClosureRegex();

    [GeneratedRegex(@"`\d+")]
    private static partial Regex GenericArityRegex();

    [GeneratedRegex(@"\[[^\[\]]*\]$")]
    private static partial Regex TypeArgumentsRegex();

    [GeneratedRegex(@"(?<![\w.])(?:[A-Za-z_]\w*\.)+(?=[A-Za-z_])")]
    private static partial Regex NamespaceRegex();
}
